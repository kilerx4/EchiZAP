using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text.RegularExpressions;
namespace EchiZAP;

// Optional private browser window. No system proxy, CA, user cookies or URL logging.
internal sealed class YouTubeRelay : IDisposable {
    static readonly string[] Domains={"youtube.com","youtu.be","youtube-nocookie.com","youtubei.googleapis.com","youtube.googleapis.com",
        "youtubeembeddedplayer.googleapis.com","ytimg.com","googlevideo.com","yt3.ggpht.com","yt4.ggpht.com","yt3.googleusercontent.com"};
    internal static bool Allowed(string host)=>host.Length<=253&&Regex.IsMatch(host,@"\A[a-z0-9-]+(?:\.[a-z0-9-]+)+\z")&&
        Domains.Any(d=>host==d||host.EndsWith("."+d,StringComparison.Ordinal));
    // CreateProcessWithTokenW allows at most 1024 command-line characters including the data URL.
    internal static string Pac(int port)=>@"function FindProxyForURL(url,h){return url.substring(0,6)=='https:'&&/(^|\.)(?:"+
        string.Join("|",Domains.Select(Regex.Escape))+$")$/i.test(h)?'PROXY 127.0.0.1:{port}; DIRECT':'DIRECT';}}";
    readonly TcpListener listener=new(IPAddress.Loopback,0);
    readonly CancellationTokenSource life=new();
    CancellationTokenSource session=new();
    readonly object gate=new();
    Recovery recovery=new();
    long mediaBytes;
    internal long MediaBytes=>Interlocked.Read(ref mediaBytes);
    internal int TransferState{get{lock(gate)return recovery.Status(Environment.TickCount64);}}
    volatile bool paused;
    internal void Resume(){lock(gate)paused=false;}
    internal void Disconnect(bool pause=false){
        CancellationTokenSource previous;
        lock(gate){
            if(pause&&paused)return;
            paused=pause;previous=Interlocked.Exchange(ref session,new());
            // Old transfers can finish while cancellation propagates. Their
            // measurements belong exclusively to the previous network.
            recovery=new();
        }
        previous.Cancel();
    }
    // One fixed ordering for each SNI/address pair within a single CONNECT.
    // A caller without a selector owns its own ordering and receives ordinals.
    internal sealed class Plan(VideoNode node,long started,int? pinned,int step){
        internal readonly VideoNode Node=node;
        internal readonly long Started=started;
        internal int? First{get;private set;}
        internal int LastStep{get;private set;}=-1;
        internal int Profile{get;private set;}
        internal int Next(int? preferred){
            if(LastStep<0)First=preferred is >=0?pinned??preferred:preferred;
            LastStep=step;
            step=(step+1)%32;
            if(First is int first)Profile=first<0?-1:MediaPlan(first,LastStep);
            else Profile=LastStep;
            return Profile;
        }
    }
    internal enum Transfer { Data, Stall, NoHandshake, AlternateUsed }
    internal sealed class Recovery {
        sealed class State {
            internal int? Pinned;
            internal int Step,Failed;
            internal long Until,CoolUntil,DataAt,FailAt,Confirmed,Winner;
        }
        readonly Dictionary<VideoNode,State> states=new();
        long sequence;
        internal long Start()=>Interlocked.Increment(ref sequence);
        internal Plan Begin(VideoNode node,long started,long now){
            lock(states){
                if(states.TryGetValue(node,out var state)&&state.Until>now)
                    return new(node,started,state.Pinned,state.Step);
                return new(node,started,null,0);
            }
        }
        internal int TimeoutMs(VideoNode node,long now){
            lock(states)return states.TryGetValue(node,out var state)&&state.CoolUntil>now?600:1250;
        }
        internal int Status(long now){
            lock(states){
                if(states.Values.Any(s=>s.Confirmed!=0&&now-s.DataAt<12000))return 1;
                return states.Values.Any(s=>s.Failed>=2&&now-s.FailAt<15000)?-1:0;
            }
        }
        internal void Observe(Plan plan,Transfer result,long now){
            if(plan.LastStep<0)return;
            lock(states){
                if(!states.TryGetValue(plan.Node,out var state)){
                    if(states.Count>=64)states.Remove(states.MinBy(x=>
                        (x.Value.Winner!=0&&x.Value.Until>now,x.Value.Until)).Key);
                    states[plan.Node]=state=new();
                }
                if(result==Transfer.Data){
                    state.Confirmed=Start();state.DataAt=now;
                    state.Failed=0;state.CoolUntil=0;
                    if(plan.Started<state.Winner&&state.Until>now)return;
                    state.Winner=plan.Started;
                    if(plan.Profile<0)return; // A manual choice cannot train auto mode.
                    state.Pinned=plan.First==null?null:plan.Profile;
                    state.Step=plan.First==null?plan.LastStep:0;
                }else{
                    // Even a connection which was still resolving DNS when data
                    // arrived cannot cool the node or advance its winning plan.
                    if(plan.Started<state.Confirmed)return;
                    // A second address worked: deprioritize the failed candidate
                    // without calling the entire CONNECT a stalled transfer.
                    if(result!=Transfer.AlternateUsed){
                        state.Failed=now-state.FailAt<15000?state.Failed+1:1;
                        state.FailAt=now;
                    }
                    if(result!=Transfer.Stall)state.CoolUntil=now+20000;
                    if(plan.Profile<0)return;
                    if(state.Until<=now)state.Pinned=null;
                    state.Step=(plan.LastStep+1)%32;
                }
                state.Until=now+60000;
            }
        }
    }
    readonly Func<int,int,bool> trusted;
    readonly Func<string,IPAddress,VideoNode?,int,CancellationToken,Task<Socket>> connect;
    readonly Func<VideoNode,CancellationToken,Task<int>>? prefer;
    readonly SemaphoreSlim capacity=new(64);
    internal static int Preferred(MediaChoice choice,VideoNode node,int mode)=>
        mode==0?choice.Find(node,Ranking.Now)??27:-1;
    internal static int MediaPlan(int first,int retry){
        if(retry==0)return first;
        int n=0;
        foreach(int id in new[]{27,13,0,5,30,15,4,3,9,12,14,29}.Concat(Enumerable.Range(0,32)).Distinct())
            if(id!=first&&++n==retry)return id;
        return first;
    }
    readonly string playerKey=Guid.NewGuid().ToString("N");
    internal int Port{get;}
    internal string PlayerUrl(string id,bool english){
        if(!YouTubePlayer.Valid(id))throw new ArgumentException();
        return $"http://127.0.0.1:{Port}/{playerKey}/{(english?"en":"ru")}/{id}";
    }
    internal string PacUrl=>"data:application/x-ns-proxy-autoconfig;base64,"+Convert.ToBase64String(Encoding.ASCII.GetBytes(Pac(Port)));
    internal YouTubeRelay(Func<int,int,bool> trusted,Func<string,IPAddress,VideoNode?,int,CancellationToken,Task<Socket>> connect,
        Func<VideoNode,CancellationToken,Task<int>>? prefer=null){
        this.connect=connect;this.trusted=trusted;this.prefer=prefer;
        listener.ExclusiveAddressUse=true;listener.Start(32);
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        _=Task.Run(()=>Accept(life.Token));
    }
    async Task Accept(CancellationToken ct){
        try{
            while(!ct.IsCancellationRequested){
                var c=await listener.AcceptTcpClientAsync(ct);
                if(!capacity.Wait(0)){c.Dispose();continue;}
                _=Serve(c,ct);
            }
        }catch(Exception) when(ct.IsCancellationRequested){}
    }
    async Task Serve(TcpClient client,CancellationToken stop){
        using var c=client;
        CancellationToken sessionToken;
        Recovery transfers;
        lock(gate){sessionToken=session.Token;transfers=recovery;}
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop,sessionToken);
        try{
            // Keep the existing loopback port stable, but do not perform DNS
            // or open an upstream while the service or application is paused.
            if(paused)return;
            timeout.CancelAfter(14000);var ct=timeout.Token;
            c.NoDelay=true;
            var stream=c.GetStream();var buf=new byte[8192];int count=0;
            while(count<buf.Length){
                int n=await stream.ReadAsync(buf.AsMemory(count),ct);
                if(n==0)return;
                count+=n;
                if(buf.AsSpan(0,count).EndsWith("\r\n\r\n"u8))break;
            }
            if(!buf.AsSpan(0,count).EndsWith("\r\n\r\n"u8))return;
            var request=Encoding.ASCII.GetString(buf,0,count);
            if(request.StartsWith("GET /",StringComparison.Ordinal)){
                var line=request.Split("\r\n")[0];
                var parts=line.Split(' ');
                if(parts.Length!=3||parts[2]!="HTTP/1.1"||parts[1].Split('/') is not ["",var key,"ru" or "en",var id]||
                   key!=playerKey||!YouTubePlayer.Valid(id)||
                   !request.Contains($"\r\nHost: 127.0.0.1:{Port}\r\n",StringComparison.OrdinalIgnoreCase)||
                   !trusted(((IPEndPoint)c.Client.RemoteEndPoint!).Port,Port))return;
                await stream.WriteAsync(YouTubePlayer.Page(id,parts[1].Split('/')[2]=="en"),ct);
                return;
            }
            var m=Regex.Match(request,@"\ACONNECT ([a-z0-9.-]{1,253}):443 HTTP/1\.[01]\r\n");
            if(!m.Success||!Allowed(m.Groups[1].Value)||!trusted(((IPEndPoint)c.Client.RemoteEndPoint!).Port,Port))return;
            string host=m.Groups[1].Value;
            var started=transfers.Start();
            await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),ct);
            byte[] header=new byte[5];await stream.ReadExactlyAsync(header,ct);
            int size=header[3]*256+header[4];
            if(header[0]!=22||size<40||size>16384)return;
            byte[] hello=new byte[size+5];header.CopyTo(hello,0);
            await stream.ReadExactlyAsync(hello.AsMemory(5),ct);
            if(!TlsHello.MatchesHost(hello,host))return;
            var answers=await SecureDns.Lookup(host,ct);
            var media=VideoNode.MediaHost(host);
            var targets=answers.Where(CaptureScope.IsGoogle).Distinct().Take(3).ToList();
            if(media&&SecureDns.Protected&&answers.Any(a=>!CaptureScope.IsGoogle(a)&&VideoNode.Valid(host,a))){
                try{
                    using var dns=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    dns.CancelAfter(650);
                    var local=await SecureDns.VideoHint(host,dns.Token);
                    targets.AddRange(local.Where(a=>!CaptureScope.IsGoogle(a)&&VideoNode.Verify(host,a,answers)!=null));
                }catch(Exception e) when(e is SocketException or OperationCanceledException){ct.ThrowIfCancellationRequested();}
            }
            // Only retry the initial ClientHello, never application data.
            NetworkStream? ready=null;
            Plan? selected=null;
            byte[] first=new byte[6];
            long now=Environment.TickCount64;
            var choices=targets.Distinct().Select(ip=>(Ip:ip,Node:media?VideoNode.Verify(host,ip,answers):null))
                .Where(x=>!media||x.Node!=null)
                .OrderByDescending(x=>x.Node==null?4500:transfers.TimeoutMs(x.Node,now)).Take(3)
                .Select(x=>(x.Ip,Plan:x.Node==null?null:transfers.Begin(x.Node,started,now))).ToArray();
            for(int retry=0;retry<(media&&choices.Length>0?3:choices.Length);retry++){
                var (ip,plan)=choices[retry%choices.Length];
                ct.ThrowIfCancellationRequested();
                using var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct);
                // The web player abandoned stalled POSTs after 5.4s. Leave room for DNS and all three handshakes.
                attempt.CancelAfter(plan==null?4500:transfers.TimeoutMs(plan.Node,Environment.TickCount64));
                NetworkStream? candidate=null;
                try{
                    int? seed=plan is {LastStep:<0}&&prefer!=null?await prefer(plan.Node,attempt.Token):null;
                    attempt.Token.ThrowIfCancellationRequested();
                    int profile=plan?.Next(seed)??retry;
                    candidate=new NetworkStream(await connect(host,ip,plan?.Node,profile,attempt.Token),true);
                    await candidate.WriteAsync(hello,attempt.Token);
                    await candidate.ReadExactlyAsync(first,attempt.Token);
                    if(first[0]!=22||first[1]!=3||first[5]!=2)continue;
                    ready=candidate;selected=plan;
                    break;
                }catch(Exception e) when(e is IOException or SocketException or OperationCanceledException){ct.ThrowIfCancellationRequested();}
                finally{if(ready==null)candidate?.Dispose();}
            }
            foreach(var choice in choices)
                if(choice.Plan is {} missed&&missed!=selected)
                    transfers.Observe(missed,ready==null?Transfer.NoHandshake:Transfer.AlternateUsed,Environment.TickCount64);
            if(ready==null)return;
            using var upstream=ready;
            await stream.WriteAsync(first,ct);
            timeout.CancelAfter(Timeout.Infinite);
            async Task Copy(Stream from,Stream to){
                long total=0,start=Environment.TickCount64,last=0;
                bool measure=selected!=null&&from==upstream;
                try{
                    if(!measure){await from.CopyToAsync(to,65536,ct);return;}
                    var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
                    try{
                        int count;
                        while((count=await from.ReadAsync(buffer.AsMemory(0,65536),ct))>0){
                            await to.WriteAsync(buffer.AsMemory(0,count),ct);
                            total+=count;Interlocked.Add(ref mediaBytes,count);
                            long now=Environment.TickCount64;
                            if(total>=65536&&(last==0||now-last>=2000)){
                                transfers.Observe(selected!,Transfer.Data,now);last=now;
                            }
                        }
                    }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,true);}
                }finally{
                    if(measure&&total<16384&&Environment.TickCount64-start>=4000)
                        transfers.Observe(selected!,Transfer.Stall,Environment.TickCount64);
                    timeout.Cancel();
                }
            }
            await Task.WhenAll(Copy(stream,upstream),Copy(upstream,stream));
        }catch(Exception){/* Browsers regularly abandon speculative connections. */}
        finally{capacity.Release();}
    }
    public void Dispose(){life.Cancel();session.Cancel();listener.Stop();}
}
