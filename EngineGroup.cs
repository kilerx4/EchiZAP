using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace EchiZAP;

// WinDivert limits a filter's instruction count. Keep exact IPs and split
// them into independent filters rather than rounding up to entire subnets.
// A YouTube refresh does not restart an unchanged voice / Telegram worker.
internal sealed class EngineGroup : IDisposable {
    internal const int BatchSize=160;
    internal const int ExtraSlot=6;
    internal sealed record Plan(int Slot,string Args);
    readonly Dictionary<int,Engine> group=new();
    internal event Action<int,int>? VoiceDiscovery;
    internal event Action<int,bool,string,IPAddress?,int>? BrowserMedia;
    int expected,epoch;
    bool closed;
    internal bool Alive=>expected>0&&group.Count==expected&&group.Values.All(w=>w.Alive);
    internal bool Partial=>!Alive&&group.Values.Any(w=>w.Alive);
    internal int Pid=>group.TryGetValue(0,out var core)?core.Pid:group.Values.FirstOrDefault(e=>e.Alive)?.Pid??0;
    internal bool Serving(int service)=>service==1?
        group.Any(p=>p.Key is >0 and <ExtraSlot&&p.Value.Alive):
        group.TryGetValue(0,out var core)&&core.Alive;
    internal static Plan[] Plans(int[] selected,int adapter,string video,IPAddress[]? passive=null,IPAddress[]? discord=null){
        if(adapter<=0)return [];
        var plans=new List<Plan>();
        if(selected[0]>=0||selected[2]>=0)
            plans.Add(new(0,Engine.Build([selected[0],-1,selected[2]],adapter)));
        if(selected[0]>=0&&discord is {Length:>0}){
            // Expiring CDN addresses must never restart voice discovery.
            int[] only=[selected[0],-1,-1];
            var raw=CaptureScope.Filter(only,adapter);
            var args=Engine.Build(only,adapter).Replace(raw,CaptureScope.ExtraDiscord(adapter,discord));
            var https=args.Split(" --new ").Where(a=>!a.Contains("discord_ip_discovery",StringComparison.Ordinal));
            plans.Add(new(ExtraSlot,"--wf-priority=-6 "+string.Join(" --new ",https)));
        }
        if(selected[1]>=0&&video!="false"){
            var terms=video.Trim('(',')').Split(" or ");
            if(terms.Length>CaptureScope.Limit||terms.Any(t=>!t.StartsWith("remoteAddr==",StringComparison.Ordinal)||
                !IPAddress.TryParse(t[12..],out var ip)||ip.ToString()!=t[12..]))throw new ArgumentException();
            var unique=terms.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var extra=passive?.Distinct().Where(ip=>unique.Contains("remoteAddr=="+ip))
                .OrderBy(x=>x.ToString(),StringComparer.Ordinal).ToArray()??[];
            if(extra.Length!=(passive?.Length??0))throw new ArgumentException();
            var observed=extra.Select(ip=>"remoteAddr=="+ip).ToArray();
            void Add(int slot,string[] part,IPAddress[]? isolated){
                var scope="("+string.Join(" or ",part)+")";
                var args=Engine.Build([-1,selected[1],-1],adapter,scope,isolated);
                plans.Add(new(slot,FormattableString.Invariant($"--wf-priority={-slot} ")+args));
            }
            int index=0;
            foreach(var part in unique.Except(observed).Chunk(BatchSize))Add(++index,part,null);
            // Adding a Yandex-only address need not move any existing DNS
            // entry into another worker, or restart their flow tracking.
            if(extra.Length>0)Add(1+(CaptureScope.Limit+BatchSize-1)/BatchSize,observed,extra);
        }
        // Keep DNS discovery available when YouTube is the only service
        // and the initial resolution yielded no addresses.
        if(plans.Count==0&&selected[1]>=0)plans.Add(new(1,Engine.Build([-1,selected[1],-1],adapter)));
        return plans.ToArray();
    }
    bool Owns(int pid)=>group.Values.Any(w=>w.Pid==pid);
    internal async Task Switch(Plan[] plans,Func<bool>? permitted=null){
        if(closed)return;
        int ticket=++epoch;
        bool Current()=>!closed&&ticket==epoch&&(permitted==null||permitted());
        if(!Current())return;
        if(expected==0&&plans.Length>0)Engine.ResetDiagnostics();
        expected=plans.Length;
        var keep=plans.Select(p=>p.Slot).ToHashSet();
        foreach(var old in group.Keys.Where(k=>!keep.Contains(k)).ToArray()){
            Remove(old);
        }
        Exception? failure=null;
        foreach(var plan in plans){
            if(!Current())return;
            try{
                if(!group.TryGetValue(plan.Slot,out var e)){
                    group[plan.Slot]=e=new Engine();
                    e.VoiceDiscovery+=(a,b)=>VoiceDiscovery?.Invoke(a,b);
                    e.BrowserMedia+=(a,b,c,d,p)=>BrowserMedia?.Invoke(a,b,c,d,p);
                }
                await e.Switch(plan.Args,Current,Owns);
            }catch(Exception ex){
                if(!Current())return;
                // Never retain an old filter after its DNS entry expired.
                // Keep unrelated services alive and retry the failed slot.
                Remove(plan.Slot);
                failure??=ex;
            }
        }
        if(Current()&&failure!=null&&(!Partial||permitted==null))throw failure;
    }
    void Remove(int slot){
        if(!group.Remove(slot,out var engine))return;
        try{engine.Dispose();}catch{ /* Always close the other job handles. */ }
    }
    internal void Stop(){
        epoch++;expected=0;
        foreach(var slot in group.Keys.ToArray())Remove(slot);
    }
    public void Dispose(){closed=true;Stop();}
}
