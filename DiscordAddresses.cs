using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

internal static partial class SecureDns {
    // Pool identity changes on reconfiguration. No system DNS fallback here.
    internal static DnsPool? DiscordPool=>pool;
}

internal sealed partial class DnsPool {
    internal async Task<DnsMessage.Answer> DiscordAnswer(string host,int type,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        if(!DiscordAddresses.Known(host)||type is not (1 or 28))return new([],0);
        Server[] providers;
        lock(gate)providers=Ranked().Where(s=>s.Name is "Cloudflare" or "Quad9")
            .DistinctBy(s=>s.Name).ToArray();
        if(providers.Length!=2||life.IsCancellationRequested)return new([],0);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel,life.Token);
        limit.CancelAfter(1700);
        async Task<DnsMessage.Answer> Read(Server provider){
            try{return await provider.Query(host,type,limit.Token).ConfigureAwait(false);}
            catch{cancel.ThrowIfCancellationRequested();return new([],0);}
        }
        var groups=await Task.WhenAll(providers.Select(Read)).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        int seconds=Math.Min(groups[0].Seconds,groups[1].Seconds);
        if(seconds<=0||limit.IsCancellationRequested)return new([],0);
        // Compare only fresh replies to the same question. Neither a union
        // nor a previously cached reply is evidence for a new address.
        var common=groups[0].Ips.Intersect(groups[1].Ips)
            .Where(ip=>DiscordAddresses.Public(host,type,ip)).ToArray();
        if(common.Length==0)return new([],0);
        return new(common.Where(ip=>!CaptureScope.IsDiscord(ip)).OrderBy(ip=>ip.ToString(),StringComparer.Ordinal)
            .Take(DiscordAddresses.Limit).ToArray(),Math.Min(120,seconds));
    }
}

// Supplements the existing Discord HTTPS gate with individual current hosts.
// The process and parsed domain checks remain mandatory. No voice UDP ranges.
internal sealed class DiscordAddresses {
    const string Upload="discord-attachments-uploads-prd.storage.googleapis.com";
    static readonly string[] Names=["discord.media","latency.discord.media",Upload];
    static readonly IPNetwork Cloudflare6=IPNetwork.Parse("2606:4700::/32");
    internal const int Limit=24;
    internal static bool Known(string host)=>Names.Contains(host,StringComparer.Ordinal);
    internal static bool Public(string host,int type,IPAddress ip){
        if(!Known(host))return false;
        if(type==1)return PublicNode.Public(ip);
        if(type!=28||ip.AddressFamily!=AddressFamily.InterNetworkV6||ip.IsIPv4MappedToIPv6||ip.ScopeId!=0)return false;
        // These allocations validate individual DNS answers only. Never pass
        // provider-wide IPv6 network prefixes to the capture filter.
        return host==Upload?CaptureScope.IsGoogle(ip):Cloudflare6.Contains(ip);
    }

    sealed record Row(string Host,int Type,IPAddress[] Addresses,long Until);
    sealed record Snapshot(DnsPool Pool,Row[] Rows);
    volatile Snapshot? cache;
    readonly SemaphoreSlim writer=new(1,1);
    readonly Func<DnsPool?> current;
    readonly Func<long> clock;
    internal DiscordAddresses():this(()=>SecureDns.DiscordPool,()=>Environment.TickCount64){}
    internal DiscordAddresses(Func<DnsPool?> current,Func<long> clock){
        this.current=current;this.clock=clock;
    }
    long Remaining(){
        var pool=current();
        if(pool==null)return long.MaxValue;
        var state=cache;
        return state?.Pool==pool?state.Rows.Min(r=>r.Until)-clock():0;
    }
    internal bool Due=>Remaining()<=0;
    internal DateTime Next{
        get{
            long ms=Remaining();
            return ms==long.MaxValue?DateTime.MaxValue:ms<=0?DateTime.MinValue:DateTime.UtcNow.AddMilliseconds(ms);
        }
    }
    internal IPAddress[] Last{
        get{
            var state=cache;
            if(state==null||state.Pool!=current())return [];
            long now=clock();
            return state.Rows.Where(r=>r.Until>now).SelectMany(r=>r.Addresses)
                .Distinct().OrderBy(ip=>ip.ToString(),StringComparer.Ordinal).Take(Limit)
                .Select(ip=>new IPAddress(ip.GetAddressBytes())).ToArray();
        }
    }

    internal async Task<IPAddress[]> Resolve(CancellationToken cancel){
        await writer.WaitAsync(cancel).ConfigureAwait(false);
        try{
            var pool=current();
            if(pool==null){cache=null;return [];}
            var state=cache;
            var prior=state?.Pool==pool?state.Rows:Array.Empty<Row>();
            long start=clock();
            async Task<Row> Refresh(string host,int type){
                var row=prior.FirstOrDefault(r=>r.Host==host&&r.Type==type);
                if(row!=null&&row.Until>start)return row;
                var answer=await pool.DiscordAnswer(host,type,cancel).ConfigureAwait(false);
                // Include time spent waiting for both answers in the TTL budget.
                long expiry=start+answer.Seconds*1000L;
                long now=clock();
                return expiry>now?new(host,type,answer.Ips,expiry):new(host,type,[],now+30000);
            }
            var rows=await Task.WhenAll(Names.SelectMany(h=>new[]{Refresh(h,1),Refresh(h,28)})).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if(current()!=pool)return [];
            cache=new(pool,rows);
            return Last;
        }finally{writer.Release();}
    }
}
