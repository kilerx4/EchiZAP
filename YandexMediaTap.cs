using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

// Passive discovery for a Yandex tab that has no entry in either DNS cache.
// FLOW and SOCKET contain process metadata, never a packet. NETWORK has no
// process id, so never open it on a prefix or without a verified 4-tuple.
internal sealed class YandexMediaTap {
    const int Flow=2,Socket=3;
    const ulong PassiveFlags=1|4|16; // SNIFF | RECV_ONLY | NO_INSTALL
    const int Limit=8;
    static readonly string[] installed=new[]{
        Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.ProgramFiles
    }.Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified)
        .Select(p=>Path.Combine(p,"Yandex","YandexBrowser","Application","browser.exe")).ToArray();
    internal static bool Installed(string? path)=>installed.Contains(path,StringComparer.OrdinalIgnoreCase);
    static int Session(){using var p=Process.GetCurrentProcess();return p.SessionId;}
    static readonly int session=Session();
    static bool IsBrowser(Process p){
        try{return p.SessionId==session&&!p.HasExited&&Installed(p.MainModule?.FileName);}
        catch{return false;}
    }
    static bool IsBrowser(int id){
        try{using var p=Process.GetProcessById(id);return IsBrowser(p);}
        catch{return false;}
    }
    static int[] Candidates(){
        var pids=new List<int>();
        foreach(var p in Process.GetProcessesByName("browser")){
            using(p)if(IsBrowser(p))pids.Add(p.Id);
        }
        return pids.Order().Take(64).ToArray();
    }

    internal static string Events(int[] ids,bool bind){
        if(ids.Length is 0 or >64||ids.Any(id=>id<=0))return "false";
        string owners=string.Join(" or ",ids.Select(id=>FormattableString.Invariant($"processId=={id}")));
        // Some Windows network providers deliver BIND but no CONNECT.
        // On BIND the local ephemeral port is all we need.
        return $"tcp and ({owners}) and "+(bind?"event==3":
            $"event==1 and outbound and !loopback and remotePort==443 and {CaptureScope.GoogleObservation}");
    }
    internal static string First(Wire wire,IPAddress server,int port){
        if(wire.Index<=0||wire.Address.GetAddressBytes().Length!=4||port is <1024 or >65535||
            server.GetAddressBytes().Length!=4||!CaptureScope.IsGoogle(server)||!PublicNode.Public(server))
            return "false";
        return FormattableString.Invariant($"outbound and !loopback and ip and ifIdx=={wire.Index} and tcp and localAddr=={wire.Address} and remoteAddr=={server} and localPort=={port} and remotePort==443 and tcp.PayloadLength>0");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    delegate IntPtr Open(string filter,int layer,short priority,ulong flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate bool Receive(IntPtr handle,[Out]byte[]? packet,uint length,out uint bytes,[Out]byte[] metadata);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate bool Close(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate bool Shutdown(IntPtr handle,int how);
    [DllImport("iphlpapi.dll")]
    static extern int GetExtendedTcpTable(IntPtr buf,ref int length,bool sort,int family,int type,int unused);

    readonly Wire wire;
    readonly Action<VideoNode> found;
    readonly Open open;
    readonly Receive receive;
    readonly Close close;
    readonly Shutdown shutdown;
    // FLOW can arrive while a BIND worker is still waiting for SYN_SENT.
    // Retain one follow-up lookup on that worker if BIND found no peer.
    internal sealed class Arrivals {
        enum Phase { Binding, FlowPending, Flow, Done }
        readonly Dictionary<(int Id,int Port),Phase> recent=new();
        int workers,starts;
        long window;
        internal int Workers{get{lock(recent)return workers;}}
        internal bool TryStart(int id,int port,bool bound,long now){
            lock(recent){
                if(now-window>=1000){
                    window=now;starts=0;
                    foreach(var key in recent.Where(p=>p.Value==Phase.Done).Select(p=>p.Key).ToArray())
                        recent.Remove(key);
                }
                var keyPair=(id,port);
                if(recent.TryGetValue(keyPair,out var phase)){
                    if(!bound&&phase==Phase.Binding)recent[keyPair]=Phase.FlowPending;
                    return false;
                }
                if(workers>=Limit||starts>=48)return false;
                workers++;starts++;
                recent[keyPair]=bound?Phase.Binding:Phase.Flow;
                return true;
            }
        }
        internal bool RetryOrFinish(int id,int port,bool located,bool cancelled){
            lock(recent){
                var key=(id,port);
                if(!cancelled&&!located&&recent[key]==Phase.FlowPending){
                    recent[key]=Phase.Flow;
                    return true;
                }
                if(located&&!cancelled)recent[key]=Phase.Done;
                else recent.Remove(key);
                workers--;
                return false;
            }
        }
    }
    readonly Arrivals arrivals=new();
    readonly Func<IPAddress,bool> eligible;
    YandexMediaTap(IntPtr lib,Wire wire,Action<VideoNode> found,Func<IPAddress,bool> eligible){
        this.eligible=eligible;
        this.wire=wire;this.found=found;
        T Fn<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib,name));
        open=Fn<Open>("WinDivertOpen");receive=Fn<Receive>("WinDivertRecv");close=Fn<Close>("WinDivertClose");
        shutdown=Fn<Shutdown>("WinDivertShutdown");
    }
    internal static async Task Listen(Wire wire,Action<VideoNode> found,CancellationToken cancel,Func<IPAddress,bool>? eligible=null){
        if(cancel.IsCancellationRequested)return;
        var lib=NativeLibrary.Load(Path.Combine(Engine.Root,"WinDivert.dll"));
        try{
            var tap=new YandexMediaTap(lib,wire,found,eligible??(_=>false));
            try{await tap.Monitor(cancel).ConfigureAwait(false);}
            finally{
                while(tap.arrivals.Workers>0)await Task.Delay(20).ConfigureAwait(false);
            }
        }finally{NativeLibrary.Free(lib);}
    }
    async Task Monitor(CancellationToken cancel){
        while(!cancel.IsCancellationRequested){
            var ids=Candidates();
            using var batch=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            Task Watch(int layer)=>Task.Factory.StartNew(()=>ReadEvents(ids,layer,batch.Token),
                CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            Task[] readers=ids.Length==0?[]:[Watch(Socket),Watch(Flow)];
            try{
                do{
                    await Task.Delay(8000,cancel).ConfigureAwait(false);
                }while(readers.Length>0&&readers.All(t=>!t.IsCompleted)&&ids.SequenceEqual(Candidates()));
                if(readers.Length>0&&readers.All(t=>t.IsCompleted)&&!cancel.IsCancellationRequested)
                    throw new IOException("Passive listeners unavailable");
            }finally{
                batch.Cancel();
                await Task.WhenAll(readers).ConfigureAwait(false);
            }
        }
    }

    void Read(string filter,int layer,CancellationToken token,Action<IntPtr> loop){
        if(filter=="false"||token.IsCancellationRequested)return;
        var handle=open(filter,layer,1357,PassiveFlags);
        if(handle==IntPtr.Zero||handle==new IntPtr(-1))return;
        try{
            // Wake the pending read first. Dispose the registration before
            // closing the handle so a reused native handle can never be closed.
            using var registration=token.Register(()=>shutdown(handle,1));
            if(!token.IsCancellationRequested)loop(handle);
        }finally{close(handle);}
    }

    void ReadEvents(int[] ids,int layer,CancellationToken cancel){
        Read(Events(ids,layer==Socket),layer,cancel,handle=>{
            var meta=new byte[80];
            while(!cancel.IsCancellationRequested&&receive(handle,null,0,out _,meta)){
                if(cancel.IsCancellationRequested)break;
                if(meta[8]!=layer||meta[9]!=(layer==Socket?3:1)||meta[72]!=6||(meta[10]&16)!=0)continue;
                int id=BitConverter.ToInt32(meta,32),port=BitConverter.ToUInt16(meta,68);
                if(port<1024||!ids.Contains(id))continue;
                Queue(id,port,layer==Socket,cancel);
            }
        });
    }

    void Queue(int id,int port,bool bound,CancellationToken cancel){
        if(!arrivals.TryStart(id,port,bound,Environment.TickCount64))return;
        _=Task.Run(()=>{
            bool retry=false;
            do{
                bool located=false;
                try{
                    if(cancel.IsCancellationRequested||!IsBrowser(id))continue;
                    // Allow BIND to reach SYN_SENT. FLOW gets a single fresh
                    // lookup only if BIND missed the socket.
                    var ip=Locate(id,port);
                    if(bound&&ip==null&&!cancel.WaitHandle.WaitOne(3))ip=Locate(id,port);
                    if(ip==null||cancel.IsCancellationRequested)continue;
                    located=true;
                    if(eligible(ip))_=YandexGate.Issue(ip,port,cancel);
                    Inspect(id,port,ip,cancel);
                }catch{/* This optional observer is never on the forwarding path. */}
                finally{
                    retry=arrivals.RetryOrFinish(id,port,located,cancel.IsCancellationRequested);
                    bound=false;
                }
            }while(retry);
        });
    }

    IPAddress? Locate(int id,int port){
        // MIB_TCPTABLE_OWNER_PID. Match process and port before consuming
        // any peer address. Do not retain the table or any connection list.
        int capacity=256*1024;
        var block=Marshal.AllocHGlobal(capacity);
        try{
            int size=capacity;
            if(GetExtendedTcpTable(block,ref size,false,2,5,0)!=0)return null;
            int count=Marshal.ReadInt32(block);
            if(count<0||count>(capacity-4)/24)return null;
            int source=BitConverter.ToInt32(wire.Address.GetAddressBytes());
            for(int i=0;i<count;i++){
                IntPtr row=block+(4+24*i);
                int Port(int offset)=>unchecked((ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row,offset)));
                if(Marshal.ReadInt32(row,20)!=id||Port(8)!=port||Port(16)!=443||
                    Marshal.ReadInt32(row,4)!=source||Marshal.ReadInt32(row) is not (3 or 5))continue;
                var remote=new IPAddress((long)(uint)Marshal.ReadInt32(row,12));
                if(CaptureScope.IsGoogle(remote)&&PublicNode.Public(remote))return remote;
            }
        }finally{Marshal.FreeHGlobal(block);}
        return null;
    }

    void Inspect(int id,int port,IPAddress address,CancellationToken cancel){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(1400);
        Read(First(wire,address,port),0,limit.Token,handle=>{
            var meta=new byte[80];
            var packet=new byte[18432];
            using var hello=new YandexHello();
            try{
                for(int i=0;i<12&&!limit.IsCancellationRequested;i++){
                    if(!receive(handle,packet,(uint)packet.Length,out var n,meta)||n>packet.Length||
                       !YandexHello.Payload(packet.AsSpan(0,(int)n),wire.Address,address,port,out int start,out uint seq))return;
                    if(!hello.Add(packet.AsSpan(start,(int)n-start),seq,out var name))continue;
                    if(name!=null&&!limit.IsCancellationRequested&&IsBrowser(id)&&
                        address.Equals(Locate(id,port))&&VideoNode.Verify(name,address,[]) is {} node)
                        found(node);
                    return;
                }
            }finally{Array.Clear(packet);}
        });
    }
}

public partial class Shell {
    CancellationTokenSource? discoveryLife;
    TaskCompletionSource? videoWake;
    void StopDiscovery(){
        learned.Clear();
        discoveryLife?.Cancel();
        discoveryLife=null;
        videoWake?.TrySetResult();
        videoWake=null;
    }
    bool warnedDiscovery;
    void StartDiscovery(){
        if(discoveryLife!=null||preview||!prefs.YandexDiscovery||!running||VpnHold||pending||
            shutting||!engine.Alive||wire==null||cards[1].Rule.Effective<0)return;
        var source=endpoints;
        var adapter=wire with{Video=null};
        var life=discoveryLife=new CancellationTokenSource();
        var token=life.Token;
        void Found(VideoNode node){
            if(token.IsCancellationRequested||Dispatcher.HasShutdownStarted)return;
            Dispatcher.BeginInvoke(new Action(()=>{
                if(token.IsCancellationRequested||life!=discoveryLife||shutting||!running||!engine.Alive||
                    VpnHold||pending||!prefs.YandexDiscovery||source!=endpoints||
                    !adapter.SameLink(wire)||cards[1].Rule.Effective<0)return;
                bool added=source.Learn(node,DateTime.UtcNow);
                bool present=source.Verified(node.Host,node.Address)==node;
                if(!added&&!present)return;
                // DNS may already know the next server, but its TCP route can
                // still stall. Only a verified Yandex tuple starts this check.
                if(cards[1].Rule.Mode==0&&!prefs.Quiet&&mediaChoice.Find(node,Ranking.Now)==null&&
                    signals.Status(node,Environment.TickCount64)!=2){
                    learned.Add(node,Environment.TickCount64);
                    if(present)PrimeDiscovered();
                }
                if(!added)return;
                nextVideo=default;
                videoWake?.TrySetResult();
                Step();
            }));
        }
        _=Observe();
        async Task Observe(){
            try{
                await Task.Run(()=>YandexMediaTap.Listen(adapter,Found,token,source.NeedsGate),token);
            }catch(OperationCanceledException) when(token.IsCancellationRequested){}
            catch{
                // DNS discovery and the active engine continue independently.
                if(!token.IsCancellationRequested&&!shutting&&!warnedDiscovery){
                    warnedDiscovery=true;
                    Event(Ui.L("YouTube · поиск в Яндексе недоступен. Используем DNS.",
                               "YouTube · Yandex detection unavailable. Using DNS."),Card.Amber);
                }
            }finally{
                if(discoveryLife==life)discoveryLife=null;
                life.Dispose();
            }
        }
    }

    Task WaitForVideo(){
        var delay=Task.Delay((int)Math.Clamp((nextVideo-DateTime.UtcNow).TotalMilliseconds,20,4000));
        videoWake=new(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.WhenAny(delay,videoWake.Task);
    }
}
