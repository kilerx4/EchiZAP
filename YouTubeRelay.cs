using System;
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
    readonly System.Collections.Generic.Dictionary<IPAddress,(int Step,long Until)> attempts=new();
    long dataAt,failAt;
    long mediaBytes;
    internal long MediaBytes=>Interlocked.Read(ref mediaBytes);
    int failed;
    internal int TransferState{
        get{lock(gate){
            var now=Environment.TickCount64;
            if(dataAt!=0&&now-dataAt<12000)return 1;
            return failed>=2&&now-failAt<15000?-1:0;
        }}
    }
    internal void Disconnect(){
        CancellationTokenSource previous;
        lock(gate){previous=Interlocked.Exchange(ref session,new());attempts.Clear();dataAt=failAt=failed=0;}
        previous.Cancel();
    }
    internal int Next(IPAddress ip,CancellationToken cancel){
        lock(gate){
            cancel.ThrowIfCancellationRequested();
            long now=Environment.TickCount64;
            var step=attempts.TryGetValue(ip,out var old)&&old.Until>now?old.Step:0;
            if(attempts.Count>=64&&!attempts.ContainsKey(ip))attempts.Remove(attempts.MinBy(x=>x.Value.Until).Key);
            attempts[ip]=((step+1)%32,now+60000);
            return step;
        }
    }
    internal void Observe(IPAddress? ip,int step,bool data,CancellationToken sessionToken){
        lock(gate){
            if(sessionToken.IsCancellationRequested||sessionToken.CanBeCanceled&&sessionToken!=session.Token)return;
            long now=Environment.TickCount64;
            if(data){
                dataAt=now;failed=0;
                if(ip!=null&&attempts.ContainsKey(ip))attempts[ip]=(step,now+60000);
            }else{
                failed=now-failAt<15000?failed+1:1;
                failAt=now;
            }
        }
    }
    readonly Func<int,int,bool> trusted;
    readonly Func<string,IPAddress,VideoNode?,int,CancellationToken,Task<Socket>> connect;
    readonly SemaphoreSlim capacity=new(64);
    internal static int MediaPlan(int first,int retry){
        if(retry==0)return first;
        int n=0;
        foreach(int id in new[]{27,5,13,6,0,10,14,30,19,3,7}.Concat(Enumerable.Range(0,32)).Distinct())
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
    internal YouTubeRelay(Func<int,int,bool> trusted,Func<string,IPAddress,VideoNode?,int,CancellationToken,Task<Socket>> connect){
        this.connect=connect;this.trusted=trusted;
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
        var sessionToken=session.Token;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop,sessionToken);
        try{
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
                    var local=await Dns.GetHostAddressesAsync(host+".",AddressFamily.InterNetwork,dns.Token);
                    targets.AddRange(local.Where(a=>!CaptureScope.IsGoogle(a)&&VideoNode.Verify(host,a,answers)!=null));
                }catch(Exception e) when(e is SocketException or OperationCanceledException){ct.ThrowIfCancellationRequested();}
            }
            // Only retry the initial ClientHello, never application data.
            NetworkStream? ready=null;
            IPAddress? selected=null;int selectedStep=0;
            byte[] first=new byte[6];
            var choices=targets.Distinct().Take(3).ToArray();
            for(int retry=0;retry<(media&&choices.Length>0?3:choices.Length);retry++){
                var ip=choices[retry%choices.Length];
                ct.ThrowIfCancellationRequested();
                using var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct);
                // The web player abandoned stalled POSTs after 5.4s. Leave room for DNS and all three handshakes.
                attempt.CancelAfter(media?1250:4500);
                NetworkStream? candidate=null;
                try{
                    var node=media?VideoNode.Verify(host,ip,answers):null;
                    int step=node==null?retry:Next(ip,ct);
                    candidate=new NetworkStream(await connect(host,ip,node,step,attempt.Token),true);
                    await candidate.WriteAsync(hello,attempt.Token);
                    await candidate.ReadExactlyAsync(first,attempt.Token);
                    if(first[0]!=22||first[1]!=3||first[5]!=2)continue;
                    ready=candidate;selected=ip;selectedStep=step;
                    break;
                }catch(Exception e) when(e is IOException or SocketException or OperationCanceledException){ct.ThrowIfCancellationRequested();}
                finally{if(ready==null)candidate?.Dispose();}
            }
            if(ready==null){if(media&&choices.Length>0)Observe(null,0,false,sessionToken);return;}
            using var upstream=ready;
            await stream.WriteAsync(first,ct);
            timeout.CancelAfter(Timeout.Infinite);
            async Task Copy(Stream from,Stream to){
                long total=0,start=Environment.TickCount64,last=0;
                bool measure=media&&from==upstream;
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
                                Observe(selected,selectedStep,true,sessionToken);last=now;
                            }
                        }
                    }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,true);}
                }finally{
                    if(measure&&total<16384&&Environment.TickCount64-start>=4000)Observe(null,0,false,sessionToken);
                    timeout.Cancel();
                }
            }
            await Task.WhenAll(Copy(stream,upstream),Copy(upstream,stream));
        }catch(Exception){/* Browsers regularly abandon speculative connections. */}
        finally{capacity.Release();}
    }
    public void Dispose(){life.Cancel();session.Cancel();listener.Stop();}
}
