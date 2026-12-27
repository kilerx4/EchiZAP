using System;
using System.Collections.Generic;

namespace EchiZAP;

// Engine callbacks run off the UI thread. Keep only the receipt time and
// profile numbers. Voice, screen sharing and call identifiers never go to disk.
internal sealed partial class Voice {
    readonly record struct Receipt(DateTime At,int Primary,int Actual);
    readonly Queue<Receipt> receipts=new();
    sealed partial class DiscoveryWindow {
        internal DateTime Started,Finished;
        internal bool Ambiguous,StrictStart,StrictEnd;
        internal int Tried,Rejected;
        int? currentEndpoint,failedEndpoint;
        DateTime failedAt;
        internal void Endpoint(int key,DateTime t){
            if(Started!=default&&Finished==default&&!Ambiguous&&(t-Started).TotalSeconds is >=0 and <2)
                currentEndpoint=key;
        }
        internal void ForgetFailures(){
            failedEndpoint=null;failedAt=default;Rejected=0;
        }
        internal void RememberFailure(){
            if(Finished==failedAt)return;
            // Keep only a short-lived, process-local endpoint hash. A different
            // server, a success or a gap starts a fresh set of eligible plans.
            bool same=currentEndpoint!=null&&currentEndpoint==failedEndpoint&&
                (Started-failedAt).TotalSeconds is >=0 and <35;
            Rejected=same?Rejected|Tried:Tried;
            if(Rejected==0x1ff)Rejected=Tried;
            failedEndpoint=currentEndpoint;
            failedAt=Finished;
        }
        internal Receipt? Last;
        internal void End(DateTime t){
            if(Started!=default&&Finished==default&&Started<=t)Finished=t;
        }
        internal void Clear(){
            Started=Finished=default;Ambiguous=StrictStart=StrictEnd=false;Tried=0;Last=null;currentEndpoint=null;
            ClearAttempt();
        }
    }
    readonly DiscoveryWindow call=new(),stream=new();
    DateTime sessionStart;

    internal void RecordDiscovery(DateTime at,int primary,int actual){
        if(primary is <1 or >9||actual is <1 or >9)return;
        lock(receipts){
            if(at<sessionStart)return;
            while(receipts.Count>=32)receipts.Dequeue();
            receipts.Enqueue(new(at,primary,actual));
        }
    }
    internal void ResetDiscovery(DateTime? at=null){
        lock(receipts){sessionStart=at??DateTime.Now;receipts.Clear();}
        call.Clear();stream.Clear();
        call.ForgetFailures();stream.ForgetFailures();
        callState.Reset();streamState.Reset();
        discoveryStart=streamEpoch=streamFailed=routeFailed=nativeAttempt=nativeOverlapUntil=default;
        connected=ended=trying=switched=unconfirmed=launching=gateFail=default;
        Live=Issue=VoiceBad=CanSwitch=Stall=Silent=expired=false;
        echoes=wsErrors=0;
        activeStream=false;
        retiredSocket=retiredAt=lastEcho=default;
        ClearAudio();
        Status=Ui.L("Вне звонка","No active call");
    }
    const int EarlyMs=150,LateMs=200;
    static void CheckOverlap(DiscoveryWindow a,DiscoveryWindow b){
        if(a.Started==default||b.Started==default)return;
        if(a.Started>b.Started)(a,b)=(b,a);
        if(a.Finished!=default&&a.Finished<b.Started){
            // A receipt in a short gap could be a late callback for A or an
            // early callback for B. Neither window owns it. Retain the cut even
            // when the later connection starts over before the next poll.
            if((b.Started-a.Finished).TotalMilliseconds<=EarlyMs+LateMs){
                a.StrictEnd=b.StrictStart=true;
                if(a.Last?.At>a.Finished)a.Last=null;
                if(b.Last?.At<b.Started)b.Last=null;
            }
            return;
        }
        if((b.Started-a.Started).TotalSeconds>15)return;
        a.Ambiguous=b.Ambiguous=true;
        a.Last=b.Last=null;
    }
    static void BeginDiscovery(DiscoveryWindow window,DateTime t,DiscoveryWindow other){
        bool unfinished=window.Started!=default&&window.Finished==default&&
            (t-window.Started).TotalSeconds is >=0 and <=15;
        var previous=window.Finished;
        window.Clear();
        window.Ambiguous=unfinished||previous==t;
        window.StrictStart=previous!=default&&(t-previous).TotalMilliseconds<=EarlyMs+LateMs;
        window.Started=t;
        if(other.Started<=t)CheckOverlap(window,other);
    }
    bool ResolveDiscovery(DiscoveryWindow window,DiscoveryWindow other){
        // A second log may report an earlier START after the first one's END.
        CheckOverlap(window,other);
        if(window.Ambiguous||window.Started==default||window.Finished==default||
            (window.Finished-window.Started).TotalSeconds is <0 or >15)return false;
        // Timestamps from Discord and the engine arrive independently. Never
        // extend the dispatch grace period into an adjacent connection.
        var lower=window.StrictStart?window.Started:window.Started.AddMilliseconds(-EarlyMs);
        var upper=window.StrictEnd?window.Finished:window.Finished.AddMilliseconds(LateMs);
        window.Last=null;
        window.Tried=0;
        window.ClearMatches();
        lock(receipts){
            foreach(var r in receipts){
                if(r.At<lower||r.At>upper)continue;
                if(window.Last is {} prior&&r.Primary!=prior.Primary){
                    window.Ambiguous=true;
                    window.Last=null;
                    return false;
                }
                window.Tried|=1<<(r.Actual-1);
                window.Match(r);
                if(window.Last==null||r.At>=window.Last.Value.At)window.Last=r;
            }
        }
        return window.Last!=null;
    }
    bool ConfirmedCall=>Live&&!call.Ambiguous&&!call.Conflict&&call.Finished!=default&&(connected-call.Finished).TotalMilliseconds is >=0 and <=100;
    internal int? ConnectedProfile=>ConfirmedCall?call.Last?.Actual-1:null;
    internal int? ConnectedBase=>ConfirmedCall?call.Last?.Primary-1:null;
    internal int FailedMask=>call.Rejected;
    internal bool Applied(int selected){
        if(!ResolveDiscovery(call,stream)||call.Last is not {} last||
           !Applied(last.At,last.Primary,selected))return false;
        call.RememberFailure();
        return true;
    }
    internal static int NextUntested(int selected,int mask){
        for(int i=1;i<9;i++){
            int candidate=(selected+i)%9;
            if((mask&(1<<candidate))==0)return candidate;
        }
        return (selected+1)%9;
    }
}
