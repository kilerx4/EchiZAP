using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal sealed partial class DnsPool:IDisposable {
    internal sealed class Server(string name,Func<string,int,CancellationToken,Task<DnsMessage.Answer>> query){
        internal readonly string Name=name;
        internal readonly Func<string,int,CancellationToken,Task<DnsMessage.Answer>> Query=query;
        internal long Retry;
        internal double Time=double.PositiveInfinity;
        internal int Samples;
    }
    readonly List<HttpClient> clients=new();
    readonly Server[] servers;
    readonly object gate=new();
    readonly Dictionary<(string,int),(long until,IPAddress[] ips)> cache=new();
    readonly Dictionary<(string,int),Task<IPAddress[]>> pending=new();
    readonly CancellationTokenSource life=new();
    long next;
    Task? benchmark;
    readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    static long Now=>Environment.TickCount64;
    internal DnsPool(params Server[] tests){
        servers=tests.Length>0?tests:new[]{
            Provider("Cloudflare","cloudflare-dns.com","1.1.1.1"),
            Provider("Quad9","dns.quad9.net","9.9.9.9")
        };
    }
    Server Provider(string label,string name,string ip)=>Provider(label,name,ip,clients);
    internal static Server Provider(string label,string name,string ip,List<HttpClient> clients){
        // Numeric bootstrap on the physical link. The HTTPS URI retains the provider
        // hostname for SNI and normal certificate verification. No DNS recursion.
        var http=new HttpClient(new SocketsHttpHandler{
            UseCookies=false,UseProxy=false,AllowAutoRedirect=false,MaxConnectionsPerServer=6,
            PooledConnectionLifetime=TimeSpan.FromMinutes(5),
            ConnectCallback=async (_,ct)=>{
                var wire=Wire.Detect()??throw new IOException("No physical link");
                return new NetworkStream(await wire.Dial(ip,443,ct).ConfigureAwait(false),true);
            }
        }){MaxResponseContentBufferSize=65535,Timeout=Timeout.InfiniteTimeSpan};
        clients.Add(http);
        return new(label,async(host,type,ct)=>{
            using var request=new HttpRequestMessage(HttpMethod.Post,"https://"+name+"/dns-query"){
                Version=HttpVersion.Version20,VersionPolicy=HttpVersionPolicy.RequestVersionOrLower,
                Content=new ByteArrayContent(DnsMessage.Question(host,type))
            };
            request.Content.Headers.ContentType=new("application/dns-message");
            request.Headers.Accept.ParseAdd("application/dns-message");
            using var response=await http.SendAsync(request,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||
               !string.Equals(response.Content.Headers.ContentType?.MediaType,"application/dns-message",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Invalid DoH response");
            var result=DnsMessage.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),host,type);
            int age=(int)Math.Clamp(response.Headers.Age?.TotalSeconds??0,0,120);
            return result with{Seconds=Math.Max(0,result.Seconds-age)};
        });
    }
    Server[] Ranked()=>servers.Where(s=>s.Retry<=Now).OrderBy(s=>s.Time).ToArray();
    internal string Status{
        get{lock(gate){
            var best=Ranked().FirstOrDefault();
            return best!=null&&double.IsFinite(best.Time)?$"{best.Name} · {Math.Max(1,Math.Round(best.Time))}"+Ui.L(" мс"," ms"):
                benchmark==null?Ui.L("Ожидание запроса","Waiting for a query"):
                benchmark.IsCompleted?Ui.L("Серверы недоступны","Resolvers unavailable"):Ui.L("Выбор сервера…","Choosing a resolver…");
        }}
    }
    internal string Results{
        get{lock(gate)return string.Join(", ",servers.Select(s=>s.Name+" "+
            (s.Retry<=Now&&double.IsFinite(s.Time)?$"{s.Time:F0} ms":"unavailable")));}
    }
    async Task<DnsMessage.Answer> Ask(Server server,string host,int type,int timeout,bool probe){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        limit.CancelAfter(timeout);
        var timer=Stopwatch.StartNew();
        try{
            var answer=await server.Query(host,type,limit.Token).ConfigureAwait(false);
            double ms=timer.Elapsed.TotalMilliseconds;
            lock(gate){
                // Drop TCP/TLS startup cost once a warm connection is available.
                server.Time=server.Samples++<2?ms:server.Time*0.6+ms*0.4;
                server.Retry=0;
            }
            return answer;
        }catch(Exception e){
            lock(gate){
                // An absent name or invalid answer for one public proxy must not
                // disable that resolver for every other service.
                if(probe||e is not InvalidDataException){
                    server.Time=double.PositiveInfinity;
                    server.Samples=0;
                    server.Retry=Now+20000;
                    if(!probe)next=Math.Min(next,server.Retry);
                }
            }
            throw;
        }
    }
    async Task Measure(Server server){
        try{
            for(int i=0;i<3;i++){
                await Ask(server,"example.com",1,1600,true).ConfigureAwait(false);
                ready.TrySetResult();
            }
        }catch{/* Another resolver can still succeed. */}
    }
    internal Task Benchmark(){
        lock(gate){
            if(benchmark==null||benchmark.IsCompleted&&Now>=next){
                next=Now+300000;
                benchmark=Task.Run(async()=>{
                    try{await Task.WhenAll(servers.Select(Measure));}
                    finally{
                        lock(gate)if(!Ranked().Any(s=>double.IsFinite(s.Time)))next=Now+20000;
                        ready.TrySetResult();
                    }
                });
            }
            return benchmark;
        }
    }
    async Task<IPAddress[]> Resolve((string host,int type) key){
        try{
            _=Benchmark();
            await ready.Task.ConfigureAwait(false);
            Server[] list;
            lock(gate)list=Ranked();
            foreach(var server in list){
                lock(gate)if(server.Retry>Now)continue;
                life.Token.ThrowIfCancellationRequested();
                try{
                    var result=await Ask(server,key.host,key.type,1050,false).ConfigureAwait(false);
                    if(result.Seconds>0)lock(gate){
                        if(cache.Count>=512)cache.Clear();
                        cache[key]=(Now+result.Seconds*1000,result.Ips);
                    }
                    return result.Ips;
                }catch when(!life.IsCancellationRequested){ }
            }
            throw new IOException("DoH unavailable");
        }finally{lock(gate)pending.Remove(key);}
    }
    internal async Task<DnsMessage.Answer> VideoAnswer(string host,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!VideoNode.MediaHost(host))return new([],0);
        async Task<DnsMessage.Answer> Read(Server s){
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,life.Token);
            stop.CancelAfter(1700);
            try{return await s.Query(host,1,stop.Token).ConfigureAwait(false);}
            catch{return new([],0);}
        }
        // A provider cache outside Google needs two independent, current answers.
        // Never combine one resolver's old answer with a different resolver's new one.
        var groups=await Task.WhenAll(servers.Where(s=>s.Name is "Cloudflare" or "Quad9")
            .DistinctBy(s=>s.Name).Select(Read)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var fresh=groups.Where(g=>g.Seconds>0).ToArray();
        var ips=fresh.SelectMany(g=>g.Ips).Distinct().Where(ip=>PublicNode.Public(ip)&&
            (CaptureScope.IsGoogle(ip)||fresh.Count(g=>g.Ips.Contains(ip))>=2)).ToArray();
        if(ips.Length==0)return new([],0);
        return new(ips,fresh.Where(g=>g.Ips.Any(ips.Contains)).Min(g=>g.Seconds));
    }
    internal Task<IPAddress[]> Lookup(string host,int type,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var key=(host,type);
        lock(gate){
            if(cache.TryGetValue(key,out var stored)&&stored.until>Now)return Task.FromResult(stored.ips);
            if(!pending.TryGetValue(key,out var task))pending[key]=task=Task.Run(()=>Resolve(key));
            return task.WaitAsync(ct);
        }
    }
    public void Dispose(){
        life.Cancel();
        foreach(var client in clients)client.Dispose();
    }
}

internal static partial class SecureDns {
    static volatile DnsPool? pool;
    internal static bool Protected=>pool!=null;
    internal static string Status=>pool?.Status??Ui.L("DNS Windows","Windows DNS");
    internal static Task<DnsMessage.Answer> VideoAnswer(string host,CancellationToken ct)=>
        pool?.VideoAnswer(host,ct)??Task.FromResult(new DnsMessage.Answer([],0));
    internal static async Task<IPAddress[]> VideoHint(string host,CancellationToken ct)=>
        (await VideoAnswer(host,ct).ConfigureAwait(false)).Ips;
    internal static void Configure(bool enabled){
        var old=Interlocked.Exchange(ref pool,enabled?new DnsPool():null);
        old?.Dispose();
    }
    internal static async Task<IPAddress[]> Lookup(string host,CancellationToken ct,bool both=false){
        host=host.TrimEnd('.').ToLowerInvariant();
        if(IPAddress.TryParse(host,out var ip))return new[]{ip};
        var current=pool;
        if(current==null)return await Dns.GetHostAddressesAsync(host+".",both?AddressFamily.Unspecified:AddressFamily.InterNetwork,ct).ConfigureAwait(false);
        var v4=current.Lookup(host,1,ct);
        if(!both)return await v4.ConfigureAwait(false);
        async Task<IPAddress[]> Optional(Task<IPAddress[]> request){
            try{return await request.ConfigureAwait(false);}catch when(!ct.IsCancellationRequested){return [];}
        }
        var groups=await Task.WhenAll(Optional(v4),Optional(current.Lookup(host,28,ct))).ConfigureAwait(false);
        return groups.SelectMany(x=>x).ToArray();
    }
    // Source feeds and downloads keep their usual route. Only name resolution changes.
    internal static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken ct){
        var ep=context.DnsEndPoint;
        var ips=await Lookup(ep.Host,ct).ConfigureAwait(false);
        if(ips.Length==0||!ips.All(PublicNode.Public))throw new IOException("Invalid endpoint");
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{
            await socket.ConnectAsync(ips,ep.Port,ct).ConfigureAwait(false);
            return new NetworkStream(socket,true);
        }catch{socket.Dispose();throw;}
    }
    internal static async Task Check(){
        Directory.CreateDirectory(Options.Home);
        using var log=new StreamWriter(Path.Combine(Options.Home,"dns-test.log"));
        try{
            var current=pool??throw new IOException("DoH disabled");
            await current.Benchmark();
            log.WriteLine(current.Results);
            using var limit=new CancellationTokenSource(15000);
            foreach(string host in new[]{"www.youtube.com","discord.com","web.telegram.org","t.me","api.github.com"}){
                var ips=await Lookup(host,limit.Token,true);
                int count=ips.Count(ip=>ip.AddressFamily==AddressFamily.InterNetwork);
                log.WriteLine($"{host} A {count} AAAA {ips.Length-count}");
                if(count==0)throw new IOException("Missing A record");
            }
            log.WriteLine("Selected "+Status);
            log.WriteLine("DONE");
        }catch(Exception e){log.WriteLine("FAIL "+e.Message);Environment.ExitCode=1;}
    }
}
