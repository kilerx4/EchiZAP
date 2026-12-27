using System;
using System.Threading.Tasks;
using System.Net;
using System.Linq;

namespace EchiZAP;

// Keep one writer for the address filter while other service probes are in
// flight. The caller owns the UI context and the whole service check batch.
// No fire-and-forget timer can publish a result after the VPN pause or a stop.
internal static class VideoPolling {
    internal static (Report?[] Results,bool RetryVideo) Complete(Report?[] results,bool retry){
        // Never attribute the old media measurement to a newly discovered host.
        if(retry)results[1]=null;
        return (results,retry);
    }

    internal static async Task<T> During<T>(Task<T> checks,Func<bool> active,Func<Task> wake,
            Func<Task<VideoEndpoints.Snapshot?>> read,Func<VideoEndpoints.Snapshot,Task> publish){
        try{
            while(!checks.IsCompleted&&active()){
                await Task.WhenAny(checks,wake());
                if(checks.IsCompleted||!active())break;
                var snapshot=await read();
                if(checks.IsCompleted||snapshot==null||!active())break;
                await publish(snapshot);
            }
        }catch{
            // The checks still own sockets. Observe their completion before
            // the caller starts a second batch or disposes the engine.
            try{await checks;}catch{}
            throw;
        }
        return await checks;
    }
}

public partial class Shell {
    IPAddress[] yandexOnly=[],appliedOnly=[];
    bool NeedsVideoSwitch=>videoScope!=appliedVideo||!yandexOnly.SequenceEqual(appliedOnly);
    void ScopeApplied(){appliedVideo=videoScope;appliedOnly=yandexOnly;appliedDiscord=discordScope;}
    bool TargetChanged(VideoEndpoints.Snapshot snapshot)=>wire?.Video!=snapshot.Target||
        snapshot.Target is {} node&&mediaChoice.BrowserOnly(node)!=snapshot.BrowserPairs.Contains(node);
    bool UpdateVideoScope(VideoEndpoints.Snapshot snapshot,bool initializing){
        if(wire==null)return false;
        nextVideo=snapshot.Due??DateTime.UtcNow.AddSeconds(preview?60:4);
        bool Keep(VideoNode n)=>endpoints.Verified(n.Host,n.Address)!=null&&
            mediaChoice.BrowserOnly(n)==snapshot.BrowserPairs.Contains(n);
        bool moved=TargetChanged(snapshot);
        bool pruned=mediaChoice.Prune(Keep);
        signals.Prune(Keep);
        rechecks.Prune(Keep);
        mediaChoice.Restrict(snapshot.BrowserPairs);
        mediaChoice.Focus(snapshot.Target);
        videoScope=snapshot.Scope;yandexOnly=snapshot.YandexOnly;
        bool changed=NeedsVideoSwitch||pruned;
        if(moved){
            if(snapshot.Target!=null&&!initializing)
                Event(Ui.L("YouTube · найден видеосервер. Проверяем соединение.",
                           "YouTube · found a video server. Checking connection."));
            wire=wire with{Video=snapshot.Target};
            changed=true;
            cards[1].Clear();fails[1]=0;next=nextRace=default;
        }
        if(videoScope=="false"&&(changed||initializing))
            Event(Ui.L("YouTube · нет подтверждённых адресов DNS, повторим проверку","YouTube · no verified DNS addresses, retrying"),Card.Amber);
        return changed;
    }

    async Task<(Report?[] Results,bool RetryVideo)> CheckServices(Task<Report?[]> checks,Wire route,int epoch){
        var source=endpoints;
        bool retry=false;
        bool Active()=>!preview&&running&&!shutting&&!pending&&!VpnHold&&epoch==generation&&
            route.SameLink(wire)&&source==endpoints&&cards[1].Rule.Effective>=0;
        async Task<VideoEndpoints.Snapshot?> Read(){
            if(!engine.Alive)return null;
            var sameNetwork=await Task.Run(()=>{
                var current=Wire.Detect();
                return current!=null&&route.SameLink(current)&&Catalog.Network(current)==network;
            });
            if(!Active())return null;
            if(!sameNetwork){refreshRequested=true;pending=true;return null;}
            var snapshot=await source.Refresh(true,false);
            if(Active()&&checks.IsCompleted){retry|=TargetChanged(snapshot);nextVideo=default;}
            return snapshot;
        }
        async Task Publish(VideoEndpoints.Snapshot snapshot){
            if(!engine.Alive)return;
            retry|=TargetChanged(snapshot);
            if(UpdateVideoScope(snapshot,false)){
                Paint();Apply();
                if(NeedsVideoSwitch){
                    await engine.Switch(EngineGroup.Plans(Modes(),route.Index,videoScope,yandexOnly,discordScope),Active);
                    if(Active()&&engine.Alive)ScopeApplied();
                }
            }
            if(Active())PrimeDiscovered();
        }
        var results=await VideoPolling.During(checks,Active,WaitForVideo,Read,Publish);
        return VideoPolling.Complete(results,retry);
    }
}
