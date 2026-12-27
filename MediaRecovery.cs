using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

// One bounded confirmation of an observed failure. No player URLs, account
// data or cookies. Only the exact verified TLS name and address.
internal static class MediaRecovery {
    internal record Result(int Profile,Sample Reply,bool Confirmed){
        internal bool Connected{get;init;}
        internal bool TlsReady{get;init;}
    }
    internal static async Task<Result> Probe(Wire wire,VideoNode node,int id,CancellationToken cancel,int timeout=2500){
        if(id is <0 or >31)throw new ArgumentOutOfRangeException(nameof(id));
        var probe=wire with{Candidate=id,Ports=new(),Progress=new()};
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        long started=Environment.TickCount64;
        var reply=await Probes.Check(probe,"https://"+node.Host+"/generate_204",node.Address,limit.Token);
        await Task.Delay(65,cancel);
        var ports=probe.Ports.ToArray();
        return new(id,reply,ports.Length==1&&ports[0]%32==id&&Engine.Seen(ports[0],started)){
            Connected=ports.Length>0,TlsReady=probe.Progress.Tls>0
        };
    }
    // Two candidates per check. Start with distinct plans that delivered a
    // response in the 32-profile audit, then cover the rest on later failures.
    static readonly int[] priority=new[]{13,27,5,30,4}.Concat(Enumerable.Range(0,32)).Distinct().ToArray();
    internal static int[] Alternatives(int current,int offset){
        if(current is <0 or >31||offset is <0 or >30)throw new ArgumentOutOfRangeException();
        var pool=priority.Where(id=>id!=current).ToArray();
        return [pool[offset],pool[(offset+1)%pool.Length]];
    }
    internal static async Task<Result?> Compare(int current,Func<int,Task<Result>> test,CancellationToken cancel,
        bool repeatedShort=false,Action<Result>? primaryChecked=null,int offset=0){
        if(current is <0 or >31)return null;
        cancel.ThrowIfCancellationRequested();
        var primary=await test(current);
        cancel.ThrowIfCancellationRequested();
        // Warm-up stops at a successful small HTTPS reply. Repeated short
        // browser transfers can justify an alternate even after a good 204.
        primaryChecked?.Invoke(primary);
        if(!primary.Confirmed||primary.Profile!=current||primary.Reply.Ok&&!repeatedShort||
            primary.Reply.Error.StartsWith("HTTP ",StringComparison.Ordinal))return null;
        var candidates=Alternatives(current,offset);
        var replies=await Task.WhenAll(candidates.Select(test));
        cancel.ThrowIfCancellationRequested();
        if(replies.Any(r=>r.Reply.Error is "HTTP 429" or "HTTP 403"))return null;
        return replies.Where((r,i)=>r.Profile==candidates[i]&&r.Confirmed&&r.Reply.Ms is >=0 and <=2500)
            .OrderBy(r=>r.Reply.Ms).FirstOrDefault();
    }
}

// Only prime a newly learned TLS destination after the engine has admitted it.
// A small request may select an alternate for the next socket, never a playback status.
internal sealed class MediaWarmup {
    readonly System.Collections.Generic.Dictionary<VideoNode,long> pending=new();
    readonly System.Collections.Generic.Dictionary<VideoNode,long> started=new();
    readonly System.Collections.Generic.Dictionary<VideoNode,long> recent=new();
    internal void Clear(){pending.Clear();started.Clear();recent.Clear();}
    internal void Defer(VideoNode node,long now){
        if(!started.Remove(node,out var start))return;
        recent.Remove(node);
        if(now<start+7000&&pending.Count<VideoEndpoints.LiveLimit)pending.TryAdd(node,start+7000);
    }
    internal void Add(VideoNode node,long now){
        foreach(var n in recent.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray())recent.Remove(n);
        if(!recent.ContainsKey(node)&&pending.Count<VideoEndpoints.LiveLimit)pending.TryAdd(node,now+7000);
    }
    internal VideoNode[] Take(VideoEndpoints source,long now,int slots){
        foreach(var n in recent.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray())recent.Remove(n);
        foreach(var n in started.Where(p=>p.Value+30000<=now).Select(p=>p.Key).ToArray())started.Remove(n);
        var result=new System.Collections.Generic.List<VideoNode>();
        foreach(var (node,expiry) in pending.ToArray()){
            if(expiry<=now){pending.Remove(node);continue;}
            if(started.Count>=4||result.Count>=slots)continue;
            if(source.Verified(node.Host,node.Address)!=node)continue;
            pending.Remove(node);started[node]=now;recent[node]=now+30000;result.Add(node);
        }
        return result.ToArray();
    }
}

// A slow node must not block a different server after a handoff. Bound
// concurrency, per-destination retries and total traffic independently.
internal sealed class MediaBudget {
    readonly System.Collections.Generic.HashSet<VideoNode> active=new();
    readonly System.Collections.Generic.Dictionary<VideoNode,long> next=new();
    readonly System.Collections.Generic.Queue<long> starts=new();
    long quietUntil;
    internal void Prune(Func<VideoNode,bool> keep){
        foreach(var n in next.Keys.Where(n=>!keep(n)).ToArray())next.Remove(n);
    }
    internal bool Start(VideoNode node,long now,bool quiet){
        foreach(var n in next.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray())next.Remove(n);
        while(starts.TryPeek(out long at)&&at+45000<=now)starts.Dequeue();
        if(now<quietUntil||active.Count>=2||active.Contains(node)||next.ContainsKey(node)||
            starts.Count>=(quiet?1:4))return false;
        starts.Enqueue(now);
        active.Add(node);
        next[node]=now+(quiet?120000:45000);
        if(quiet)quietUntil=next[node];
        return true;
    }
    internal void End(VideoNode node)=>active.Remove(node);
}

public partial class Shell {
    readonly MediaWarmup learned=new();
    async Task<MediaRecovery.Result> TestMediaRoute(Wire adapter,VideoNode node,int profile,int active,
        CancellationToken stop,int ticket=0){
        var r=await MediaRecovery.Probe(adapter,node,profile,stop,ticket==0?1350:2500);
        Log.Add(ActionKind.MediaProbe,Area.YouTube,r.Confirmed?SupportLog.Code(r.Reply):Outcome.Unverified,
            r.Profile+1,r.Reply.Ms,r.Connected?1:0,r.TlsReady?1:0,profile==active?1:0,ticket,SupportLog.Code(r.Reply));
        return r;
    }
    int preparing;
    void PrimeDiscovered(){
        if(discoveryLife==null||wire==null||!prefs.YandexDiscovery||prefs.Quiet||!engine.Alive||
            cards[1].Rule.Mode!=0||NeedsVideoSwitch||pending||shutting||!running||VpnHold)return;
        foreach(var node in learned.Take(endpoints,Environment.TickCount64,2-preparing))
            _=PrimeOne(node,wire,endpoints,discoveryLife.Token);
    }
    async Task PrimeOne(VideoNode node,Wire adapter,VideoEndpoints source,CancellationToken cancel){
        bool Current()=>!cancel.IsCancellationRequested&&!pending&&running&&!shutting&&!VpnHold&&engine.Alive&&
            !NeedsVideoSwitch&&prefs.YandexDiscovery&&!prefs.Quiet&&cards[1].Rule.Mode==0&&source==endpoints&&
            adapter.SameLink(wire)&&source.Verified(node.Host,node.Address)==node&&signals.Status(node,Environment.TickCount64)!=2&&
            mediaChoice.Find(node,Ranking.Now)==null&&mediaChoice.CanRecheck(node,MediaChoice.Bootstrap,Ranking.Now);
        preparing++;
        try{
            await Task.Delay(300,cancel);
            if(!Current()){
                if(!cancel.IsCancellationRequested&&source==endpoints&&(pending||NeedsVideoSwitch||!engine.Alive))
                    learned.Defer(node,Environment.TickCount64);
                return;
            }
            var result=await MediaRecovery.Compare(MediaChoice.Bootstrap,id=>Current()?
                TestMediaRoute(adapter,node,id,MediaChoice.Bootstrap,cancel):
                Task.FromResult(new MediaRecovery.Result(id,new(-1),false)),cancel);
            if(result==null||!Current())return;
            var report=new Report(new(-1),result.Reply,"","",result.Confirmed){MediaChecked=true};
            if(mediaChoice.Record(node,result.Profile,report,Ranking.Now)){
                Apply();
                Log.Add(ActionKind.Switch,Area.YouTube,Outcome.Backup,result.Profile+1,MediaChoice.Bootstrap+1);
            }
        }catch(OperationCanceledException){}
        catch(Exception e){if(!cancel.IsCancellationRequested)Log.Add(ActionKind.Fault,Area.YouTube,SupportLog.Error(e));}
        finally{preparing--;}
    }
    MediaBudget rechecks=new();
    async Task RecheckMedia(VideoNode node,int id,Wire adapter,VideoEndpoints source,CancellationToken stop,int packets){
        int epoch=generation,ticket=signals.Ticket(node);
        long started=Environment.TickCount64;
        bool Current()=>!stop.IsCancellationRequested&&generation==epoch&&!pending&&running&&!shutting&&!VpnHold&&
            engine.Alive&&!NeedsVideoSwitch&&cards[1].Rule.Mode==0&&source==endpoints&&adapter.SameLink(wire)&&
            source.Verified(node.Host,node.Address)==node&&signals.Pending(node,id+1,ticket,Environment.TickCount64)&&
            mediaChoice.CanRecheck(node,id,Ranking.Now,true);
        var budget=rechecks;
        int selected=id;
        var primary=Outcome.Unverified;
        void Note(Outcome state)=>Log.Add(ActionKind.MediaRecovery,Area.YouTube,state,selected+1,id+1,
            packets,2,(int)Math.Clamp(Environment.TickCount64-started,0,60000),ticket,primary);
        if(!Current()){Note(Outcome.Cancelled);return;}
        if(!budget.Start(node,started,prefs.Quiet)){Note(Outcome.Busy);return;}
        Note(Outcome.Waiting);
        var outcome=Outcome.Cancelled;
        try{
            // Parallel browser sockets often finish just after the two short ones.
            // Let them invalidate the pair before spending the recovery budget.
            await Task.Delay(1300,stop);
            if(!Current())return;
            var result=await MediaRecovery.Compare(id,profile=>Current()?TestMediaRoute(adapter,node,profile,id,stop,ticket):
                Task.FromResult(new MediaRecovery.Result(profile,new(-1),false)),stop,true,r=>{
                    primary=!r.Confirmed||r.Profile!=id?Outcome.Unverified:r.Reply.Ok?Outcome.Ok:
                        r.Reply.Error.StartsWith("HTTP ",StringComparison.Ordinal)?Outcome.Http:Outcome.Failed;
                },signals.Offset(node));
            if(!Current())return;
            if(primary is Outcome.Ok or Outcome.Failed)signals.Advance(node,ticket);
            if(result==null){
                outcome=primary==Outcome.Unverified?Outcome.Unverified:primary==Outcome.Ok?Outcome.Ok:Outcome.Failed;
                return;
            }
            if(!mediaChoice.TryTrial(node,id,result,ticket,Ranking.Now))return;
            Apply();
            selected=result.Profile;outcome=Outcome.Backup;
            Event(Ui.L($"YouTube · две короткие передачи. На новых соединениях временно проверим профиль {selected+1}.",
                       $"YouTube · two short transfers. Trying profile {selected+1} on new connections."));
            next=default;
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        catch(Exception e){
            outcome=Outcome.Failed;
            if(!stop.IsCancellationRequested)Log.Add(ActionKind.Fault,Area.YouTube,SupportLog.Error(e));
        }
        finally{budget.End(node);Note(outcome);}
    }
}
