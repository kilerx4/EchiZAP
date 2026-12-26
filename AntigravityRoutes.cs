using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

// One explicitly requested Antigravity session. SmartDNS results are never
// placed in the system resolver or the EchiZAP-wide DNS pool.
internal sealed class AntigravityRoutes : IDisposable {
    internal static bool Accepts(string name)=>name is
        "cloudcode-pa.googleapis.com" or "daily-cloudcode-pa.googleapis.com" or
        "daily-cloudcode-pa.sandbox.googleapis.com" or "cloudaicompanion.googleapis.com" or
        "cloudaicompanion.sandbox.googleapis.com" or "antigravity-pa.googleapis.com" or
        "antigravity.googleapis.com" or "aicode.googleapis.com" or
        "generativelanguage.googleapis.com" or "aiplatform.googleapis.com";
    internal static bool Candidate(IPAddress ip)=>PublicNode.Public(ip)&&!CaptureScope.IsGoogle(ip)&&
        !ip.Equals(IPAddress.Parse("8.6.112.0"))&&!ip.Equals(IPAddress.Parse("8.47.69.0"));

    readonly List<HttpClient> clients=new();
    readonly DnsPool.Server[] sources;
    readonly Func<Wire,string,IPAddress,CancellationToken,Task> check;
    readonly Func<Wire,IPAddress,CancellationToken,Task<Socket>> connect;
    internal volatile string LastProvider="";
    internal AntigravityRoutes(){
        // Provider defaults from vezlin1/antigravity-bypass-russia, 1da2cbc.
        sources=[
            DnsPool.Provider("Pereval","free.pereval.top","153.80.200.170",clients),
            DnsPool.Provider("MagicDNS","dns.magicdns.ru","217.144.190.216",clients),
            DnsPool.Provider("MagicDNS","dns.magicdns.ru","109.120.187.249",clients)
        ];
        check=Preflight;
        connect=(wire,ip,ct)=>wire.Dial(ip.ToString(),443,ct);
    }
    internal AntigravityRoutes(DnsPool.Server[] testSources,Func<Wire,string,IPAddress,CancellationToken,Task> testCheck,
        Func<Wire,IPAddress,CancellationToken,Task<Socket>> testConnect){
        sources=testSources;check=testCheck;connect=testConnect;
    }
    sealed record Choice(Wire Network,IPAddress Address,int Source,long Until);
    sealed record Ready(Choice Path,Socket Socket):IDisposable {
        public void Dispose()=>Socket.Dispose();
    }
    sealed class State {
        internal readonly SemaphoreSlim Gate=new(1,1);
        internal Choice? Current;
        internal int Skip=-1;
        internal long FailedUntil;
    }
    readonly ConcurrentDictionary<string,State> states=new();
    static async Task Preflight(Wire wire,string host,IPAddress ip,CancellationToken ct){
        // A DNS answer or a TCP handshake alone is insufficient. Verify the
        // actual Google certificate and status over a disposable connection.
        using var http=new HttpClient(new SocketsHttpHandler{
            UseCookies=false,UseProxy=false,AllowAutoRedirect=false,MaxResponseHeadersLength=32,
            ConnectCallback=async (_,token)=>new NetworkStream(await wire.Dial(ip.ToString(),443,token).ConfigureAwait(false),true)
        });
        using var request=new HttpRequestMessage(HttpMethod.Head,"https://"+host+"/");
        using var reply=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        if((int)reply.StatusCode is <200 or >=500 or 403 or 407 or 421 or 429)throw new IOException("Smart route unavailable");
    }
    internal Task<Socket> Open(string host,CancellationToken ct){
        if(!Accepts(host))return Antigravity.Dial(host,ct);
        return OpenSmart(Wire.Detect()??throw new IOException("No link"),host,ct);
    }
    internal void Reject(string host,IPAddress address){
        if(!states.TryGetValue(host,out var state))return;
        if(Volatile.Read(ref state.Current) is {} prior&&prior.Address.Equals(address)){
            Interlocked.CompareExchange(ref state.Current,null,prior);
            Volatile.Write(ref state.Skip,prior.Source);
        }
    }
    internal async Task<Socket> OpenSmart(Wire wire,string host,CancellationToken ct){
        if(!Accepts(host))throw new IOException("Not an AI endpoint");
        var state=states.GetOrAdd(host,_=>new State());
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            var cached=Volatile.Read(ref state.Current);
            if(cached!=null&&cached.Network.SameLink(wire)&&cached.Until>Environment.TickCount64){
                using var reuse=CancellationTokenSource.CreateLinkedTokenSource(ct);
                reuse.CancelAfter(1400);
                try{return await connect(wire,cached.Address,reuse.Token).ConfigureAwait(false);}
                catch when(!ct.IsCancellationRequested){Reject(host,cached.Address);}
            }
            if(state.FailedUntil>Environment.TickCount64)throw new IOException("Smart route retry pending");
            int skip=Interlocked.Exchange(ref state.Skip,-1);
            var order=Enumerable.Range(0,sources.Length).OrderBy(i=>i==skip).ToArray();
            async Task<Ready> TrySource(int index,CancellationToken token){
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(5000);
                var answer=await sources[index].Query(host,1,limit.Token).ConfigureAwait(false);
                var address=answer.Ips.FirstOrDefault(Candidate)??throw new IOException("No alternate route");
                long until=Environment.TickCount64+Math.Clamp(answer.Seconds,0,60)*1000;
                await check(wire,host,address,limit.Token).ConfigureAwait(false);
                var socket=await connect(wire,address,limit.Token).ConfigureAwait(false);
                return new(new(wire,address,index,until),socket);
            }
            try{
                var winner=await Connector.First(order,220,TrySource,ct).ConfigureAwait(false);
                Volatile.Write(ref state.Current,winner.Path);
                LastProvider=sources[winner.Path.Source].Name;
                return winner.Socket;
            }catch when(!ct.IsCancellationRequested){
                state.FailedUntil=Environment.TickCount64+2500;
                throw;
            }
        }finally{state.Gate.Release();}
    }
    public void Dispose(){
        foreach(var client in clients)client.Dispose();
    }
}
