using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
namespace EchiZAP;

internal sealed record PublicNode(string Host,int Port,string Secret){
    internal string Fingerprint=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Host}:{Port}:{Secret}")));
    internal static bool Public(IPAddress ip){
        if(ip.AddressFamily!=AddressFamily.InterNetwork || IPAddress.IsLoopback(ip))return false;
        var b=ip.GetAddressBytes();
        return b[0] switch{
            0 or 10 or 127 or >=224=>false,
            100=>b[1] is <64 or >127,
            169=>b[1]!=254,
            172=>b[1] is <16 or >31,
            192=>b[1] is not (168 or 0) && !(b[1]==88&&b[2]==99),
            198=>b[1] is not (18 or 19) && !(b[1]==51&&b[2]==100),
            203=>!(b[1]==0&&b[2]==113),
            _=>true
        };
    }
    static bool Domain(string host)=>host.Length is >=4 and <=190 && host.Contains('.') &&
        !new[]{".local",".localhost",".internal",".arpa",".lan",".home",".invalid",".test"}.Any(x=>host.EndsWith(x,StringComparison.OrdinalIgnoreCase))&&
        host.Split('.').All(p=>p.Length is >=1 and <=63&&p[0]!='-'&&p[^1]!='-'&&p.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'));
    internal static PublicNode? Parse(string url){
        if(url.Length>1200 || !Uri.TryCreate(WebUtility.HtmlDecode(url),UriKind.Absolute,out var u)||
           !u.IsDefaultPort||u.UserInfo!=""||u.Fragment!="")return null;
        if(!((u.Scheme=="https"&&u.Host=="t.me"&&u.AbsolutePath=="/proxy")||(u.Scheme=="tg"&&u.Host=="proxy"&&(u.AbsolutePath==""||u.AbsolutePath=="/"))))return null;
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var part in u.Query.TrimStart('?').Split('&')){
            var pair=part.Split('=',2);
            if(pair.Length!=2||!fields.TryAdd(pair[0],Uri.UnescapeDataString(pair[1])))return null;
        }
        if(!fields.TryGetValue("server",out var host)||!fields.TryGetValue("secret",out var raw)||
            !int.TryParse(fields.GetValueOrDefault("port"),out var port)||port is not (80 or 443 or 8443 or 7443 or 2053 or 2083 or 2087 or 2096 or 5222 or 8080 or 8888))return null;
        host=host.ToLowerInvariant();
        if(IPAddress.TryParse(host,out var ip)){if(!Public(ip)||host!=ip.ToString())return null;}
        else if(!Domain(host))return null;
        if(raw.Length is <22 or >424)return null;
        byte[] data;
        try{
            data=raw.Length>=32&&raw.All(char.IsAsciiHexDigit)&&raw.Length%2==0?Convert.FromHexString(raw):
                Convert.FromBase64String(raw.Replace('-','+').Replace('_','/').PadRight((raw.Length+3)/4*4,'='));
        }catch(FormatException){return null;}
        if(data.Length!=16 && !(data.Length==17&&data[0]==0xdd)&&!(data.Length is >17 and <=207&&data[0]==0xee&&Domain(Encoding.ASCII.GetString(data,17,data.Length-17))))return null;
        return new(host,port,Convert.ToHexString(data));
    }
    internal static List<PublicNode> Extract(string html){
        var matches=Regex.Matches(html,@"href\s*=\s*['""]((?:https://t\.me/proxy|tg://proxy)\?[^'""<>\s]{1,1150})['""]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return matches.Cast<Match>().Take(240).Select(m=>Parse(m.Groups[1].Value)).OfType<PublicNode>().Distinct().Reverse().Take(80).ToList();
    }
    internal async Task<TgUpstream> Connect(Wire wire,CancellationToken cancel){
        if(Parse($"https://t.me/proxy?server={Host}&port={Port}&secret={Secret}")!=this)throw new IOException();
#if ECHIZAP_WINDOWS
        var ips=await SecureDns.Lookup(Host,cancel);
#else
        var ips=IPAddress.TryParse(Host,out var ip)?new[]{ip}:await Dns.GetHostAddressesAsync(Host+".",AddressFamily.InterNetwork,cancel);
#endif
        if(ips.Length==0||!ips.All(Public))throw new IOException();
        var secret=Convert.FromHexString(Secret);
        var key=secret.Length==16?secret:secret[1..17];
        // Use only validated numeric addresses. Start the optional second TCP
        // connection before a stalled first address consumes the entire budget.
        // The proxy handshake goes only to the winner.
        var addresses=ips.Distinct().Take(2).ToArray();
        Stream socket=new NetworkStream(await Connector.First(Enumerable.Range(0,addresses.Length).ToArray(),250,
            (i,token)=>wire.Dial(addresses[i].ToString(),Port,token),cancel),true);
        try{
            if(secret.Length>17)socket=await WTelegram.TlsStream.HandshakeAsync(socket,key,secret[17..],cancel);
            return TgUpstream.PublicProxy(socket,key,this);
        }catch{socket.Dispose();throw;}
    }
    internal async Task<int> Test(Wire wire,short dc,CancellationToken cancel){
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(4500);
            var sw=Stopwatch.StartNew();
            using var up=await Connect(wire,timeout.Token);
            await BridgeTests.Confirm(up,dc,timeout.Token);
            return (int)sw.ElapsedMilliseconds;
        }catch when(!cancel.IsCancellationRequested){return -1;}
    }
    public override string ToString()=>"[private proxy endpoint]";
}
internal sealed class NodeState{
    public PublicNode Node{get;set;}=null!;
    public long Checked{get;set;}
    public long FailedSeconds{get;set;}
    public int Ms{get;set;}
    public int Mask{get;set;}
    // Measured again at startup. Never trust a saved proxy on another link.
    int dc2=-1,dc4=-1;
    readonly Dictionary<short,long> backoff=new(),validated=new();
    internal void Measured(int a,int b){
        dc2=a;dc4=b;
        if(a>=0)backoff.Remove(2);
        if(b>=0)backoff.Remove(4);
    }
    internal int Cost(short dc)=>Math.Abs((int)dc)==2?dc2:dc4;
    internal void Reject(short dc,long now){
        backoff[dc]=now+25;
        validated.Remove(dc);
    }
    internal void Confirmed(short dc,long now){
        backoff.Remove(dc);
        validated[dc]=now+300;
    }
    internal bool Eligible(short dc,long now)=>Math.Abs((int)dc) is 2 or 4&&
        (Mask&Math.Abs((int)dc))!=0&&Ms>=0&&now-Checked is >=0 and <5400&&backoff.GetValueOrDefault(dc)<=now;
    internal bool Ready(short dc,long now)=>Eligible(dc,now)&&!backoff.ContainsKey(dc)&&
        (dc>0&&now-Checked<300||validated.GetValueOrDefault(dc)>now);
    internal bool Update(long now,int ms,int mask,bool online){
        if(!online||ms==-2){Checked=0;Mask=0;return false;}
        if(ms>=0)FailedSeconds=0;
        else if(Ms<0&&Checked>0&&now-Checked is >0 and <=21600)FailedSeconds+=now-Checked;
        Ms=ms;Checked=now;Mask=mask;
        return FailedSeconds>10*86400;
    }
}
internal sealed class PoolData{
    public List<NodeState> Nodes{get;set;}=new();
    public Dictionary<string,long> Retired{get;set;}=new();
}
internal sealed class Community:IDisposable {
    const string Source="https://t.me/s/ProxyMTProto";
    static readonly byte[] Purpose="EchiZAP-public-pool-v1"u8.ToArray();
    readonly CancellationTokenSource life=new();
    readonly string file;
    readonly object gate=new();
    readonly string? testPage;
    readonly PoolData pool;
    Wire wire;
    long nextFeed;
    long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    List<PublicNode> feed=new();
    int cursor,busy;
    volatile bool disposed;
    public volatile int Found,Tested,Removed;
    public volatile bool FeedError;
    public bool Checking=>Volatile.Read(ref busy)!=0;
    internal Community(Wire adapter,string directory,string? fixture=null){
        wire=adapter;testPage=fixture;
        file=Path.Combine(directory,"public-pool.bin");
        try{
            pool=JsonSerializer.Deserialize<PoolData>(LocalStore.Read(file,Purpose))!;
            if(pool.Nodes==null||pool.Nodes.Count>64||pool.Retired==null||pool.Nodes.Any(n=>n.Node==null))throw new IOException();
            foreach(var n in pool.Nodes)n.Mask=0;
        }catch{pool=new();}
    }
    internal bool Matches(Wire w)=>wire.SameLink(w);
    internal int Working{get{lock(gate)return pool.Nodes.Count(n=>Usable(n));}}
    internal int Saved{get{lock(gate)return pool.Nodes.Count;}}
    bool Usable(NodeState n)=>!disposed&&(n.Eligible(2,Now)||n.Eligible(4,Now));
    internal static PublicNode[] Recheck(IEnumerable<NodeState> nodes,long now,bool force)=>
        nodes.Where(n=>force||n.Mask==0&&n.Ms>=0||now-n.Checked>1200)
            .OrderByDescending(n=>n.Mask==0&&n.Ms>=0).ThenBy(n=>n.Checked)
            .Take(12).Select(n=>n.Node).ToArray();
    internal static PublicNode[] Rank(IEnumerable<NodeState> nodes,short dc,long now)=>
        nodes.Where(n=>n.Eligible(dc,now)).OrderByDescending(n=>n.Ready(dc,now))
            .ThenBy(n=>n.Cost(dc)).Take(2).Select(n=>n.Node).ToArray();
    internal PublicNode[] Candidates(short dc){
        lock(gate)return disposed?[]:Rank(pool.Nodes,dc,Now);
    }
    internal PublicNode? Pick(short dc)=>Candidates(dc).FirstOrDefault();
    internal bool Ready(PublicNode node,short dc){
        lock(gate)return !disposed&&pool.Nodes.Any(n=>n.Node==node&&n.Ready(dc,Now));
    }
    internal void Confirmed(PublicNode node,short dc){
        lock(gate)pool.Nodes.Find(n=>n.Node==node)?.Confirmed(dc,Now);
    }
    internal void Reject(PublicNode node,short dc){
        lock(gate)pool.Nodes.Find(n=>n.Node==node)?.Reject(dc,Now);
    }
    static async Task<string> Fetch(CancellationToken cancel){
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
#if ECHIZAP_WINDOWS
            ConnectCallback=SecureDns.Connect,
#endif
            AutomaticDecompression=DecompressionMethods.All}){MaxResponseContentBufferSize=1500000,Timeout=TimeSpan.FromSeconds(12)};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EchiZAP/2.2");
        return await http.GetStringAsync(Source,cancel);
    }
    public async Task Refresh(bool force=false,int count=6){
        if(disposed||Interlocked.Exchange(ref busy,1)!=0)return;
        var ct=life.Token;
        try{
            async Task LoadFeed(){
                if(!force&&Now<nextFeed)return;
                try{
                    string page=testPage??await Fetch(ct).ConfigureAwait(false);
                    var list=PublicNode.Extract(page);
                    if(list.Count==0)throw new IOException();
                    feed=list;Found=list.Count;FeedError=false;nextFeed=Now+3600;
                }catch when(!ct.IsCancellationRequested){FeedError=true;nextFeed=Now+900;}
            }
            // A blocked feed and a slow last node must not hold back the
            // first usable cached proxy. Only count failures once we have
            // evidence that the physical link is up.
            List<PublicNode> pendingFailures=new();
            Tested=0;
            async Task Check(PublicNode[] batch){
                await Parallel.ForEachAsync(batch,new ParallelOptions{MaxDegreeOfParallelism=2,CancellationToken=ct},async(node,token)=>{
                    int a=await node.Test(wire,2,token).ConfigureAwait(false);
                    int b=await node.Test(wire,4,token).ConfigureAwait(false);
                    lock(gate){
                        if(disposed)return;
                        Tested++;
                        if(a<0&&b<0){pendingFailures.Add(node);return;}
                        var entry=pool.Nodes.Find(x=>x.Node==node);
                        if(entry==null){
                            if(pool.Nodes.Count>=64)return;
                            pool.Nodes.Add(entry=new(){Node=node});
                        }
                        entry.Measured(a,b);
                        entry.Update(Now,Math.Max(a,b),(a>=0?2:0)|(b>=0?4:0),true);
                    }
                }).ConfigureAwait(false);
            }
            PublicNode[] saved;
            lock(gate)saved=Recheck(pool.Nodes,Now,force);
            await Task.WhenAll(Check(saved),LoadFeed()).ConfigureAwait(false);
            if(ct.IsCancellationRequested)return;
            PublicNode[] fresh;
            lock(gate){
                var unseen=feed.Where(n=>!pool.Nodes.Any(x=>x.Node==n)&&pool.Retired.GetValueOrDefault(n.Fingerprint)<Now).ToList();
                fresh=unseen.Skip(cursor%Math.Max(1,unseen.Count)).Concat(unseen).Distinct().Take(count).ToArray();
                cursor+=fresh.Length;
            }
            await Check(fresh).ConfigureAwait(false);
            if(ct.IsCancellationRequested)return;
            bool online=Tested>pendingFailures.Count;
            if(!online&&pendingFailures.Count>0){
                try{
                    using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(4000);
                    using var up=await TgUpstream.Connect(wire,2,false,0,limit.Token);
                    await BridgeTests.Confirm(up,2,limit.Token);online=true;
                }catch{}
            }
            lock(gate){
                if(disposed)return;
                long now=Now;
                foreach(var node in pendingFailures){
                    var entry=pool.Nodes.Find(x=>x.Node==node);
                    if(entry!=null&&entry.Update(now,-1,0,online)){
                        pool.Nodes.Remove(entry);pool.Retired[node.Fingerprint]=now+30*86400;Removed++;
                    }
                }
                pool.Retired=pool.Retired.Where(x=>x.Value>=now).OrderByDescending(x=>x.Value).Take(400).ToDictionary();
                LocalStore.Write(file,JsonSerializer.SerializeToUtf8Bytes(pool),Purpose,true);
                SupportLog.Current.Add(ActionKind.Pool,Area.Telegram,FeedError?Outcome.Failed:Working==0?Outcome.Waiting:Outcome.Ok,0,Found,Tested,Working,Removed);
            }
        }catch(OperationCanceledException){}catch{FeedError=true;}
        finally{Volatile.Write(ref busy,0);}
    }
    public void Dispose(){
        lock(gate)disposed=true;
        life.Cancel();
    }
}
