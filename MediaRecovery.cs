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
    internal static async Task<Result?> Compare(int current,Func<int,Task<Result>> test,CancellationToken cancel){
        if(current is <0 or >31)return null;
        cancel.ThrowIfCancellationRequested();
        var primary=await test(current);
        cancel.ThrowIfCancellationRequested();
        if(!primary.Confirmed||primary.Profile!=current||primary.Reply.Ok||
            primary.Reply.Error.StartsWith("HTTP ",StringComparison.Ordinal))return null;
        var candidates=new[]{13,27,0}.Where(i=>i!=current).Take(2).ToArray();
        var replies=await Task.WhenAll(candidates.Select(test));
        cancel.ThrowIfCancellationRequested();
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

public partial class Shell {
    readonly MediaWarmup learned=new();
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
                MediaRecovery.Probe(adapter,node,id,cancel,1350):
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
    long nextMediaRecovery;
    bool findingMedia;
    async Task RecheckMedia(VideoNode node,int id,Wire adapter,VideoEndpoints source,CancellationToken stop){
        bool Current()=>!stop.IsCancellationRequested&&!pending&&running&&!shutting&&!VpnHold&&engine.Alive&&
            cards[1].Rule.Mode==0&&source==endpoints&&adapter.SameLink(wire)&&source.Verified(node.Host,node.Address)==node&&
            signals.Status(node,Environment.TickCount64)==-2&&mediaChoice.CanRecheck(node,id,Ranking.Now);
        long now=Environment.TickCount64;
        if(findingMedia||now<nextMediaRecovery||!Current())return;
        findingMedia=true;
        nextMediaRecovery=now+(prefs.Quiet?120000:45000);
        try{
            var result=await MediaRecovery.Compare(id,profile=>Current()?MediaRecovery.Probe(adapter,node,profile,stop):
                Task.FromResult(new MediaRecovery.Result(profile,new(-1),false)),stop);
            if(result==null||!Current())return;
            var checkedServer=new Report(new(-1),result.Reply,"","",result.Confirmed){MediaChecked=true};
            if(!mediaChoice.Record(node,result.Profile,checkedServer,Ranking.Now))return;
            Apply();
            Log.Add(ActionKind.Switch,Area.YouTube,Outcome.Backup,result.Profile+1,id+1);
            Event(Ui.L($"YouTube · видеосервер ответил через профиль {result.Profile+1}. Применим при следующем подключении.",
                       $"YouTube · media server responded with profile {result.Profile+1}. Applies to new connections."));
            next=default;
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        catch(Exception e){if(!stop.IsCancellationRequested)Log.Add(ActionKind.Fault,Area.YouTube,SupportLog.Error(e));}
        finally{findingMedia=false;}
    }
}
