// MTProto transport implementation. See core.telegram.org/mtproto/mtproto-transports.
// Routing and packet framing adapted from Flowseal/tg-ws-proxy v1.12.0 (Flowseal-MIT.txt).
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
namespace EchiZAP;

internal sealed class TransportCipher : IDisposable {
    readonly Aes aes=Aes.Create();
    readonly byte[] counter;
    readonly byte[] blocks=new byte[4096],mask=new byte[4096];
    int next,limit;
    internal TransportCipher(byte[] header,byte[]? secret,bool returning){
        var material=header[8..56];
        if(returning) Array.Reverse(material);
        aes.Key=secret==null?material[..32]:SHA256.HashData(material[..32].Concat(secret).ToArray());
        counter=material[32..];
        CryptographicOperations.ZeroMemory(material);
    }
    internal void Apply(Span<byte> data){
        while(!data.IsEmpty){
            if(next==limit){
                next=0;limit=Math.Min(blocks.Length,((data.Length+15)/16)*16);
                for(int p=0;p<limit;p+=16){
                    counter.CopyTo(blocks,p);
                    for(int i=15;i>=0 && ++counter[i]==0;--i){}
                }
                aes.EncryptEcb(blocks.AsSpan(0,limit),mask,PaddingMode.None);
            }
            int n=Math.Min(data.Length,limit-next);
            for(int i=0;i<n;++i)data[i]^=mask[next+i];
            data=data[n..];next+=n;
        }
    }
    public void Dispose(){aes.Dispose();CryptographicOperations.ZeroMemory(mask);}
}
internal sealed class TgPipe : IDisposable {
    public readonly TransportCipher Send,Receive;
    public readonly byte[] Header;
    public TgPipe(short dc,uint tag,byte[]? secret=null){
        do Header=RandomNumberGenerator.GetBytes(64);
        while(Header[0]==0xef || BitConverter.ToUInt32(Header,4)==0 ||
            BitConverter.ToUInt32(Header) is 0x44414548 or 0x54534f50 or 0x20544547 or 0x4954504f or 0x02010316 or 0xdddddddd or 0xeeeeeeee);
        BinaryPrimitives.WriteUInt32LittleEndian(Header.AsSpan(56),tag);
        BinaryPrimitives.WriteInt16LittleEndian(Header.AsSpan(60),dc);
        Send=new(Header,secret,false);Receive=new(Header,secret,true);
        var tmp=Header.ToArray();Send.Apply(tmp);tmp.AsSpan(56).CopyTo(Header.AsSpan(56));
    }
    public void Dispose(){Send.Dispose();Receive.Dispose();}
}
internal sealed class TgUpstream:IDisposable {
    internal static readonly Dictionary<int,string> Dc=new(){{1,"149.154.175.50"},{2,"149.154.167.51"},{3,"149.154.175.100"},{4,"149.154.167.91"},{5,"149.154.171.5"},{203,"91.105.192.100"}};
    const string Shared="149.154.167.220";
    ClientWebSocket? ws;
    Stream? tcp;
    internal byte[]? ProxyKey;
    internal PublicNode? ProxyNode;
    HttpMessageInvoker? invoker;
    internal static TgUpstream PublicProxy(Stream stream,byte[] key,PublicNode node)=>new(){tcp=stream,Kind="MTProxy",PathId=4,ProxyKey=key,ProxyNode=node};
    internal static TgUpstream ForTest(NetworkStream stream,int path=0)=>new(){tcp=stream,PathId=path,Kind="Loopback"};
    internal bool Open=>ws?.State==WebSocketState.Open;
    internal bool FromPool;
    internal long TcpAt,TlsAt;
    internal string Kind="";
    internal int PathId;
    public void Dispose(){ws?.Dispose();tcp?.Dispose();invoker?.Dispose();}
    internal static async Task<TgUpstream> Connect(Wire w,int id,bool media,int path,CancellationToken cancel){
        var up=new TgUpstream{PathId=path};var watch=Stopwatch.StartNew();
        try{
            if(path==3){
                up.tcp=new NetworkStream(await w.Dial(Dc[id],443,cancel),true);
                up.Kind="TCP";
            }else{
                int webId=id==203?2:id;
                string domain="kws"+webId+((media && path!=1)?"-1":"")+".web.telegram.org";
                string target=path==2?domain:Shared;
                up.invoker=new HttpMessageInvoker(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
                    ConnectCallback=async (_,ct)=>{var socket=await w.Dial(target,443,ct);up.TcpAt=watch.ElapsedMilliseconds;return new NetworkStream(socket,true);},
                    PlaintextStreamFilter=(ctx,ct)=>{up.TlsAt=watch.ElapsedMilliseconds;return ValueTask.FromResult(ctx.PlaintextStream);}});
                up.ws=new ClientWebSocket();
                up.ws.Options.AddSubProtocol("binary");up.ws.Options.KeepAliveInterval=TimeSpan.FromSeconds(25);
                await up.ws.ConnectAsync(new Uri($"wss://{domain}/apiws"),up.invoker,cancel);
                up.Kind=path==2?"WS DNS":"WS";
            }
            return up;
        }catch{up.Dispose();throw;}
    }
    public ValueTask Write(ReadOnlyMemory<byte> packet,CancellationToken ct)=>tcp!=null?tcp.WriteAsync(packet,ct):ws!.SendAsync(packet,WebSocketMessageType.Binary,true,ct);
    public async ValueTask<int> Read(Memory<byte> data,CancellationToken ct){
        if(tcp!=null)return await tcp.ReadAsync(data,ct);
        while(true){
            var r=await ws!.ReceiveAsync(data,ct);
            if(r.MessageType!=WebSocketMessageType.Binary)return 0;
            if(r.Count>0)return r.Count;
        }
    }
}
internal sealed partial class TelegramBridge:IDisposable {
    static readonly byte[] Context="PulseLink-TG-1"u8.ToArray();
    readonly byte[] secret;
    readonly CancellationTokenSource life=new();
    readonly TcpListener listener;
    readonly SemaphoreSlim capacity=new(72);
    internal Func<Wire,int,bool,int,CancellationToken,Task<TgUpstream>> OpenDirect{get;init;}=TgUpstream.Connect;
    readonly ConcurrentDictionary<short,int> preferred=new();
    readonly ConcurrentDictionary<int,string> lastPath=new();
    public string Used{
        get{
            var live=active.Where(x=>x.Value>0).Select(x=>x.Key.Kind).Distinct().OrderBy(x=>x).ToArray();
            return live.Length>0?string.Join(" + ",live):string.Join(" + ",lastPath.Values.Distinct().OrderBy(x=>x));
        }
    }
    public async Task<Report> Measure(){
        async Task<Sample> Test(short id){
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            timeout.CancelAfter(9000);
            try{
                var sw=Stopwatch.StartNew();
                using var conn=await Route(id,timeout.Token,true);
                lastPath[id]=conn.Kind;
                int ms=(int)sw.ElapsedMilliseconds;
                return new(ms);
            }catch{lastPath.TryRemove(id,out _);return new(-1,Ui.L("недоступен","unavailable"));}
        }
        var values=await Task.WhenAll(Test(2),Test(4));
        return new Report(values[0],values[1],"DC2","DC4");
    }
    readonly ConcurrentDictionary<(int Id,string Kind),int> active=new();
    public long MediaBytes;
    readonly ConcurrentDictionary<(short,int),(bool Ok,long Until,long SlowUntil)> status=new();
    internal void Remember(short dc,int path,bool passed,long ms=0){
        if(path is <0 or >3)return;
        long now=Environment.TickCount64;
        status[(dc,path)]=(passed,now+(passed?300000:25000),passed&&ms>=1000?now+45000:0);
    }
    internal bool Known(short dc,int path,bool passed)=>status.TryGetValue((dc,path),out var s)&&s.Ok==passed&&s.Until>Environment.TickCount64;
    bool DeferSlowMedia(short dc,int path){
        if(Choice!=0||dc is not (-2 or -4)||path is not (0 or 1))return false;
        long now=Environment.TickCount64;
        return status.GetValueOrDefault((dc,path)).SlowUntil>now&&
            status.GetValueOrDefault((dc,1-path)).SlowUntil<=now&&!Known(dc,1-path,false);
    }
    internal sealed record Transfer(short Dc,int Path,long OpenMs,long FirstMs,bool Reused);
    internal volatile Transfer? LastTransfer;
    public void Favor(short dc,int path){if(Choice==0)preferred[dc]=path;}
    // Both names use Telegram's shared endpoint. Cold media connections try
    // the main name first until per-network evidence identifies a better one.
    public int Preferred(short dc)=>Choice switch{1=>0,2=>2,3=>3,_=>preferred.GetValueOrDefault(dc,dc is -2 or -4?1:0)};
    public async Task<int> TestRoute(short id,int path){
        var current=Adapter;int epoch=poolEpoch;
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            timeout.CancelAfter(4300);
            var sw=Stopwatch.StartNew();
            using var up=await OpenDirect(current,Math.Abs((int)id),id<0,path,timeout.Token);
            await BridgeTests.Confirm(up,id,timeout.Token);
            if(epoch!=poolEpoch||!current.SameLink(Adapter))return -2;
            int ms=(int)sw.ElapsedMilliseconds;
            Remember(id,path,true,ms);
            return ms;
        }catch{
            if(life.IsCancellationRequested||epoch!=poolEpoch||!current.SameLink(Adapter))return -2;
            Remember(id,path,false);
            return -1;
        }
    }
    public int Port {get;}
    public string Link=>"tg://proxy?server=127.0.0.1&port="+Port+"&secret=dd"+Convert.ToHexString(secret).ToLowerInvariant();
    public volatile Wire Adapter;
    public void Update(Wire w,int choice){
        if(!Adapter.SameLink(w) || Choice!=choice){ResetPool();preferred.Clear();status.Clear();lastPath.Clear();failed.Clear();}
        Adapter=w;Choice=choice;
    }
    public volatile int Choice;
    public int Sessions=>active.Values.Sum();
    public long InBytes,OutBytes;
    public string Dcs=>string.Join(", ",active.Where(x=>x.Value>0).Select(x=>x.Key.Id).Distinct().OrderBy(x=>x).Select(x=>"DC"+x));
    // DC4 messages and -4 media can fail independently. A healthy chat must
    // not clear a recent failure to fetch media from that data center.
    readonly ConcurrentDictionary<short,long> failed=new();
    public int LastFailed=>failed.Where(x=>x.Value>Environment.TickCount64).OrderByDescending(x=>x.Value).Select(x=>x.Key).FirstOrDefault();
    public bool RecentFailure=>LastFailed!=0;
    volatile bool closed;
    internal TelegramBridge(Wire w,string? store,int choice=0){
        Adapter=w;Choice=choice;
        int port=0;
        if(store==null)secret=RandomNumberGenerator.GetBytes(16);
        else{
            string file=Path.Combine(store,"loopback.bin");
            if(File.Exists(file)){
                var plain=LocalStore.Read(file,Context);
                if(plain.Length!=20)throw new IOException(Ui.L("Повреждены параметры локального прокси","Damaged local proxy settings"));
                secret=plain[..16];port=BitConverter.ToInt32(plain,16);
                if(port<1024||port>65535)throw new IOException(Ui.L("Неверный порт","Invalid port"));
            }else{
                secret=RandomNumberGenerator.GetBytes(16);
                port=1443;
                try{
                    if(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==port))port=0;
                }catch(PlatformNotSupportedException){port=0;}
            }
        }
        listener=new TcpListener(IPAddress.Loopback,port){ExclusiveAddressUse=true};
        listener.Start(96);Port=((IPEndPoint)listener.LocalEndpoint).Port;
        try{
            if(store!=null&&!File.Exists(Path.Combine(store,"loopback.bin"))){
                LocalStore.Write(Path.Combine(store,"loopback.bin"),secret.Concat(BitConverter.GetBytes(Port)).ToArray(),Context,false);
            }
        }catch{listener.Stop();throw;}
        _=Serve(life.Token);
    }
    async Task Serve(CancellationToken ct){
        while(!ct.IsCancellationRequested){
            try{
                var c=await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if(!capacity.Wait(0)){c.Dispose();continue;}
                _=Handle(c,ct);
            }catch when(ct.IsCancellationRequested){break;}
            catch{await Task.Delay(250);}
        }
    }
    async Task Handle(TcpClient conn,CancellationToken ct){
        (int Id,string Kind)? session=null;
        int epoch=poolEpoch;
        short validated=0;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using(conn)try{
            conn.NoDelay=true;
            var stream=conn.GetStream();
            cts.CancelAfter(8000);
            byte[] hello=new byte[64];await stream.ReadExactlyAsync(hello,cts.Token);
            using var fromClient=new TransportCipher(hello,secret,false);
            using var toClient=new TransportCipher(hello,secret,true);
            fromClient.Apply(hello);
            uint protocol=BitConverter.ToUInt32(hello,56);
            if(protocol!=0xdddddddd && protocol!=0xeeeeeeee && protocol!=0xefefefef)return;
            short dc=BitConverter.ToInt16(hello,60);
            int id=Math.Abs((int)dc);
            if(!TgUpstream.Dc.ContainsKey(id))return;
            validated=dc;
            epoch=poolEpoch;
            cts.CancelAfter(Timeout.Infinite);
            var started=Environment.TickCount64;
            using var upstream=await Route(dc,cts.Token);
            long opened=Environment.TickCount64-started;
            using var relay=new TgPipe(dc,protocol,upstream.ProxyKey);
            void Failed(){
                if(epoch!=poolEpoch||ct.IsCancellationRequested)return;
                Remember(dc,upstream.PathId,false);
                if(upstream.ProxyNode is {} node)Pool?.Reject(node,dc);
                failed[dc]=Environment.TickCount64+45000;
                SupportLog.Current.Add(ActionKind.Fault,Area.Telegram,Outcome.NoReply,upstream.PathId+1,dc);
            }
            cts.CancelAfter(9000);
            try{await upstream.Write(relay.Header,cts.Token);}
            catch{Failed();return;}
            cts.CancelAfter(Timeout.Infinite);
            void Received(long waitMs){
                if(ct.IsCancellationRequested)return;
                session=(id,upstream.Kind);
                active.AddOrUpdate(session.Value,1,(_,v)=>v+1);
                if(epoch!=poolEpoch)return;
                Interlocked.Exchange(ref LastConnect,opened);
                LastTransfer=new(dc,upstream.PathId,opened,waitMs,upstream.FromPool);
                Remember(dc,upstream.PathId,true,opened+waitMs);
                failed.TryRemove(dc,out _);
                SupportLog.Current.Add(ActionKind.Connection,Area.Telegram,Outcome.Connected,upstream.PathId+1,dc,(int)opened,(int)waitMs,upstream.FromPool?1:0);
                if(upstream.Open){
                    int next=DeferSlowMedia(dc,upstream.PathId)?1-upstream.PathId:upstream.PathId;
                    if(next==upstream.PathId||Known(dc,next,true))Refill(dc,next);
                }
            }
            if(!await Forward(stream,fromClient,toClient,relay,upstream,protocol,dc<0,cts.Token,Received))Failed();
        }catch{
            if(validated!=0&&epoch==poolEpoch&&!ct.IsCancellationRequested){
                SupportLog.Current.Add(ActionKind.Fault,Area.Telegram,Outcome.Failed,a:validated);
                failed[validated]=Environment.TickCount64+45000;
            }
        }finally{
            if(session is {} key)active.AddOrUpdate(key,0,(_,v)=>Math.Max(0,v-1));
            capacity.Release();
        }
    }
    // A WebSocket upgrade is not an MTProto response. Start a deadline only
    // when the first client packet is ready. Never replay it on a second route.
    internal async Task<bool> Forward(NetworkStream stream,TransportCipher from,TransportCipher to,TgPipe relay,TgUpstream upstream,
        uint protocol,bool media,CancellationToken stop,Action<long> received,int replyMs=9000){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        object gate=new();
        bool waiting=false,replied=false,writing=false;
        long sentAt=0;
        void Sending(bool start){
            lock(gate){
                writing=start;
                if(!start||replied)return;
                sentAt=Environment.TickCount64;waiting=true;limit.CancelAfter(replyMs);
            }
        }
        void Incoming(){
            long waitMs;
            lock(gate){
                waitMs=waiting?Environment.TickCount64-sentAt:0;
                replied=true;limit.CancelAfter(Timeout.Infinite);
            }
            received(waitMs);
        }
        var send=Push(stream,from,relay,upstream,protocol,limit.Token,Sending);
        var receive=Pull(stream,to,relay,upstream,media,limit.Token,Incoming);
        await Task.WhenAny(send,receive);
        // A local client can close an unused socket or abandon a request.
        // A local disconnect alone must not penalize the server.
        bool remoteEnded=receive.IsCompleted||limit.IsCancellationRequested;
        limit.Cancel();
        try{await Task.WhenAll(send,receive);}catch{}
        return stop.IsCancellationRequested||!waiting||replied||(!remoteEnded&&!writing);
    }
    async Task Push(NetworkStream c,TransportCipher from,TgPipe relay,TgUpstream server,uint tag,CancellationToken ct,Action<bool>? sending=null){
        var header=new byte[4];
        while(true){
            int h=tag==0xefefefef?1:4;
            await c.ReadExactlyAsync(header.AsMemory(0,h),ct);from.Apply(header.AsSpan(0,h));
            int size;
            if(h==1){
                size=header[0]&127;
                if(size==127){
                    await c.ReadExactlyAsync(header.AsMemory(1,3),ct);from.Apply(header.AsSpan(1,3));h=4;
                    size=(int)(BitConverter.ToUInt32(header)>>8);
                }
                size*=4;
            }else size=BitConverter.ToInt32(header)&0x7fffffff;
            if(size<=0||size>4*1024*1024)throw new IOException(Ui.L("Размер пакета","Packet size"));
            var buffer=ArrayPool<byte>.Shared.Rent(h+size);
            try{
                header.AsSpan(0,h).CopyTo(buffer);
                await c.ReadExactlyAsync(buffer.AsMemory(h,size),ct);from.Apply(buffer.AsSpan(h,size));
                relay.Send.Apply(buffer.AsSpan(0,h+size));
                sending?.Invoke(true);
                await server.Write(buffer.AsMemory(0,h+size),ct);
                sending?.Invoke(false);sending=null;
                Interlocked.Add(ref OutBytes,h+size);
            }finally{ArrayPool<byte>.Shared.Return(buffer,true);}
        }
    }
    async Task Pull(NetworkStream c,TransportCipher to,TgPipe relay,TgUpstream server,bool media,CancellationToken ct,Action? incoming=null){
        var b=ArrayPool<byte>.Shared.Rent(65536);
        try{
            int n;
            while((n=await server.Read(b,ct))>0){
                incoming?.Invoke();incoming=null;
                relay.Receive.Apply(b.AsSpan(0,n));to.Apply(b.AsSpan(0,n));
                await c.WriteAsync(b.AsMemory(0,n),ct);Interlocked.Add(ref InBytes,n);if(media)Interlocked.Add(ref MediaBytes,n);
            }
        }finally{ArrayPool<byte>.Shared.Return(b,true);}
    }
    public void Dispose(){
        if(closed)return;closed=true;Pool?.Dispose();Pool=null;life.Cancel();ResetPool();listener.Stop();life.Dispose();
    }
}
