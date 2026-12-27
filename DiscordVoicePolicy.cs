using System;
using System.Linq;

namespace EchiZAP;

public partial class Shell {
    bool observingVoice;

    void ResetVoicePolicy(){
        voiceFreeze=voiceStarted=default;
        sessionVoice=voicePicked=book.VoiceIndex;
        observingVoice=false;
        voice.ResetDiscovery();
        StopTrace();
    }
    void PollVoice(){
        if(observer!=null&&(!running||VpnHold||shutting||!engine.Alive||cards[0].Rule.Effective<0||observer.Expired))StopTrace();
        if(preview||!ready||!running||VpnHold||shutting||!engine.Alive||cards[0].Rule.Effective<0){
            if(observingVoice)ResetVoicePolicy();
            return;
        }
        if(pending)return;
        observingVoice=true;
        try{
            bool streamFailure=voice.StreamFailure;
            if(!voice.Read())return;
            // A stream timeout carries no selector for the next socket. Leave
            // those retries to pulse.lua on that flow. A global override would
            // be inherited by a rapid channel change before this timer ticks.
            int current=voice.Live?voice.ConnectedProfile??book.VoiceIndex:book.VoiceIndex;
            if(sessionVoice!=current||streamFailure!=voice.StreamFailure){
                sessionVoice=current;
                Paint();
            }
            bool automatic=book.LockedVoice<0,changed=false;
            int initial=book.VoiceIndex;
            var attempt=voice.TakeAttempt(initial,automatic,observer?.Counts.Replies>0?watching:default);
            if(attempt is {TryBackup:true}){
                // No failure score for a cancelled join. Change only the
                // starting plan used by the next discovery on a fresh socket.
                RotateVoice(initial,true,true);
                changed=true;
            }else if(attempt is {TransportRtt:>0} sample){
                book.Sets[2].Add(sample.Actual-1,sample.TransportRtt,true);
                changed=true;
            }
            if(voice.RetryRoute&&automatic){
                if(!voice.Applied(initial)){
                    voice.Unconfirmed();
                    Log.Add(ActionKind.VoiceDiscovery,Area.Voice,Outcome.Unverified,initial+1);
                    Event(Ui.L("Discord · профиль UDP не подтверждён. Замер исключён из рейтинга.",
                        "Discord · UDP profile unconfirmed. Result excluded from rankings."),Card.Amber);
                    Paint();
                }else{UpdateCall();changed=true;}
            }
            if(attempt is {} a){
                var result=a.End switch {Voice.AttemptEnd.Connected=>Outcome.Connected,
                    Voice.AttemptEnd.NoReply=>Outcome.NoReply,_=>Outcome.Cancelled};
                Log.Add(ActionKind.VoiceAttempt,Area.Voice,result,a.Primary,a.Duration,a.Echoes,a.Receipts,
                    a.Actual,a.Tried,automatic?Outcome.Auto:Outcome.Manual,
                    initial!=book.VoiceIndex?Outcome.Backup:a.TransportRtt>0?Outcome.Connected:
                    a.Primary==initial+1?Outcome.Waiting:Outcome.Unverified);
            }
            if(changed){Backup();Paint();}
        }catch(Exception e){Problem(e);}
    }
    void UpdateCall(){
        if(voiceStarted!=voice.Connected){
            voiceStarted=voice.Connected;
            sessionVoice=voicePicked=voice.ConnectedProfile??book.VoiceIndex;
        }
        if(!voice.Live)sessionVoice=voicePicked=book.VoiceIndex;
        else if(voice.ConnectedProfile is {} actual)sessionVoice=voicePicked=actual;
        if(!voice.Fresh&&!(voice.VoiceBad&&voice.CanSwitch))return;
        // A late attach or overlapping discoveries cannot identify the call
        // profile. Do not teach the ranking or switch based on that sample.
        if(voice.Live&&voice.ConnectedProfile==null)return;
        if(!voice.Live&&(!voice.RetryRoute||!voice.Applied(book.VoiceIndex)))return;
        var table=book.Sets[2];
        if(voice.Heard&&voice.Rtt>0||voice.VoiceBad){
            if(voice.VoiceBad||voice.TakeRtt())table.Add(voicePicked,voice.VoiceBad?-1:voice.Rtt,true);
            if(!voice.VoiceBad&&book.LockedVoice<0&&
               (book.VoiceIndex==voicePicked||book.VoiceIndex==voice.ConnectedBase)){
                table.Winner=voicePicked;
                if(book.VoiceIndex!=voicePicked){
                    int old=book.VoiceIndex;
                    book.VoiceIndex=voicePicked;
                    try{Apply();}catch{book.VoiceIndex=old;throw;}
                    Log.Add(ActionKind.Switch,Area.Voice,Outcome.Connected,voicePicked+1,old+1);
                }
            }
        }
        if(book.LockedVoice>=0||!voice.VoiceBad||!voice.CanSwitch||(!voice.RetryRoute&&DateTime.Now<voiceFreeze)||book.VoiceIndex!=voicePicked)return;
        RotateVoice(voicePicked,voice.RetryRoute);
    }
    internal static int NextVoice(Ranking table,int current,int tried){
        var best=table.Table(9).FirstOrDefault(x=>x.Id!=current&&(tried&(1<<x.Id))==0&&x.Wins>=2&&x.Last>=0);
        return best?.Id??Enumerable.Range(1,8).Select(n=>(current+n)%9)
            .Where(n=>(tried&(1<<n))==0).OrderBy(n=>table.Stats(n,Ranking.Now).Count)
            .FirstOrDefault(Voice.NextUntested(current,tried));
    }
    void RotateVoice(int current,bool failedRoute,bool interrupted=false){
        int target=NextVoice(book.Sets[2],current,failedRoute?voice.FailedMask:0);
        book.VoiceIndex=target;
        try{Apply();}catch{book.VoiceIndex=current;throw;}
        voice.Switched();voiceFreeze=DateTime.Now.AddMinutes(2);
        if(failedRoute)sessionVoice=target;
        string msg=interrupted?Ui.L($"Discord · вход прерван после повторов UDP. Следующая попытка — UDP {target+1}.",
            $"Discord · join cancelled after UDP retries. Next attempt uses UDP {target+1}."):
            failedRoute?Ui.L($"Discord · нет маршрута RTC. Следующая попытка — UDP {target+1}.",$"Discord · no RTC route. Next attempt uses UDP {target+1}."):Ui.L("Голос  ·  UDP ","Voice  ·  UDP ")+(target+1)+Ui.L(" для следующего подключения. Текущий звонок сохранён."," on next connection. The current call is preserved.");
        Log.Add(ActionKind.Switch,Area.Voice,Outcome.Backup,target+1,current+1);
        book.Record(msg);Event(msg,Card.Amber);
        if(!interrupted)Notify(msg);
    }
}
