using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

// Short, passive sample on one already identified browser flow. Only count
// packets above a threshold. A single IP header byte is sufficient for Recv;
// no payload, URL, TLS data or client identifiers are read by this class.
internal static class BrowserTraffic {
    internal const int Threshold=32;
    internal const int WindowMs=5200;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    delegate IntPtr Open(string filter,int layer,short priority,ulong flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,SetLastError=true)]
    delegate bool Receive(IntPtr handle,out byte firstByte,uint length,out uint bytes,IntPtr address);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate bool Close(IntPtr handle);
    internal static string Filter(Wire wire,IPAddress server,int localPort,bool quic){
        if(wire.Index<=0||wire.Address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
            localPort is <1024 or >65535||!PublicNode.Public(server))throw new ArgumentException();
        string protocol=quic?"udp":"tcp";
        return FormattableString.Invariant($"inbound and !loopback and ifIdx=={wire.Index} and ip and localAddr=={wire.Address} and remoteAddr=={server} and localPort=={localPort} and remotePort==443 and {protocol} and {protocol}.PayloadLength>=1024");
    }
    // Status -1 indicates unavailable or cancelled, 0..31 is inconclusive,
    // 32 indicates a burst of data (this is not evidence of decoded frames).
    internal static int Count(string root,string filter,CancellationToken cancel,Action? ready=null){
        if(cancel.IsCancellationRequested)return -1;
        var dll=NativeLibrary.Load(Path.Combine(root,"WinDivert.dll"));
        try{
            T Fn<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(dll,name));
            var close=Fn<Close>("WinDivertClose");
            var receive=Fn<Receive>("WinDivertRecv");
            const ulong sniff=1,receiveOnly=4,noInstall=16;
            var handle=Fn<Open>("WinDivertOpen")(filter,0,1100,sniff|receiveOnly|noInstall);
            if(handle==IntPtr.Zero||handle==new IntPtr(-1))return -1;
            var current=handle;
            void Stop(){
                var h=Interlocked.Exchange(ref current,IntPtr.Zero);
                if(h!=IntPtr.Zero)close(h);
            }
            try{
                using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                using var registration=lifetime.Token.Register(Stop);
                lifetime.CancelAfter(WindowMs);
                ready?.Invoke();
                int count=0;
                while(count<Threshold&&Volatile.Read(ref current)==handle){
                    // WinDivert documents ERROR_INSUFFICIENT_BUFFER on a header-only receive.
                    if(!receive(handle,out _,1,out _,IntPtr.Zero)&&Marshal.GetLastWin32Error()!=122){
                        if(!lifetime.IsCancellationRequested)return -1;
                        break;
                    }
                    count++;
                }
                return cancel.IsCancellationRequested?-1:count;
            }finally{Stop();}
        }finally{NativeLibrary.Free(dll);}
    }
}

// Silence on an established socket can just be a paused player. Require two
// distinct, completed TCP samples for the SAME SNI, address and profile.
// A short burst might only be a handshake. It justifies a check, never a ban.
internal sealed class MediaSignals {
    internal const int Short=3;
    sealed class State {
        internal long Data,Quiet,Next;
        internal int Port,Profile,Ticket,Offset;
    }
    int sequence;
    readonly System.Collections.Generic.Dictionary<VideoNode,State> samples=new();
    internal void Clear()=>samples.Clear();
    internal void Prune(Func<VideoNode,bool> keep){
        foreach(var n in samples.Keys.Where(n=>!keep(n)).ToArray())samples.Remove(n);
    }
    internal int Status(VideoNode? node,long now){
        if(node==null||!samples.TryGetValue(node,out var state))return 0;
        return now<state.Data?2:now<state.Quiet?-2:0;
    }
    internal int Ticket(VideoNode node)=>samples.TryGetValue(node,out var s)?s.Ticket:0;
    internal int Offset(VideoNode node)=>samples.TryGetValue(node,out var s)?s.Offset:0;
    internal void Advance(VideoNode node,int ticket){
        if(ticket>0&&samples.TryGetValue(node,out var s)&&s.Ticket==ticket)s.Offset=(s.Offset+2)%31;
    }
    internal bool Pending(VideoNode node,int profile,int ticket,long now)=>
        ticket>0&&samples.TryGetValue(node,out var s)&&s.Profile==profile&&s.Ticket==ticket&&now<s.Quiet;
    internal bool Add(VideoNode node,int port,bool udp,int packets,long now,int profile){
        if(packets<0||profile is <1 or >32||port is <1024 or >65535||udp&&packets<=Short)return false;
        if(!samples.TryGetValue(node,out var s)){
            if(packets is >Short and <BrowserTraffic.Threshold)return false;
            if(samples.Count>=MediaChoice.Limit)samples.Remove(samples.MinBy(x=>
                Math.Max(x.Value.Quiet,Math.Max(x.Value.Next,x.Value.Data))).Key);
            samples[node]=s=new();
        }
        if(packets>Short){
            // Even partial progress invalidates an outstanding comparison.
            // Only a full burst establishes a positive transfer window.
            if(packets>=BrowserTraffic.Threshold){s.Data=now+10000;s.Offset=0;}
            s.Quiet=s.Next=s.Port=s.Ticket=0;
        }else if(now>=s.Data&&now>=s.Quiet){
            if(now<s.Next&&s.Profile==profile){
                if(s.Port==port)return false; // a repeated event cannot extend its own window
                s.Ticket=sequence=sequence==int.MaxValue?1:sequence+1;
                s.Quiet=now+15000;s.Next=s.Port=0;
                return true;
            }
            if(s.Profile!=profile)s.Offset=0;
            s.Port=port;s.Profile=profile;s.Next=now+20000;
        }
        return false;
    }
}

public partial class Shell {
    CancellationTokenSource? trafficLife;
    int trafficWorkers;
    readonly MediaSignals signals=new();
    readonly System.Collections.Generic.HashSet<(VideoNode,bool,int)> measuring=new();
    long trafficStart;
    int trafficStarts;
    void StopTraffic(){
        StopDiscovery();
        trafficStart=0;trafficStarts=0;signals.Clear();rechecks=new();
        var cts=trafficLife;
        trafficLife=null;
        if(cts!=null){cts.Cancel();cts.Dispose();}
    }
    void SampleTraffic(int profile,bool udp,string host,IPAddress address,int localPort,int trial=0){
        if(preview||!running||shutting||VpnHold||!engine.Alive||wire==null||pending||
            cards[1].Rule.Effective<0||trafficWorkers>=3||localPort is <1024 or >65535)return;
        var node=endpoints.Verified(host,address);
        if(node==null)return;
        long now=Environment.TickCount64;
        if(now-trafficStart>=10000){trafficStart=now;trafficStarts=0;}
        if(trafficStarts>=6||!measuring.Add((node,udp,localPort)))return;
        var source=endpoints;
        int epoch=generation;
        trafficStarts++;
        trafficWorkers++;
        var stop=(trafficLife??=new()).Token;
        var adapter=wire;
        _=Measure();
        async Task Measure(){
            try{
                int packets=await Task.Factory.StartNew(()=>BrowserTraffic.Count(Engine.Root,
                    BrowserTraffic.Filter(adapter,address,localPort,udp),stop),stop,
                    TaskCreationOptions.LongRunning,TaskScheduler.Default);
                if(stop.IsCancellationRequested||generation!=epoch||!running||pending||shutting||VpnHold||!engine.Alive||!adapter.SameLink(wire)||
                   source!=endpoints||source.Verified(host,address)!=node||cards[1].Rule.Effective<0)return;
                bool receiving=packets>=BrowserTraffic.Threshold;
                if(receiving){
                    source.Received(node,DateTime.UtcNow);
                    if(wire?.Video!=node)nextVideo=default;
                }
                Log.Add(ActionKind.BrowserPackets,Area.YouTube,receiving?Outcome.Receiving:Outcome.Unverified,
                    profile,udp?1:0,packets,e:trial);
                if(signals.Add(node,localPort,udp,packets,Environment.TickCount64,profile)){
                    source.Observe(host,address);
                    nextVideo=default;
                    if(cards[1].Rule.Mode==0)_=RecheckMedia(node,profile-1,adapter,source,stop,packets);
                }
                if(cards[1].Rule.Mode==0){
                    if(receiving&&udp){mediaChoice.QuicWorks(node,Ranking.Now);Apply();}
                    else if(receiving&&mediaChoice.TcpWorks(node,profile-1,Ranking.Now))Apply();
                    else if(udp&&packets==0&&mediaChoice.EmptyQuic(node,Ranking.Now))Apply();
                }
            }catch(OperationCanceledException){}
            catch{if(!stop.IsCancellationRequested)Log.Add(ActionKind.BrowserPackets,Area.YouTube,Outcome.Unverified,profile,udp?1:0,-1,e:trial);}
            finally{trafficWorkers--;measuring.Remove((node,udp,localPort));}
        }
    }
}
