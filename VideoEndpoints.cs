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
    DateTime renew;
    Snapshot previous=new("false",null);
    Dictionary<(string,IPAddress),(VideoNode Node,DateTime Until)> accepted=new();
    static Row[]? Media(){
        if(!OperatingSystem.IsWindows()||Interlocked.Exchange(ref reading,1)!=0)return null;
        var values=new List<Row>();
        try{
            dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!;
            dynamic svc=locator.ConnectServer(".",@"root\StandardCimv2");
            var exact=string.Join(" OR ",Names.Select(n=>"Entry='"+n+"'"));
            dynamic rows=svc.ExecQuery("SELECT Entry,Data,TimeToLive FROM MSFT_DNSClientCache WHERE (Entry LIKE '%.googlevideo.com' OR "+exact+") AND (Type=1 OR Type=28) AND TimeToLive>0");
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
        if(force||now>=renew){
            var groups=await Task.WhenAll(Names.Select(Lookup)).ConfigureAwait(false);
            baseline=groups.SelectMany(g=>g.OrderBy(ip=>ip.ToString(),StringComparer.Ordinal)).Where(CaptureScope.IsGoogle).Distinct().ToArray();
            renew=now.AddSeconds(baseline.Length==0?12:60);
        }
        var rows=await cache.ConfigureAwait(false);
        if(rows==null&&!force&&now<retryUntil&&SecureDns.Protected)return previous;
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
        var scope=CaptureScope.Video(baseline.Take(12).Concat(rows.Select(r=>r.Ip).OrderBy(ip=>ip.ToString(),StringComparer.Ordinal).Take(48)).Concat(baseline.Skip(12)),nodes);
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
    internal static bool Valid(string host,IPAddress ip)=>PublicNode.Public(ip)&&
        System.Text.RegularExpressions.Regex.IsMatch(host,@"\Ar{1,2}[0-9]{1,3}---sn-[a-z0-9-]{4,53}\.googlevideo\.com\z");
    internal static VideoNode? Verify(string host,IPAddress ip,IPAddress[] protectedAnswers)=>
        Valid(host,ip)&&(CaptureScope.IsGoogle(ip)||protectedAnswers.Contains(ip))?new(host,ip):null;
}
