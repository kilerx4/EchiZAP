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
            voice.Read();
            // A stream timeout carries no selector for the next socket. Leave
            // those retries to pulse.lua on that flow. A global override would
            // be inherited by a rapid channel change before this timer ticks.
            int current=voice.Live?voice.ConnectedProfile??book.VoiceIndex:book.VoiceIndex;
            if(sessionVoice!=current||streamFailure!=voice.StreamFailure){
                sessionVoice=current;
                Paint();
            }
            if(!voice.RetryRoute||book.LockedVoice>=0)return;
            if(!voice.Applied(book.VoiceIndex)){
                voice.Unconfirmed();
                Log.Add(ActionKind.VoiceDiscovery,Area.Voice,Outcome.Unverified,book.VoiceIndex+1);
                Event(Ui.L("Discord · профиль UDP не подтверждён. Замер исключён из рейтинга.",
                    "Discord · UDP profile unconfirmed. Result excluded from rankings."),Card.Amber);
                Paint();
                return;
            }
            UpdateCall();Backup();Paint();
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
            table.Add(voicePicked,voice.VoiceBad?-1:voice.Rtt,true);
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
        bool failedRoute=voice.RetryRoute;
        int tried=failedRoute?voice.FailedMask:0;
        var best=table.Table(9).FirstOrDefault(x=>x.Id!=voicePicked&&(tried&(1<<x.Id))==0&&x.Wins>=2&&x.Last>=0);
        int target=best?.Id??Enumerable.Range(1,8).Select(n=>(voicePicked+n)%9)
            .Where(n=>(tried&(1<<n))==0).OrderBy(n=>table.Stats(n,Ranking.Now).Count)
            .FirstOrDefault(Voice.NextUntested(voicePicked,tried));
        book.VoiceIndex=target;
        try{Apply();}catch{book.VoiceIndex=voicePicked;throw;}
        voice.Switched();voiceFreeze=DateTime.Now.AddMinutes(2);
        if(failedRoute)sessionVoice=target;
        string msg=failedRoute?Ui.L($"Discord · нет маршрута RTC. Следующая попытка — UDP {target+1}.",$"Discord · no RTC route. Next attempt uses UDP {target+1}."):Ui.L("Голос  ·  UDP ","Voice  ·  UDP ")+(target+1)+Ui.L(" для следующего подключения. Текущий звонок сохранён."," on next connection. The current call is preserved.");
        Log.Add(ActionKind.Switch,Area.Voice,Outcome.Backup,target+1,voicePicked+1);
        book.Record(msg);Event(msg,Card.Amber);Notify(msg);
    }
}
