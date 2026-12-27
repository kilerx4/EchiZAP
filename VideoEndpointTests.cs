using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

internal static class VideoEndpointTests {
    static string Name(int i)=>$"rr{i}---sn-abcd.googlevideo.com";
    static JsonElement State(IEnumerable<string> hosts)=>JsonSerializer.SerializeToElement(new {
        net=new {http_server_properties=new {
            servers=Enumerable.Range(201,4).Select(i=>new {server="https://"+Name(i)+":443"}),
            broken_alternative_services=hosts.Select(host=>new {host})
        }}
    });

    static async Task Polling(Action<bool,string> check){
        var node=VideoNode.Verify(Name(1),IPAddress.Parse("142.251.155.17"),[])!;
        var snapshot=new VideoEndpoints.Snapshot(CaptureScope.Video([],new[]{node}),node);
        var slow=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0,applied=0;
        Task<VideoEndpoints.Snapshot?> Read(){reads++;return Task.FromResult<VideoEndpoints.Snapshot?>(snapshot);}
        Task Publish(VideoEndpoints.Snapshot s){
            if(!slow.Task.IsCompleted&&s.Target==node)applied++;
            if(applied==2)slow.SetResult(37);
            return Task.CompletedTask;
        }
        var result=await VideoPolling.During(slow.Task,()=>reads<3,()=>Task.CompletedTask,Read,Publish).WaitAsync(TimeSpan.FromSeconds(2));
        check(result==37&&reads==2&&applied==2,"slow Discord checks allow repeated video refreshes before the batch returns");
        await VideoPolling.During(slow.Task,()=>true,()=>throw new Exception("extra timer"),Read,Publish);
        check(reads==2&&applied==2,"completed service batch does not start a redundant DNS refresh");

        bool enabled=true;
        var pending=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late=new TaskCompletionSource<VideoEndpoints.Snapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int stale=0;
        var watch=VideoPolling.During(pending.Task,()=>enabled,()=>Task.CompletedTask,
            ()=>{started.SetResult();return late.Task;},s=>{stale++;return Task.CompletedTask;});
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        enabled=false;
        late.SetResult(snapshot);pending.SetResult(42);
        check(await watch.WaitAsync(TimeSpan.FromSeconds(2))==42&&stale==0,"VPN pause or a changed network discards in-flight video discovery");
        var complete=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished=VideoPolling.During(complete.Task,()=>true,()=>Task.CompletedTask,
            ()=>{complete.SetResult(8);return Task.FromResult<VideoEndpoints.Snapshot?>(snapshot);},
            s=>{stale++;return Task.CompletedTask;});
        check(await finished==8&&stale==0,"a service batch finishing during DNS lookup avoids a late engine switch");
        int epoch=1;
        var toggled=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed=VideoPolling.During(toggled.Task,()=>epoch==1,()=>Task.CompletedTask,
            ()=>{epoch+=2;return Task.FromResult<VideoEndpoints.Snapshot?>(snapshot);},
            s=>{stale++;return Task.CompletedTask;});
        toggled.SetResult(9);
        check(await resumed==9&&stale==0,"a stop and resume cannot publish the previous session's DNS result");
        var waiting=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var skipped=VideoPolling.During(waiting.Task,()=>enabled,()=>throw new Exception("paused timer"),Read,Publish);
        waiting.SetResult(21);
        check(await skipped==21&&reads==2,"disabled YouTube starts no polling while other services run");

        var report=new Report(new(14),new(42),"","",true);
        var unchanged=VideoPolling.Complete([report,report,report],false);
        var moved=VideoPolling.Complete([report,report,report],true);
        check(!unchanged.RetryVideo&&unchanged.Results[1]==report&&moved.RetryVideo&&
              moved.Results[0]==report&&moved.Results[1]==null&&moved.Results[2]==report,
            "a video host change excludes only the old YouTube probe");
    }

    internal static async Task Run(Action<bool,string> check){
        await Polling(check);
        var feed=new VideoEndpoints.HintCache();
        var names=Enumerable.Range(1,139).Select(Name).ToList();
        var first=feed.Update(State(names));
        check(first.Length==143&&first.Contains(Name(13))&&names.TakeLast(6).All(first.Contains),
            "Yandex selection preserves six recent names and early cache entries");
        names.Insert(61,Name(180));
        var changed=feed.Update(State(names));
        check(changed.Length==144&&changed[0]==Name(180)&&changed.SequenceEqual(feed.Update(State(names)))&&
            changed.Contains(Name(13))&&names.TakeLast(6).All(changed.Contains),
            "new video host inside a long list survives unrelated writes");
        var invalid=VideoEndpoints.BrowserNames(State(new[]{
            Name(1)+"/watch",Name(2)+":443","rr4---sn-test-.googlevideo.com",
            "rr123---sn-"+new string('x',53)+".googlevideo.com","rr5---sn-abcd.c.youtube.com"
        }));
        check(invalid.Length==4&&VideoEndpoints.BrowserNames(JsonSerializer.SerializeToElement(new {net=0})).Length==0,
            "Yandex samples only exact Googlevideo names and HTTPS server keys");

        // Simulate a deadline cutting off a slow first batch without any network.
        var now=DateTime.UtcNow;
        using var budget=new CancellationTokenSource();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests=0;
        async Task<DnsMessage.Answer> Slow(string host,CancellationToken ct){
            if(Interlocked.Increment(ref requests)==4){
                budget.Cancel();
                started.TrySetResult();
            }
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            return new([],0);
        }
        await feed.Resolve(now,Slow,budget.Token);
        check(requests==4&&!feed.Valid(now).Any(),"bounded Yandex DoH concurrency and cancellation");
        var ip=IPAddress.Parse("142.251.155.17");
        var other=IPAddress.Parse("142.251.155.18");
        var calls=new List<string>();
        await feed.Resolve(now.AddSeconds(10),(host,_)=>{
            calls.Add(host);
            return Task.FromResult(new DnsMessage.Answer([ip,other,ip],60));
        },default);
        var pairs=feed.Valid(now.AddSeconds(11));
        check(calls.SequenceEqual(changed.Skip(4).Concat(changed.Take(4)))&&pairs.Length==changed.Length*2,
            "deferred names precede retries and aliases retain both addresses");
        await feed.Resolve(now.AddSeconds(30),(_,_)=>{requests++;return Task.FromResult(new DnsMessage.Answer([],0));},default);
        check(requests==4,"fresh video DNS answers reused per host");
        await feed.Resolve(now.AddSeconds(56),(_,_)=>Task.FromResult(new DnsMessage.Answer([],0)),default);
        check(feed.Valid(now.AddSeconds(58)).Length==changed.Length*2&&feed.Valid(now.AddSeconds(71)).Length==0,
            "failed refresh neither erases fresh video pairs nor extends their lifetime");
        feed.Update(State([]));
        check(feed.Valid(now.AddSeconds(59)).Length==8,"removed video names leave the cache immediately");

        var rolling=new VideoEndpoints.HintCache();
        var regionNames=Enumerable.Range(1,38).SelectMany(index=>new[]{1,2}.Select(x=>
            $"rr{x}---sn-bcd{index}.googlevideo.com")).ToArray();
        rolling.Update(State(regionNames));
        int windows=0;
        var seenNames=new HashSet<string>();
        while(rolling.HasPending&&windows++<15)
            await rolling.Resolve(now,(host,_)=>{
                checkUnique(host);
                return Task.FromResult(new DnsMessage.Answer([host.StartsWith("rr1-")?ip:other],60));
            },default,40);
        void checkUnique(string host){
            if(!seenNames.Add(host))throw new Exception("Repeated fresh name");
        }
        check(windows>1&&windows<15&&!rolling.HasPending&&seenNames.Count==80+192&&
            regionNames.All(seenNames.Contains)&&rolling.Valid(now).Length==seenNames.Count,
            "cache advances over every due browser and neighbour batch, without repeating fresh answers");
        var localFeed=new VideoEndpoints.HintCache();
        var seeds=new[]{Name(2),Name(3)};
        var publicCache=IPAddress.Parse("93.184.216.34");
        var secondCache=IPAddress.Parse("93.184.216.35");
        var requestsByName=new List<string>();
        Task<DnsMessage.Answer> Answer(string h,CancellationToken _){
            requestsByName.Add(h);
            if(h==seeds[0])return Task.FromResult(new DnsMessage.Answer([publicCache],18));
            if(h==seeds[1])return Task.FromResult(new DnsMessage.Answer([secondCache],60));
            if(h==Name(4))return Task.FromResult(new DnsMessage.Answer([IPAddress.Parse("93.184.216.36")],60));
            if(h==Name(5))return Task.FromResult(new DnsMessage.Answer([ip],60));
            if(h==Name(6))return Task.FromResult(new DnsMessage.Answer([IPAddress.Loopback],60));
            return Task.FromResult(new DnsMessage.Answer([],0));
        }
        localFeed.Update(State(seeds.Take(1)));
        await localFeed.Resolve(now,Answer,default);
        check(requestsByName.Count==5&&localFeed.Valid(now).Length==1,"one ISP hostname cannot make an edge group");
        localFeed.Update(State(seeds));
        await localFeed.Resolve(now.AddSeconds(1),Answer,default);
        var local=localFeed.Valid(now.AddSeconds(2));
        check(local.Select(n=>n.Host).ToHashSet().SetEquals(seeds.Append(Name(4)))&&
            requestsByName.Where(n=>n.StartsWith("rr")&&!n.StartsWith("rr20")).Distinct().Count()==8,
            "only exact public ISP peers in the same confirmed Googlevideo group are allowed");
        check(localFeed.Valid(now.AddSeconds(18)).Single().Host==seeds[1],
            "a stale seed removes derived video addresses before their own expiry");
        localFeed.Update(State(seeds.Take(1)));
        check(localFeed.Valid(now.AddSeconds(3)).Single().Host==seeds[0],
            "removing a browser seed retires the group immediately");
        var repeated=new VideoEndpoints.HintCache();
        repeated.Update(State(seeds));
        int asksSame=0;
        await repeated.Resolve(now,(host,_)=>{
            asksSame++;
            return Task.FromResult(new DnsMessage.Answer([publicCache],90));
        },default);
        check(asksSame==6&&repeated.Valid(now).Length==6,"same-IP aliases do not authorize a new provider group");
        var bounded=new VideoEndpoints.HintCache();
        var groups=Enumerable.Range(1,4).SelectMany(i=>seeds.Select(h=>h.Replace("-abcd","-abcd"+i))).ToArray();
        bounded.Update(State(groups));
        int probes=0;
        await bounded.Resolve(now,(host,_)=>{
            probes++;
            return Task.FromResult(new DnsMessage.Answer([host.StartsWith("rr2-")?publicCache:secondCache],60));
        },default);
        check(probes==36&&bounded.Valid(now.AddSeconds(5)).Length==36,
            "bounded ISP group probes without recursive expansion");

        var active=VideoNode.Verify(Name(4),IPAddress.Parse("93.184.216.36"),[IPAddress.Parse("93.184.216.36")])!;
        var standby=VideoNode.Verify(Name(2),publicCache,[publicCache])!;
        var idle=VideoNode.Verify(Name(3),ip,[])!;
        var live=new VideoEndpoints();
        live.Received(active,now);
        live.Observe(idle.Host,idle.Address);
        check(live.Observed([active,idle],now.AddSeconds(3))==active&&
            live.Observed([idle],now.AddSeconds(5))==idle&&live.Observed([active,idle],now.AddSeconds(11))==idle,
            "a live video stream takes priority over background preconnect only while present and fresh");
        check(VideoEndpoints.ProbeTarget([idle],[active],null,[])==active&&
            VideoEndpoints.ProbeTarget([standby],[active],null,[])==standby&&
            VideoEndpoints.ProbeTarget([idle],[],null,[])==idle,
            "without live traffic prefer confirmed ISP media and keep DNS-only fallback");
        check(VideoEndpoints.ProbeTarget([idle],[standby,active],active,[])==active&&
            VideoEndpoints.ProbeTarget([idle],[standby],active,[])==standby,
            "a long-lived stream keeps its probe through hint reordering, never after DNS removal");
        check(VideoEndpoints.Sample(active,[active,standby,AliasFor(standby),idle]).SequenceEqual([active,idle,standby])&&
            VideoEndpoints.Sample(null,[]).Length==0,
            "diagnostic sample covers Google and ISP nodes without counting an alias twice");
        static VideoNode AliasFor(VideoNode n)=>VideoNode.Verify(Name(7),n.Address,[n.Address])!;

        var endpoints=new VideoEndpoints();
        endpoints.Observe(Name(13));
        check(endpoints.Observed(pairs,now)==null,"hostname alone cannot select an ambiguous address");
        endpoints.Observe(Name(13),other);
        endpoints.Observe(Name(13),IPAddress.Parse("142.251.155.19"));
        endpoints.Observe(Name(200),ip);
        check(endpoints.Observed(pairs,now)==VideoNode.Verify(Name(13),other,[])&&
            endpoints.Observed(pairs,DateTime.UtcNow.AddSeconds(36))==null,
            "only a fresh verified SNI and address pair can prioritize a media node");
        var crowded=Enumerable.Range(1,25).Select(i=>VideoNode.Verify(Name(i),IPAddress.Parse("142.251.155."+i),[])!).ToArray();
        var alias=VideoNode.Verify(Name(40),crowded[0].Address,[])!;
        var kept=VideoEndpoints.LimitHints([..crowded,alias],crowded[^1]);
        check(kept[0]==crowded[^1]&&kept.Length==26&&kept.Contains(alias)&&kept.Select(n=>n.Address).Distinct().Count()==25,
            "video scope reserves a verified alternate IP without deleting same-IP aliases");
        bool mismatch=false;
        try{endpoints.Pin(ip,crowded[0]);}catch(ArgumentException){mismatch=true;}
        check(mismatch,"relay cannot pin a mismatched media address");
        int asks=0;
        async Task<MediaRecovery.Result?> Try(Sample live,bool verified=true){
            asks=0;
            return await MediaRecovery.Compare(13,id=>{
                asks++;
                return Task.FromResult(new MediaRecovery.Result(id,id==13?live:new Sample(id==27?240:95),id==13?verified:id==27));
            },default);
        }
        check(await Try(new(125))==null&&asks==1&&await Try(new(-1),false)==null&&asks==1,
            "a working or unconfirmed primary needs no recovery traffic");
        check(await Try(new(-1,"HTTP 403"))==null&&asks==1&&await Try(new(-1,"HTTP 429"))==null&&asks==1,
            "a denied or rate-limited response stops the media recheck");
        check((await Try(new(-1,"timeout")))?.Profile==27&&asks==3,
            "only a confirmed backup for the exact media request can win");
        async Task<MediaRecovery.Result?> Paired(Sample primary,bool confirmed=true,string denied=""){
            asks=0;
            return await MediaRecovery.Compare(13,id=>{
                asks++;
                Sample reply=id==13?primary:id==27?new(192):denied.Length!=0?new(-1,denied):new(350);
                return Task.FromResult(new MediaRecovery.Result(id,reply,id!=13||confirmed));
            },default,true);
        }
        check((await Paired(new(80)))?.Profile==27&&asks==3&&
            await Paired(new(80),false)==null&&asks==1,"short browser pair challenges a good 204 only with confirmed primary");
        check(await Paired(new(-1,"HTTP 403"))==null&&asks==1&&await Paired(new(-1,"HTTP 429"))==null&&asks==1&&
            await Paired(new(70),true,"HTTP 429")==null,"explicit media denials and rate limiting halt trial selection");
        using var mid=new CancellationTokenSource();
        bool interrupted=false;
        try{
            await MediaRecovery.Compare(13,id=>{
                if(id!=13)throw new Exception("probe after cancellation");
                mid.Cancel();
                return Task.FromResult(new MediaRecovery.Result(id,new(23),true));
            },mid.Token,true);
        }catch(OperationCanceledException){interrupted=true;}
        check(interrupted,"a network change after the first reply cancels alternate media checks");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();bool cancelledEarly=false;
        try{await MediaRecovery.Compare(13,_=>throw new Exception("unexpected probe"),cancelled.Token);}
        catch(OperationCanceledException){cancelledEarly=true;}
        check(cancelledEarly,"paused recovery never starts another connection");
    }
}
