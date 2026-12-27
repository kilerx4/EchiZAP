using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

// Resolve only YouTube names. No history, wildcard DNS forwarding or changes to the OS resolver.
internal sealed class VideoEndpoints {
    static readonly string[] Names={
        "www.youtube.com","youtubei.googleapis.com","redirector.googlevideo.com","i.ytimg.com",
        "yt3.ggpht.com","youtube.com","youtu.be","music.youtube.com","m.youtube.com",
        "s.ytimg.com","yt3.googleusercontent.com","yt4.ggpht.com","www.youtube-nocookie.com",
        "studio.youtube.com","youtube.googleapis.com","youtubeembeddedplayer.googleapis.com","i9.ytimg.com"
    };
    static int reading;
    internal static async Task<string> Resolve(bool media)=>(await new VideoEndpoints().Refresh(media,true)).Scope;
    internal sealed record Snapshot(string Scope,VideoNode? Target,DateTime? Due=null){
        internal IPAddress[] YandexOnly{get;init;}=[];
        internal VideoNode[] BrowserPairs{get;init;}=[];
    }
    Snapshot Current(DateTime? due=null){
        var extra=approved.Select(n=>n.Address).Except(oldFront.Concat(oldPairs.Select(n=>n.Address)))
            .OrderBy(x=>x.ToString(),StringComparer.Ordinal).ToArray();
        return new(CaptureScope.Video(oldFront,approved),previousTarget,due){
            YandexOnly=extra,BrowserPairs=approved.Except(oldPairs).ToArray()
        };
    }
    internal sealed record Row(string Host,IPAddress Ip,uint Ttl);
    // WMI returns a mix of exact page names and wildcard media candidates.
    // Media can enter the scope only through confirmed pairs, including pins.
    internal static IPAddress[] Pages(IEnumerable<IPAddress> active,IPAddress[] baseline,IEnumerable<Row> rows,
            DateTime started,DateTime at){
        double age=Math.Max(0,(at-started).TotalSeconds);
        var cached=rows.Where(r=>r.Ttl>age&&Names.Contains(r.Host,StringComparer.Ordinal)&&CaptureScope.IsGoogle(r.Ip))
            .Select(r=>r.Ip).Distinct().OrderBy(ip=>ip.ToString(),StringComparer.Ordinal).Take(48);
        return active.Where(CaptureScope.IsGoogle).Concat(baseline.Take(12)).Concat(cached)
            .Concat(baseline.Skip(12)).Distinct().ToArray();
    }
    IPAddress[] baseline=[];
    DateTime renew,hintWrite;
    VideoNode[] hints=[];
    internal VideoNode[] DiagnosticNodes=>hints;
    internal VideoNode[] DiagnosticAll=>approved.ToArray();
    internal int HintCount=>browserHints.Count;
    internal bool HasPendingHints=>browserHints.HasPending;
    volatile VideoNode[] approved=[];
    internal VideoNode? Verified(string host,IPAddress address)=>approved.FirstOrDefault(x=>x.Host==host&&x.Address.Equals(address));
    HintCache browserHints=new();
    internal static string[] BrowserNames(JsonElement state)=>new HintCache().Update(state);
    internal sealed class HintCache {
        record Entry(VideoNode[] Nodes,DateTime Until,DateTime Next);
        readonly Dictionary<string,Entry> cache=new();
        HashSet<string>? known;
        string[] names=[];
        internal int Count=>names.Length;
        bool pendingNeighbours;
        internal bool HasPending=>pendingNeighbours||names.Any(n=>!cache.ContainsKey(n));
        static IEnumerable<string> Hosts(JsonElement net,string list,string key,string prefix){
            if(net.ValueKind!=JsonValueKind.Object||!net.TryGetProperty(list,out var entries)||entries.ValueKind!=JsonValueKind.Array)yield break;
            foreach(var e in entries.EnumerateArray().Reverse()){
                if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String||
                    value.GetString() is not string v||!v.StartsWith(prefix,StringComparison.Ordinal))continue;
                var h=v[prefix.Length..];
                if(prefix.Length!=0&&h.EndsWith(":443",StringComparison.Ordinal))h=h[..^4];
                if(h.EndsWith(".googlevideo.com",StringComparison.Ordinal)&&VideoNode.MediaHost(h))yield return h;
            }
        }
        internal string[] Update(JsonElement state){
            JsonElement net=default;
            if(state.ValueKind==JsonValueKind.Object&&state.TryGetProperty("net",out var root)&&root.ValueKind==JsonValueKind.Object)
                root.TryGetProperty("http_server_properties",out net);
            var servers=Hosts(net,"servers","server","https://").Distinct().ToArray();
            // Chromium writes recent failures in LRU order, oldest first, and can
            // append additional expiring entries. Keep both ends and new names.
            var broken=Hosts(net,"broken_alternative_services","host","").Distinct().ToArray();
            var all=servers.Concat(broken).ToHashSet();
            var added=known==null?[]:all.Where(h=>!known.Contains(h)).ToArray();
            known=all;
            var oldest=broken.Reverse().Take(14).ToArray();
            var selected=servers.Take(4).Concat(broken.Take(6)).Concat(oldest.Take(13)).Distinct().ToArray();
            // Reserve a slot for a new middle entry. Keep it through unrelated
            // writes, so a slow lookup has time to finish.
            names=added.Concat(names).Where(h=>all.Contains(h)&&!selected.Contains(h)&&!oldest.Contains(h)).Take(1)
                .Concat(selected).Concat(oldest).Concat(servers).Concat(broken).Distinct().Take(512).ToArray();
            // The untrusted cache supplies names only. A server absent from it may
            // become a candidate only after two different, live provider entries
            // establish a group and two resolvers confirm the new address.
            if(names.Length==0)cache.Clear();
            return names;
        }
        static bool Provider(VideoNode n)=>!CaptureScope.IsGoogle(n.Address);
        string[] Neighbours(VideoNode[] origins,bool provider){
            // Do not infer a provider from a single alias, or recursively use
            // generated names as seeds. Resolve each proposed name independently.
            var groups=origins.Where(n=>Provider(n)==provider&&n.Host.StartsWith("rr",StringComparison.Ordinal)
                &&n.Host.EndsWith(".googlevideo.com",StringComparison.Ordinal)
                &&n.Host.IndexOf("---",StringComparison.Ordinal) is 3 or 4
                &&int.TryParse(n.Host.AsSpan(2,n.Host.IndexOf("---",StringComparison.Ordinal)-2),out int id)&&id is >=1 and <=16)
                .GroupBy(n=>n.Host[n.Host.IndexOf("---",StringComparison.Ordinal)..])
                .Where(g=>g.DistinctBy(n=>n.Host).Count()>=2&&g.DistinctBy(n=>n.Address).Count()>=2)
                .Take(48);
            return groups.SelectMany(g=>Enumerable.Range(1,g.Any(n=>n.Host.IndexOf("---",StringComparison.Ordinal)>3)?16:8)
                    .Select(i=>"rr"+i+g.Key)).Except(names).Take(192).ToArray();
        }
        internal async Task Resolve(DateTime now,Func<string,CancellationToken,Task<DnsMessage.Answer>> lookup,CancellationToken ct,
                int budget=512){
            await Batch(names,null,now,lookup,ct,budget).ConfigureAwait(false);
            var active=Fresh(names,now);
            var isp=Neighbours(active,true);
            var google=Neighbours(active,false).Except(isp).ToArray();
            foreach(var key in cache.Keys.Except(names).Except(isp).Except(google).ToArray())cache.Remove(key);
            if(isp.Length>0&&!ct.IsCancellationRequested)
                await Batch(isp,true,now,lookup,ct,Math.Min(24,budget)).ConfigureAwait(false);
            if(google.Length>0&&!ct.IsCancellationRequested)
                await Batch(google,false,now,lookup,ct,Math.Min(32,budget)).ConfigureAwait(false);
            pendingNeighbours=isp.Concat(google).Any(n=>!cache.ContainsKey(n));
        }
        async Task Batch(string[] source,bool? providerOnly,DateTime now,Func<string,CancellationToken,Task<DnsMessage.Answer>> lookup,
                CancellationToken ct,int budget){
            // After a slow lookup, untried names go first, then the oldest due entries.
            var pending=source.Where(h=>!cache.TryGetValue(h,out var e)||now>=e.Next)
                .OrderBy(h=>cache.GetValueOrDefault(h)?.Next??default).Take(budget).ToArray();
            if(pending.Length==0)return;
            Entry?[] answers=new Entry[pending.Length];
            int cursor=-1;
            async Task Worker(){
                while(!ct.IsCancellationRequested){
                    int i=Interlocked.Increment(ref cursor);
                    if(i>=pending.Length)return;
                    string host=pending[i];
                    try{
                        var result=await lookup(host,ct).ConfigureAwait(false);
                        int ttl=Math.Clamp(result.Seconds,0,120);
                        var nodes=result.Ips.Distinct().Select(ip=>VideoNode.Verify(host,ip,result.Ips))
                            .OfType<VideoNode>().Where(n=>providerOnly==null||Provider(n)==providerOnly).Take(4).ToArray();
                        if(ttl>0&&nodes.Length>0){
                            answers[i]=new(nodes,now.AddSeconds(ttl),now.AddSeconds(Math.Max(4,ttl*3/4)));
                            continue;
                        }
                    }catch(Exception){/* Retry on the next bounded refresh. */}
                    var old=cache.GetValueOrDefault(host)??new Entry([],default,default);
                    answers[i]=old with{Next=now.AddSeconds(ct.IsCancellationRequested?8:providerOnly!=null?60:25)};
                }
            }
            await Task.WhenAll(Enumerable.Range(0,Math.Min(4,pending.Length)).Select(_=>Worker())).ConfigureAwait(false);
            for(int i=0;i<pending.Length;i++)
                if(answers[i] is {} entry)cache[pending[i]]=entry;
        }
        VideoNode[] Fresh(string[] source,DateTime now){
            var groups=source.Select(h=>cache.GetValueOrDefault(h)).OfType<Entry>().Where(e=>e.Until>now).ToArray();
            return groups.SelectMany(e=>e.Nodes.Take(1)).Concat(groups.SelectMany(e=>e.Nodes.Skip(1))).ToArray();
        }
        internal VideoNode[] Valid(DateTime now){
            var origins=Fresh(names,now);
            // Re-evaluate the parent names at use time, including on expiry or cache edits.
            return origins.Concat(Fresh(Neighbours(origins,true),now).Where(Provider))
                .Concat(Fresh(Neighbours(origins,false),now).Where(n=>!Provider(n))).Distinct().ToArray();
        }
    }
    async Task BrowserHints(DateTime now,CancellationToken ct){
        if(!SecureDns.Protected){browserHints=new();hintWrite=default;return;}
        try{
            var path=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Yandex","YandexBrowser","User Data","Default","Network","Network Persistent State");
            var stamp=System.IO.File.GetLastWriteTimeUtc(path);
            if(stamp<now.AddHours(-2)||stamp>now.AddMinutes(2)){browserHints=new();hintWrite=default;return;}
            if(stamp!=hintWrite){
                using var file=new System.IO.FileStream(path,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite|System.IO.FileShare.Delete);
                if(file.Length>2097152)return;
                using var doc=await JsonDocument.ParseAsync(file,cancellationToken:ct).ConfigureAwait(false);
                browserHints.Update(doc.RootElement);
                hintWrite=stamp;
            }
            await browserHints.Resolve(now,SecureDns.VideoAnswer,ct,40).ConfigureAwait(false);
        }catch(Exception){/* Optional network metadata, never required for normal DNS. */}
    }
    // Only prioritize a previously validated endpoint. Never log the host or
    // resolve arbitrary SNI values supplied by browser traffic.
    readonly List<(string Host,IPAddress? Address,DateTime Until)> observed=new();
    internal void Observe(string host,IPAddress? address=null){
        if(!VideoNode.MediaHost(host)||address!=null&&!PublicNode.Public(address))return;
        lock(gate){
            observed.RemoveAll(x=>x.Host==host&&Equals(x.Address,address));
            observed.Insert(0,(host,address,DateTime.UtcNow.AddSeconds(35)));
            if(observed.Count>8)observed.RemoveAt(8);
        }
    }
    // Prefer a burst seen on the exact browser tuple, even if a background
    // request opens on another host just afterwards. Expiry never extends DNS.
    VideoNode? receiving;
    DateTime receivingUntil;
    internal void Received(VideoNode node,DateTime now){
        lock(gate){receiving=node;receivingUntil=now.AddSeconds(10);}
    }
    internal VideoNode? Observed(IEnumerable<VideoNode> verified,DateTime now){
        lock(gate){
            if(now>=receivingUntil)receiving=null;
            if(receiving!=null&&verified.Contains(receiving))return receiving;
            observed.RemoveAll(o=>o.Until<=now);
            foreach(var o in observed){
                // Older engine builds reported only the hostname. Never guess which
                // address a browser used when DNS returned several for this host.
                var match=verified.Where(n=>n.Host==o.Host&&(o.Address==null||o.Address.Equals(n.Address)))
                    .Distinct().Take(2).ToArray();
                if(match.Length==1)return match[0];
            }
            return null;
        }
    }
    readonly object gate=new();
    readonly Dictionary<(string? Host,IPAddress Address),(VideoNode? Node,DateTime Until)> window=new();
    internal void Pin(IPAddress ip,VideoNode? node){
        if(node==null?!CaptureScope.IsGoogle(ip):!node.Address.Equals(ip))throw new ArgumentException();
        lock(gate){
            var key=(node?.Host,ip);
            window.Remove(key);
            if(window.Count>=24)window.Remove(window.MinBy(x=>x.Value.Until).Key);
            window[key]=(node,DateTime.UtcNow.AddSeconds(60));
        }
    }
    // Only a verified Yandex ClientHello on a public Google address may
    // fill a gap in both DNS caches. No persistent names or alternate DNS.
    readonly Dictionary<VideoNode,DateTime> localMedia=new();
    internal const int LiveLimit=12;
    internal bool Learn(VideoNode node,DateTime now){
        if(!CaptureScope.IsGoogle(node.Address)||node.Address.GetAddressBytes().Length!=4||
           !VideoNode.Valid(node.Host,node.Address))return false;
        lock(gate){
            // A second media hostname can share a page or another stream's IP.
            // Independent DNS proof applies only to the same hostname/IP pair.
            if(oldPairs.Contains(node))return false;
            var fresh=!localMedia.TryGetValue(node,out var until)||until<=now;
            if(fresh&&localMedia.Count>=LiveLimit)localMedia.Remove(localMedia.MinBy(x=>x.Value).Key);
            localMedia[node]=now.AddSeconds(90);
            if(!fresh||approved.Contains(node))return false;
            Observe(node.Host,node.Address);
            changed=true;
            return true;
        }
    }
    internal bool NeedsGate(IPAddress ip){
        lock(gate)return localMedia.Any(p=>p.Value>DateTime.UtcNow&&ip.Equals(p.Key.Address));
    }
    internal VideoNode[] Live(DateTime now){
        lock(gate){
            foreach(var k in localMedia.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray())localMedia.Remove(k);
            return localMedia.OrderByDescending(x=>x.Value).Select(x=>x.Key).ToArray();
        }
    }
    bool changed;
    DateTime fullDue;
    IPAddress[] oldFront=[];
    VideoNode[] oldPairs=[];
    // A verified handoff need not wait for another round of WMI + DoH.
    // Reuse only the current snapshot, without extending its renewal time.
    internal Snapshot? Quick(DateTime now){
        lock(gate){
            if(!changed||now>=fullDue||fullDue>now.AddSeconds(4))return null;
            var pairs=Live(now).Concat(oldPairs).Distinct().ToArray();
            var target=Observed(pairs,now)??pairs.FirstOrDefault(n=>n==previousTarget);
            previousTarget=target;approved=pairs;changed=false;
            return Current(fullDue);
        }
    }
    VideoNode? previousTarget;
    Dictionary<(string,IPAddress),(VideoNode Node,DateTime Until)> accepted=new();
    static Row[]? Media(){
        if(!OperatingSystem.IsWindows()||Interlocked.Exchange(ref reading,1)!=0)return null;
        var values=new List<Row>();
        try{
            dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!;
            dynamic svc=locator.ConnectServer(".",@"root\StandardCimv2");
            var exact=string.Join(" OR ",Names.Select(n=>"Entry='"+n+"'"));
            dynamic rows=svc.ExecQuery("SELECT Entry,Data,TimeToLive FROM MSFT_DNSClientCache WHERE (Entry LIKE '%.googlevideo.com' OR Entry LIKE '%.c.youtube.com' OR "+exact+") AND (Type=1 OR Type=28) AND TimeToLive>0");
            foreach(dynamic row in rows){
                string? address=row.Properties_.Item("Data").Value as string;
                string? name=row.Properties_.Item("Entry").Value as string;
                if(name!=null&&IPAddress.TryParse(address,out var ip))
                    values.Add(new(name.TrimEnd('.').ToLowerInvariant(),ip,Convert.ToUInt32(row.Properties_.Item("TimeToLive").Value)));
                if(values.Count>=512)break;
            }
        }catch{return null;}
        finally{Volatile.Write(ref reading,0);}
        return values.ToArray();
    }
    internal async Task<Snapshot> Refresh(bool media,bool force){
        if(media&&!force&&Quick(DateTime.UtcNow) is {} live)return live;
        using var limit=new CancellationTokenSource(3500);
        using var slots=new SemaphoreSlim(6);
        async Task<IPAddress[]> Lookup(string host){
            try{
                await slots.WaitAsync(limit.Token).ConfigureAwait(false);
                try{return await SecureDns.Lookup(host,limit.Token,true).WaitAsync(limit.Token).ConfigureAwait(false);}
                finally{slots.Release();}
            }catch{return [];}
        }
        async Task<Row[]?> Cached(){
            if(!media)return [];
            try{return await Task.Run(Media).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);}
            catch{return null;}
        }
        var cache=Cached();
        var now=DateTime.UtcNow;
        var browser=media?Task.Run(()=>BrowserHints(now,limit.Token)):Task.CompletedTask;
        async Task Baseline(){
            if(!force&&now<renew)return;
            var groups=await Task.WhenAll(Names.Select(Lookup)).ConfigureAwait(false);
            baseline=groups.SelectMany(g=>g.OrderBy(ip=>ip.ToString(),StringComparer.Ordinal)).Where(CaptureScope.IsGoogle).Distinct().ToArray();
            renew=now.AddSeconds(baseline.Length==0?12:60);
        }
        var front=Baseline();
        var rows=await cache.ConfigureAwait(false);
        bool transient=media&&rows==null&&!force&&SecureDns.Protected;
        if(rows!=null)retryUntil=now.AddSeconds(12);
        rows??=[];
        // A recently observed SNI + address can promote an existing cache row,
        // never supply a row of its own. ISP nodes still require DoH agreement.
        HashSet<(string,IPAddress)> priority;
        lock(gate){
            priority=observed.Where(o=>o.Address!=null&&o.Until>now).Select(o=>(o.Host,o.Address!)).ToHashSet();
            if(receiving!=null&&now<receivingUntil)priority.Add((receiving.Host,receiving.Address));
        }
        var recent=rows.Where(r=>VideoNode.Valid(r.Host,r.Ip)).OrderByDescending(r=>priority.Contains((r.Host,r.Ip)))
            .ThenBy(r=>CaptureScope.IsGoogle(r.Ip)).ThenByDescending(r=>r.Ttl)
            .ThenBy(r=>r.Host,StringComparer.Ordinal).DistinctBy(r=>(r.Host,r.Ip)).Take(72).ToArray();
        async Task<(VideoNode? Node,DateTime Until)> Confirm(Row r){
            var until=now.AddSeconds(Math.Min(r.Ttl,60u));
            if(accepted.TryGetValue((r.Host,r.Ip),out var cached)&&cached.Until>now&&SecureDns.Protected)
                return (cached.Node,cached.Until<until?cached.Until:until);
            var answers=CaptureScope.IsGoogle(r.Ip)||!SecureDns.Protected?Array.Empty<IPAddress>():await Lookup(r.Host).ConfigureAwait(false);
            return (VideoNode.Verify(r.Host,r.Ip,answers),until);
        }
        var results=await Task.WhenAll(recent.Select(Confirm)).ConfigureAwait(false);
        await Task.WhenAll(browser,front).ConfigureAwait(false);
        var at=DateTime.UtcNow;
        // A transient WMI failure must not mask a fresh browser observation or
        // preserve expired scope entries. Carry only still-valid DNS pairs.
        var prior=accepted.Keys;
        accepted=transient&&at<retryUntil&&SecureDns.Protected?
            accepted.Where(e=>e.Value.Until>at).ToDictionary(e=>e.Key,e=>e.Value):
            results.Where(r=>r.Node!=null&&r.Until>at).ToDictionary(r=>(r.Node!.Host,r.Node.Address),r=>(r.Node!,r.Until));
        lock(gate){
            var nodes=accepted.Values.Select(r=>r.Node).ToArray();
            var resolved=media&&SecureDns.Protected?browserHints.Valid(at):[];
            var passive=media?Live(at):[];
            var seen=Observed(passive.Concat(nodes).Concat(resolved),at);
            hints=LimitHints(resolved,seen);
            var target=seen??ProbeTarget(nodes,hints,previousTarget,prior)??passive.FirstOrDefault();
            foreach(var key in window.Where(x=>x.Value.Until<=at).Select(x=>x.Key).ToArray())window.Remove(key);
            var active=window.Where(p=>p.Value.Node==null).Select(p=>p.Key.Address);
            var playing=window.Values.Where(v=>v.Node!=null).OrderByDescending(v=>v.Until).Select(v=>v.Node!).ToArray();
            if(playing.Length!=0){
                target=seen??playing[0];
                nodes=playing.Concat(nodes).Distinct().ToArray();
            }
            var pages=Pages(active,baseline,rows,now,at);
            return Publish(pages,nodes.Concat(hints).Distinct().ToArray(),passive,target,at);
        }
    }
    internal Snapshot Publish(IPAddress[] front,VideoNode[] pairs,VideoNode[] live,VideoNode? target,DateTime at){
        lock(gate){
            oldFront=front;oldPairs=pairs;
            foreach(var k in localMedia.Keys.Intersect(pairs).ToArray())localMedia.Remove(k);
            approved=live.Concat(pairs).Distinct().ToArray();
            if(target!=null&&!approved.Contains(target))target=pairs.FirstOrDefault();
            observed.RemoveAll(o=>o.Until<=at);
            if(receiving!=null&&(receivingUntil<=at||!approved.Contains(receiving)))receiving=null;
            previousTarget=target;changed=false;fullDue=at.AddSeconds(4);
            return Current();
        }
    }
    internal static VideoNode[] LimitHints(VideoNode[] resolved,VideoNode? seen){
        // Bound by distinct IPs only at the driver boundary. Keep aliases in
        // memory so an exact SNI + address is available to the next probe.
        var order=resolved.OrderByDescending(n=>n==seen).ThenBy(n=>CaptureScope.IsGoogle(n.Address)).ToArray();
        var addresses=order.Select(n=>n.Address).Distinct().Take(480).ToHashSet();
        return order.Where(n=>addresses.Contains(n.Address)).ToArray();
    }
    internal static VideoNode? ProbeTarget(VideoNode[] dns,VideoNode[] browser,VideoNode? current,ICollection<(string,IPAddress)> known){
        // Called only without a live, verified browser observation. A Windows
        // cache entry on a shared Google node may be an idle preconnection.
        var fromDns=Pick(dns,current,known);
        if(fromDns!=null&&!CaptureScope.IsGoogle(fromDns.Address))return fromDns;
        // A single, long-lived stream can outlive the 35-second handshake
        // sample. Keep probing its address while it is still independently
        // verified. This does not extend the data indicator or the route TTL.
        var local=browser.Where(n=>!CaptureScope.IsGoogle(n.Address)).ToArray();
        return local.FirstOrDefault(n=>n==current)??local.FirstOrDefault()??
            fromDns??browser.FirstOrDefault(n=>n==current)??browser.FirstOrDefault();
    }
    internal VideoNode[] DiagnosticSample(VideoNode? first)=>Sample(first,approved);
    internal static VideoNode[] Sample(VideoNode? first,VideoNode[] verified){
        // Include both ISP and Google addresses in the test matrix even when
        // the application currently prefers one of them for a foreground probe.
        var all=new[]{first}.OfType<VideoNode>().Concat(verified).DistinctBy(n=>n.Address).ToArray();
        if(all.Length==0)return [];
        bool google=CaptureScope.IsGoogle(all[0].Address);
        return all.Take(1).Concat(all.Where(n=>CaptureScope.IsGoogle(n.Address)!=google).Take(1))
            .Concat(all).DistinctBy(n=>n.Address).Take(3).ToArray();
    }
    internal static VideoNode? Pick(VideoNode[] nodes,VideoNode? current,ICollection<(string,IPAddress)> known){
        var local=nodes.Where(n=>!CaptureScope.IsGoogle(n.Address)).ToArray();
        var pool=local.Length>0?local:nodes;
        return pool.FirstOrDefault(n=>!known.Contains((n.Host,n.Address)))??
            pool.FirstOrDefault(n=>n==current)??pool.FirstOrDefault();
    }
    DateTime retryUntil;
}

// A successful probe applies only to its exact SNI and address, for a short
// period. A change to the page, the network or a different media node must
// never overwrite a working stream or mark a different server as reachable.
internal sealed class MediaChoice {
    internal const int Bootstrap=13;
    internal const int Limit=12;
    internal sealed record Route(VideoNode Node,int Id,long Until,bool Transferred=false,int Trial=0);
    internal const int TrialSeconds=25;
    readonly Dictionary<VideoNode,Route> routes=new();
    readonly HashSet<VideoNode> restricted=new();
    internal bool BrowserOnly(VideoNode node)=>restricted.Contains(node);
    internal void Restrict(IEnumerable<VideoNode> nodes){
        restricted.Clear();
        restricted.UnionWith(nodes);
    }
    VideoNode? current;
    readonly Dictionary<VideoNode,long> quic=new(),quietUdp=new();
    internal bool Prune(Func<VideoNode,bool> keep){
        bool changed=false;
        foreach(var n in routes.Keys.Concat(quic.Keys).Concat(quietUdp.Keys).Distinct().ToArray()){
            if(keep(n))continue;
            changed|=routes.Remove(n);quic.Remove(n);quietUdp.Remove(n);
        }
        if(current!=null&&!keep(current))current=null;
        return changed;
    }
    static void Until(Dictionary<VideoNode,long> map,VideoNode node,long expiry){
        if(!map.ContainsKey(node)&&map.Count>=Limit)map.Remove(map.MinBy(x=>x.Value).Key);
        map[node]=expiry;
    }
    internal void QuicWorks(VideoNode node,long now){
        quietUdp.Remove(node);routes.Remove(node);
        Until(quic,node,now+120);
    }
    // A 204 may select a TLS profile. It cannot suppress HTTP/3 by itself.
    // Permit a short TCP preference only after evidence on the browser flow.
    internal bool EmptyQuic(VideoNode node,long now){
        if(quic.GetValueOrDefault(node)>now)return false;
        Until(quietUdp,node,now+20);
        return Find(node,now)!=null;
    }
    internal long PreferTcpUntil(VideoNode node,long now)=>
        Find(node,now)!=null&&quietUdp.GetValueOrDefault(node)>now?Math.Min(routes[node].Until,quietUdp[node]):0;
    void Remember(Route route,long now){
        foreach(var expired in routes.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())routes.Remove(expired);
        if(!routes.ContainsKey(route.Node)&&routes.Count>=Limit){
            var evict=routes.Values.OrderBy(r=>r.Transferred).ThenBy(r=>r.Trial>0).ThenBy(r=>r.Until).First();
            if(!route.Transferred&&(evict.Transferred||evict.Trial>0&&route.Trial==0))return;
            routes.Remove(evict.Node);
        }
        routes[route.Node]=route;
    }
    internal bool TcpWorks(VideoNode node,int id,long now){
        if(id is <0 or >31||quic.GetValueOrDefault(node)>now)return false;
        // A data burst from this exact browser connection is stronger evidence
        // than a short probe. Protect only new connections to this SNI and IP.
        Remember(new(node,id,now+90,true),now);
        Until(quietUdp,node,now+30);
        return true;
    }
    internal void Reset(){routes.Clear();quic.Clear();quietUdp.Clear();restricted.Clear();current=null;}
    internal void Focus(VideoNode? node)=>current=node;
    internal bool CanRecheck(VideoNode node,int id,long now,bool repeatedShort=false){
        if(quic.GetValueOrDefault(node)>now)return false;
        if(routes.TryGetValue(node,out var r)&&r.Until>now)
            return r.Id==id&&r.Trial==0&&(!r.Transferred||repeatedShort&&r.Until-now<=80);
        return id==Bootstrap;
    }
    // A matched pair of short samples can challenge an old transfer pin.
    // The alternate is short-lived until real browser data confirms it.
    // Expiration is enforced in Lua too, even when the UI is busy.
    internal bool TryTrial(VideoNode node,int from,MediaRecovery.Result result,int ticket,long now){
        if(ticket<=0||from==result.Profile||result.Profile is <0 or >31||!result.Confirmed||
            result.Reply.Ms is <0 or >2500||!CanRecheck(node,from,now,true))return false;
        Remember(new(node,result.Profile,now+TrialSeconds,Trial:ticket),now);
        return Trial(node,result.Profile,now)==ticket;
    }
    internal int Trial(VideoNode? node,int id,long now)=>
        node!=null&&Find(node,now)==id?routes[node].Trial:0;
    internal int? Selected=>Find(current,Ranking.Now);
    internal int? Find(VideoNode? node,long now)=>
        node!=null&&quic.GetValueOrDefault(node)<=now&&routes.TryGetValue(node,out var choice)&&choice.Until>now?choice.Id:null;
    internal IEnumerable<Route> Valid(long now)=>routes.Values.Where(x=>x.Until>now).OrderByDescending(x=>x.Until);
    internal bool Record(VideoNode? node,int id,Report report,long now){
        if(node==null||quic.GetValueOrDefault(node)>now||id is <0 or >31||!report.MediaChecked||!report.Verified||report.RateLimited)return false;
        if(routes.TryGetValue(node,out var actual)&&(actual.Transferred||actual.Trial>0)&&actual.Until>now)return false;
        if(!report.Data.Ok){
            return Find(node,now)==id&&routes.Remove(node);
        }
        if(report.Data.Ms>2500)return false;
        Remember(new(node,id,now+90),now);
        return Find(node,now)==id;
    }
    internal bool TryAlternative(Report? active,Report other,int id){
        if(active is not {Verified:true,MediaChecked:true}||active.RateLimited||!other.Data.Ok||
           active.Data.Ok&&(active.Data.Ms<=2500||other.Data.Ms>=active.Data.Ms-400))return false;
        return Record(current,id,other,Ranking.Now);
    }
    // A compact lookup tag only, never an authorization check. Both sides
    // validate the process and domain separately. The numeric configuration
    // contains no query strings, server names or clear-text IP addresses.
    internal static (long A,long B) Tag(VideoNode node){
        long a=7,b=13;
        foreach(char c in node.Host+"|"+node.Address){
            a=(a*131+c)%2147483647;
            b=(b*257+c)%2147483629;
        }
        return (a,b);
    }
    internal string Rules(long now){
        var rows=Valid(now).Where(r=>quic.GetValueOrDefault(r.Node)<=now).Select(r=>{
            var (a,b)=Tag(r.Node);
            // 101..132 require a per-connection browser signal even if the
            // destination also appears in the independent DNS set.
            int profile=r.Id+1+(restricted.Contains(r.Node)?100:0);
            return FormattableString.Invariant($"{a} {b} {profile} {r.Until} {PreferTcpUntil(r.Node,now)}");
        }).ToArray();
        return rows.Length==0?"":" "+rows.Length+" "+string.Join(" ",rows);
    }
}
internal sealed record VideoNode {
    internal string Host{get;}
    internal IPAddress Address{get;}
    VideoNode(string host,IPAddress ip){Host=host;Address=ip;}
    internal static bool Valid(string host,IPAddress ip)=>PublicNode.Public(ip)&&MediaHost(host);
    internal static bool MediaHost(string host)=>
        host.Length<=86&&host.IndexOf('.') is >0 and <=63&&
        System.Text.RegularExpressions.Regex.IsMatch(host,@"\Ar{1,2}[0-9]{1,3}---sn-[a-z0-9-]{3,52}[a-z0-9]\.(?:googlevideo|c\.youtube)\.com\z");
    internal static VideoNode? Verify(string host,IPAddress ip,IPAddress[] protectedAnswers)=>
        Valid(host,ip)&&(CaptureScope.IsGoogle(ip)||protectedAnswers.Contains(ip))?new(host,ip):null;
}
