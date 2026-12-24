using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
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
    internal sealed record Snapshot(string Scope,VideoNode? Target);
    record Row(string Host,IPAddress Ip,uint Ttl);
    IPAddress[] baseline=[];
    DateTime renew,hintRefresh,hintExpiry,hintWrite;
    VideoNode[] hints=[];
    string[] hintNames=[];
    internal static string[] BrowserNames(System.Text.Json.JsonElement state){
        var net=state.GetProperty("net").GetProperty("http_server_properties");
        IEnumerable<string> Hosts(string list,string key,string prefix){
            if(!net.TryGetProperty(list,out var entries))yield break;
            foreach(var e in entries.EnumerateArray().Reverse()){
                if(!e.TryGetProperty(key,out var value)||value.GetString() is not string v||!v.StartsWith(prefix,StringComparison.Ordinal))continue;
                var h=v[prefix.Length..];
                if(h.Length<=86&&System.Text.RegularExpressions.Regex.IsMatch(h,@"\Arr?[0-9]{1,3}---sn-[a-z0-9-]{4,53}\.googlevideo\.com\z"))yield return h;
            }
        }
        return Hosts("broken_alternative_services","host","").Take(6).Concat(Hosts("servers","server","https://").Take(4)).Distinct().ToArray();
    }
    async Task BrowserHints(DateTime now,CancellationToken ct){
        if(!SecureDns.Protected){hints=[];return;}
        if(now>=hintExpiry)hints=[];
        try{
            var path=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Yandex","YandexBrowser","User Data","Default","Network","Network Persistent State");
            var stamp=System.IO.File.GetLastWriteTimeUtc(path);
            if(stamp<now.AddMinutes(-20)){hints=[];return;}
            if(stamp!=hintWrite){
                using var file=new System.IO.FileStream(path,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite|System.IO.FileShare.Delete);
                if(file.Length>2097152)return;
                using var doc=await System.Text.Json.JsonDocument.ParseAsync(file,cancellationToken:ct).ConfigureAwait(false);
                var names=BrowserNames(doc.RootElement);
                hintWrite=stamp;
                if(!names.SequenceEqual(hintNames)){hintNames=names;hintRefresh=default;}
            }
            if(now<hintRefresh)return;
            hintRefresh=now.AddSeconds(45);
            var results=await Task.WhenAll(hintNames.Select(async host=>{
                var ips=await SecureDns.VideoHint(host,ct).ConfigureAwait(false);
                return ips.Select(ip=>VideoNode.Verify(host,ip,ips)).OfType<VideoNode>().Take(2);
            })).ConfigureAwait(false);
            hints=results.SelectMany(x=>x).DistinctBy(x=>x.Address).Take(12).ToArray();
            hintExpiry=now.AddSeconds(60);
        }catch(Exception){/* Optional network metadata, never required for normal DNS. */}
    }
    readonly object gate=new();
    readonly Dictionary<IPAddress,(VideoNode? Node,DateTime Until)> window=new();
    internal void Pin(IPAddress ip,VideoNode? node){
        if(!CaptureScope.IsGoogle(ip)&&node?.Address!=ip)throw new ArgumentException();
        lock(gate){
            window.Remove(ip);
            if(window.Count>=24)window.Remove(window.MinBy(x=>x.Value.Until).Key);
            window[ip]=(node,DateTime.UtcNow.AddSeconds(60));
        }
    }
    Snapshot previous=new("false",null);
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
                if(values.Count>=128)break;
            }
        }catch{return null;}
        finally{Volatile.Write(ref reading,0);}
        return values.ToArray();
    }
    internal async Task<Snapshot> Refresh(bool media,bool force){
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
        if(force||now>=renew){
            var groups=await Task.WhenAll(Names.Select(Lookup)).ConfigureAwait(false);
            baseline=groups.SelectMany(g=>g.OrderBy(ip=>ip.ToString(),StringComparer.Ordinal)).Where(CaptureScope.IsGoogle).Distinct().ToArray();
            renew=now.AddSeconds(baseline.Length==0?12:60);
        }
        var rows=await cache.ConfigureAwait(false);
        await browser.ConfigureAwait(false);
        lock(gate)if(rows==null&&!force&&now<retryUntil&&SecureDns.Protected&&window.Count==0)return previous;
        if(rows!=null)retryUntil=now.AddSeconds(12);
        rows??=[];
        // Prefer ISP cache nodes, then longer-lived entries. Never retain signed playback URLs or a
        // browser history. Off-network IPv4 needs independent DNS-over-HTTPS agreement.
        var recent=rows.Where(r=>VideoNode.Valid(r.Host,r.Ip)).OrderBy(r=>CaptureScope.IsGoogle(r.Ip)).ThenByDescending(r=>r.Ttl)
            .ThenBy(r=>r.Host,StringComparer.Ordinal).DistinctBy(r=>r.Ip).Take(24).ToArray();
        async Task<(VideoNode? Node,DateTime Until)> Confirm(Row r){
            if(accepted.TryGetValue((r.Host,r.Ip),out var cached)&&cached.Until>now&&SecureDns.Protected)
                return cached;
            var answers=CaptureScope.IsGoogle(r.Ip)||!SecureDns.Protected?Array.Empty<IPAddress>():await Lookup(r.Host).ConfigureAwait(false);
            return (VideoNode.Verify(r.Host,r.Ip,answers),now.AddSeconds(Math.Min(r.Ttl,60u)));
        }
        var results=await Task.WhenAll(recent.Select(Confirm)).ConfigureAwait(false);
        var nodes=results.Select(r=>r.Node).OfType<VideoNode>().ToArray();
        // Keep the target stable across refreshes. Prefer a newly discovered ISP
        // cache to a stale one, even when the stale entry has a longer DNS TTL.
        var target=Pick(nodes,previous.Target,accepted.Keys);
        accepted=results.Where(r=>r.Node!=null).ToDictionary(r=>(r.Node!.Host,r.Node.Address),r=>(r.Node!,r.Until));
        IPAddress[] active;
        lock(gate){
            foreach(var ip in window.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())window.Remove(ip);
            active=window.Keys.ToArray();
            var playing=window.Values.Where(v=>v.Node!=null).OrderByDescending(v=>v.Until).Select(v=>v.Node!).ToArray();
            if(playing.Length!=0){
                target=playing[0];
                nodes=playing.Concat(nodes).DistinctBy(n=>n.Address).ToArray();
            }
        }
        var scope=CaptureScope.Video(active.Concat(baseline.Take(12)).Concat(rows.Select(r=>r.Ip).OrderBy(ip=>ip.ToString(),StringComparer.Ordinal).Take(48)).Concat(baseline.Skip(12)),media&&SecureDns.Protected?nodes.Concat(hints):nodes);
        return previous=new(scope,target);
    }
    internal static VideoNode? Pick(VideoNode[] nodes,VideoNode? current,ICollection<(string,IPAddress)> known){
        var local=nodes.Where(n=>!CaptureScope.IsGoogle(n.Address)).ToArray();
        var pool=local.Length>0?local:nodes;
        return pool.FirstOrDefault(n=>!known.Contains((n.Host,n.Address)))??
            pool.FirstOrDefault(n=>n==current)??pool.FirstOrDefault();
    }
    DateTime retryUntil;
}

internal sealed record VideoNode {
    internal string Host{get;}
    internal IPAddress Address{get;}
    VideoNode(string host,IPAddress ip){Host=host;Address=ip;}
    internal static bool Valid(string host,IPAddress ip)=>PublicNode.Public(ip)&&MediaHost(host);
    internal static bool MediaHost(string host)=>
        System.Text.RegularExpressions.Regex.IsMatch(host,@"\Ar{1,2}[0-9]{1,3}---sn-[a-z0-9-]{4,53}\.(?:googlevideo|c\.youtube)\.com\z");
    internal static VideoNode? Verify(string host,IPAddress ip,IPAddress[] protectedAnswers)=>
        Valid(host,ip)&&(CaptureScope.IsGoogle(ip)||protectedAnswers.Contains(ip))?new(host,ip):null;
}
