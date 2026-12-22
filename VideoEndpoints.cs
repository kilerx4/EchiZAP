using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

// Resolve only YouTube names. No history, wildcard DNS forwarding or changes to the OS resolver.
internal static class VideoEndpoints {
    static readonly string[] Names={
        "www.youtube.com","youtubei.googleapis.com","redirector.googlevideo.com","i.ytimg.com",
        "yt3.ggpht.com","youtube.com","youtu.be","music.youtube.com","m.youtube.com",
        "s.ytimg.com","yt3.googleusercontent.com","yt4.ggpht.com","www.youtube-nocookie.com",
        "studio.youtube.com","youtube.googleapis.com","youtubeembeddedplayer.googleapis.com","i9.ytimg.com"
    };
    static int reading;
    static IPAddress[] Media(){
        if(!OperatingSystem.IsWindows()||Interlocked.Exchange(ref reading,1)!=0)return [];
        var values=new List<IPAddress>();
        try{
            // Include the browser's live YouTube addresses even if its own DNS differs.
            // No hostnames, unrelated entries, browser profiles or cache dump.
            dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!;
            dynamic svc=locator.ConnectServer(".",@"root\StandardCimv2");
            var exact=string.Join(" OR ",Names.Select(n=>"Entry='"+n+"'"));
            dynamic rows=svc.ExecQuery("SELECT Data FROM MSFT_DNSClientCache WHERE (Entry LIKE '%.googlevideo.com' OR "+exact+") AND (Type=1 OR Type=28) AND TimeToLive>0");
            foreach(dynamic row in rows){
                string? address=row.Properties_.Item("Data").Value as string;
                if(IPAddress.TryParse(address,out var ip)&&CaptureScope.IsGoogle(ip))values.Add(ip);
                if(values.Count>=64)break;
            }
        }catch{/* The Windows DNS provider is optional. */}
        finally{Volatile.Write(ref reading,0);}
        return values.ToArray();
    }
    internal static async Task<string> Resolve(bool media){
        using var limit=new CancellationTokenSource(3500);
        using var slots=new SemaphoreSlim(6);
        async Task<IPAddress[]> Lookup(string host){
            try{
                await slots.WaitAsync(limit.Token).ConfigureAwait(false);
                try{return await SecureDns.Lookup(host,limit.Token,true).WaitAsync(limit.Token).ConfigureAwait(false);}
                finally{slots.Release();}
            }catch{return [];}
        }
        async Task<IPAddress[]> Cached(){
            if(!media)return [];
            try{return await Task.Run(Media).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);}
            catch{return [];}
        }
        var edges=Cached();
        var groups=await Task.WhenAll(Names.Select(Lookup)).ConfigureAwait(false);
        // Preserve priority at the cap, even when DNS rotates the same answers.
        static IEnumerable<IPAddress> Ordered(IPAddress[] ips)=>ips.OrderBy(ip=>ip.ToString(),StringComparer.Ordinal);
        var candidates=groups.Take(3).SelectMany(Ordered).Concat(Ordered(await edges.ConfigureAwait(false)))
            .Concat(groups.Skip(3).SelectMany(Ordered));
        return CaptureScope.Video(candidates);
    }
}
