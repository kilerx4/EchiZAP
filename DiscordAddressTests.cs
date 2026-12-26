using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

internal static class DiscordAddressTests {
    const string Upload="discord-attachments-uploads-prd.storage.googleapis.com";
    internal static void Run(Action<bool,string> check)=>Verify(check).GetAwaiter().GetResult();

    static async Task Verify(Action<bool,string> check){
        var covered=IPAddress.Parse("162.159.135.232");
        var upload=IPAddress.Parse("34.144.170.27");
        var upload6=IPAddress.Parse("2a00:1450:4025:401::cf");
        var media6=IPAddress.Parse("2606:4700:7::a29f:82eb");
        var other=IPAddress.Parse("34.153.2.27");
        var scoped=new IPAddress(media6.GetAddressBytes(),3);
        check(DiscordAddresses.Known("discord.media")&&DiscordAddresses.Known("latency.discord.media")&&
            DiscordAddresses.Known(Upload)&&!DiscordAddresses.Known("storage.googleapis.com")&&
            !DiscordAddresses.Known("discord.media.example.org")&&!DiscordAddresses.Known("example.discord.media"),
            "Discord DNS questions restricted to exact service names");
        check(!DiscordAddresses.Public(Upload,1,IPAddress.Loopback)&&
            !DiscordAddresses.Public(Upload,1,IPAddress.Parse("192.168.3.2"))&&
            !DiscordAddresses.Public(Upload,28,IPAddress.IPv6Loopback)&&
            !DiscordAddresses.Public(Upload,28,upload.MapToIPv6())&&
            !DiscordAddresses.Public("discord.media",28,scoped)&&
            !DiscordAddresses.Public("discord.media",28,upload6)&&!DiscordAddresses.Public(Upload,28,media6)&&
            !DiscordAddresses.Public(Upload,28,IPAddress.Parse("2001:db8::1"))&&
            !DiscordAddresses.Public(Upload,1,upload6)&&!DiscordAddresses.Public(Upload,28,upload),
            "Discord DNS rejects non-public, scoped, mismatched and unrelated IPv6 answers");

        int queries=0;
        long clock=100;
        bool fail=false;
        DnsPool.Server Mock(string provider)=>new(provider,(host,type,_)=>{
            Interlocked.Increment(ref queries);
            if(fail&&provider=="Quad9")throw new IOException();
            IPAddress[] ips=(host,type) switch{
                (Upload,1)=>provider=="Cloudflare"?[upload,other,upload,IPAddress.Loopback]:[upload,IPAddress.Loopback],
                (Upload,28)=>[upload6],
                (_,1)=>[covered],
                _=>[media6]
            };
            return Task.FromResult(new DnsMessage.Answer(ips,host==Upload&&type==1&&provider=="Quad9"?10:120));
        });
        using var pool=new DnsPool(Mock("Cloudflare"),Mock("Quad9"));
        DnsPool? active=null;
        var source=new DiscordAddresses(()=>active,()=>clock);
        check(!source.Due&&source.Next==DateTime.MaxValue&&
            (await source.Resolve(default).ConfigureAwait(false)).Length==0&&queries==0,
            "Discord DNS disabled has no lookups or fallback");
        active=pool;
        await pool.DiscordAnswer("unrelated.org",1,default).ConfigureAwait(false);
        await pool.DiscordAnswer(Upload,15,default).ConfigureAwait(false);
        check(source.Due&&queries==0,"Discord DNS unknown names and invalid query types never reach providers");
        var first=await source.Resolve(default).ConfigureAwait(false);
        check(first.Length==3&&first.Contains(media6)&&first.Contains(upload)&&first.Contains(upload6)&&
            !source.Due&&source.Next>DateTime.UtcNow&&queries==12,
            "Discord DNS both providers confirm exact addresses and exclude covered prefixes");
        first[0]=IPAddress.Loopback;
        first.First(ip=>ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6).ScopeId=1;
        clock+=9999;
        var cached=await source.Resolve(default).ConfigureAwait(false);
        check(queries==12&&cached.Length==3&&!cached.Contains(IPAddress.Loopback)&&cached.Contains(media6)&&cached.Contains(upload6)&&cached.SequenceEqual(source.Last),
            "Discord DNS TTL cache is reusable and caller-owned");
        clock++;
        check(source.Due&&!source.Last.Contains(upload)&&source.Last.Length==2,
            "Discord DNS earliest independent TTL removes expired entries before refresh");
        fail=true;
        var partial=await source.Resolve(default).ConfigureAwait(false);
        check(queries==14&&partial.Length==2&&!partial.Contains(upload)&&!source.Due,
            "Discord DNS failed refresh discards stale data but keeps unrelated valid answers");
        clock+=29999;
        await source.Resolve(default).ConfigureAwait(false);
        check(queries==14&&!source.Due,"Discord DNS retry cooldown survives manual refresh");
        clock++;fail=false;
        check((await source.Resolve(default).ConfigureAwait(false)).Contains(upload)&&queries==16,
            "Discord DNS retries only the expired question after cooldown");
        using var duplicate=new DnsPool(Mock("Quad9"),Mock("Quad9"));
        active=duplicate;
        check(source.Last.Length==0&&source.Due&&(await source.Resolve(default).ConfigureAwait(false)).Length==0&&queries==16,
            "Discord DNS pool change expires all entries and identical providers cannot satisfy quorum");

        DnsPool.Server Fixed(string name,IPAddress[] ips,int ttl)=>new(name,(_,_,_)=>Task.FromResult(new DnsMessage.Answer(ips,ttl)));
        using var stale=new DnsPool(Fixed("Cloudflare",[upload],0),Fixed("Quad9",[upload],120));
        using var split=new DnsPool(Fixed("Cloudflare",[upload],60),Fixed("Quad9",[other],60));
        check((await stale.DiscordAnswer(Upload,1,default).ConfigureAwait(false)).Ips.Length==0&&
            (await split.DiscordAnswer(Upload,1,default).ConfigureAwait(false)).Ips.Length==0,
            "Discord DNS never combines stale answers or non-overlapping address sets");
        var many=Enumerable.Range(1,60).Select(n=>IPAddress.Parse("34.144.170."+n)).ToArray();
        using var large=new DnsPool(Fixed("Cloudflare",many,3600),Fixed("Quad9",many.Reverse().ToArray(),3600));
        active=large;
        check((await source.Resolve(default).ConfigureAwait(false)).Length==DiscordAddresses.Limit,
            "Discord DNS caps and deduplicates driver addresses");
        clock+=120000;
        check(source.Due&&source.Last.Length==0,"Discord DNS caps even very long TTL values");

        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0;
        DnsPool.Server Slow(string name)=>new(name,async(_,type,ct)=>{
            Interlocked.Increment(ref reads);
            await release.Task.WaitAsync(ct).ConfigureAwait(false);
            return new DnsMessage.Answer(type==1?[upload]:[],60);
        });
        using var changing=new DnsPool(Slow("Cloudflare"),Slow("Quad9"));
        active=changing;
        var pending=source.Resolve(default);
        active=null;
        release.SetResult();
        check((await pending.ConfigureAwait(false)).Length==0&&source.Last.Length==0&&reads==12,
            "Discord DNS ignores a delayed completion after disabling secure DNS");
        active=changing;
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        try{await source.Resolve(stop.Token).ConfigureAwait(false);throw new Exception("cancelled Discord DNS request");}
        catch(OperationCanceledException){check(source.Last.Length==0&&reads==12,"Discord DNS respects cancellation before dispatch");}
        release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh=source.Resolve(default);
        var concurrent=source.Resolve(default);
        release.SetResult();
        var both=await Task.WhenAll(refresh,concurrent).ConfigureAwait(false);
        check(reads==24&&both.All(ips=>ips.SequenceEqual(new[]{upload})),
            "Discord DNS concurrent callers share one refresh");
        clock+=121000;
        release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var inFlight=new CancellationTokenSource();
        var interrupted=source.Resolve(inFlight.Token);
        inFlight.Cancel();
        try{await interrupted.ConfigureAwait(false);throw new Exception("cancelled live DNS refresh");}
        catch(OperationCanceledException){check(source.Last.Length==0&&source.Due&&reads==36,
            "Discord DNS cancellation during refresh never publishes partial addresses");}
        release.SetResult();
    }
}
