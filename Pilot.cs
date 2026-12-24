using System;
using System.IO;
using System.Windows;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
namespace EchiZAP;
public partial class Shell{
    internal Journal book=new();
    internal int sessionVoice, generation;
    readonly int[] fails=new int[2];
    internal Inspector? inspector;
    internal string network="", raceText=Ui.L("Подготовка профилей","Preparing profiles"),rateText="",mediaText=Ui.L("Нет активной передачи","No active transfer"),journalFile="";
    internal int Selected(int service)=>cards[service].Rule.Effective;
    internal string Quality=>voice.Quality;
    internal int Module=>engine.Pid;
    internal string YtLabel=>rateText==""?Ui.L("YouTube и Googlevideo · по домену","YouTube & Googlevideo · by domain"):rateText;
    internal string TgMedia=>mediaText+(tg==null?"":Ui.L($"   ·   Резерв использован {tg.Hits} раз",$"   ·   Warm connections used {tg.Hits} times"));
    internal int TelegramPriority(int group)=>tg?.Preferred(dc[group-3])??-1;
    internal string WireLabel=>wire?.Name??Ui.L("Нет сети","No network");
    // Page-only results must not teach the persistent media ranking.
    Ranking pageOnly=new();
    Ranking VideoRanking=>wire?.Video==null?pageOnly:book.Sets[1];
    bool scouting;
    DateTime nextRace,nextTg,voiceStarted,voiceFreeze;
    long mediaLast,rateAt;
    int mediaTest,voicePicked;
    static readonly short[] dc={2,4,-2,-4};
    internal void Details(object sender,RoutedEventArgs e){
        if(inspector==null){
            inspector=new Inspector(this);inspector.Owner=this;inspector.Closed+=(_,_)=>inspector=null;
        }
        inspector.Show();inspector.Activate();
    }
    void LoadNetwork(Wire w){
        Backup();generation++;CancelDownloads();network=Catalog.Network(w);
        journalFile=preview?"":Path.Combine(folder,"network-"+network+".json");
        book=Journal.Read(Path.Combine(folder,"network-"+network+".json"));
        Array.Clear(fails);
        for(int i=0;i<2;i++)cards[i].Rule.Profile=book.Sets[i].Winner;
        sessionVoice=voicePicked=book.VoiceIndex;
        pageOnly=new();nextRace=nextTg=DateTime.MinValue;mediaTest=0;voiceStarted=default;
        rateText="";mediaLast=0;rateAt=Environment.TickCount64;
        raceText=Ui.L("Новая проверка сети   ·   ","Network check   ·   ")+w.Name;
        Apply();
    }
    void Backup(){
        try{if(!preview)book.Save(journalFile);}catch{Event(Ui.L("Не удалось записать статистику","Could not save statistics"),Card.Amber);}
    }
    void Apply(){
        if(!ready||!running||VpnHold)return;
        Engine.SetRules(Modes(),book.VoiceIndex,cards[1].Rule.Mode==0 && book.Sets[1].Stats(27,Ranking.Now) is not {Streak:>=2,Age:<900});
    }
    internal void SetVoice(int choice){
        book.LockedVoice=choice;
        if(choice>=0)book.VoiceIndex=choice;
        if(!voice.Live)sessionVoice=book.VoiceIndex;
        Apply();Backup();Event("Discord  ·  UDP "+(book.VoiceIndex+1)+Ui.L(" для следующего входа."," on next call."));
    }
    readonly object discoveryGate=new();
    (DateTime Time,int Profile) discoveryReceipt;
    VoiceTrace? observer;
    DateTime watching;
    void FinishDiscovery(bool success,int echoes,DateTime t){
        if(watching==default||t<watching||(t-watching).TotalSeconds>10)return;
        var c=observer?.Counts??(0,0,0);
        Log.Add(ActionKind.VoiceResult,Area.Voice,success?Outcome.Connected:Outcome.NoReply,
            0,echoes,c.Item1,c.Item2,c.Item3,(int)(t-watching).TotalMilliseconds);
        StopTrace();
    }
    void StopTrace(){
        watching=default;
        var trace=observer;observer=null;
        if(trace==null)return;
        trace.Dispose();
        var c=trace.Counts;
        Log.Add(ActionKind.VoicePackets,Area.Voice,c.Replies>0?Outcome.Receiving:
            c.Sent>0?Outcome.NoReply:Outcome.Unverified,0,c.Sent,c.Marked,c.Replies);
    }
    void WatchDiscovery(System.Net.IPEndPoint ep,DateTime at){
        if((DateTime.Now-at).TotalSeconds is <0 or >2 ||preview||!ready||!running||VpnHold||shutting||
           !engine.Alive||wire==null||cards[0].Rule.Effective<0)return;
        StopTrace();
        watching=at;
        try{observer=new VoiceTrace(ep.Address,ep.Port,wire.Index,Engine.Root);}
        catch{Log.Add(ActionKind.VoicePackets,Area.Voice,Outcome.Failed);}
    }
    void PollVoice(){
        if(observer!=null&&(!running||VpnHold||shutting||!engine.Alive||cards[0].Rule.Effective<0||observer.Expired))StopTrace();
        if(preview||!ready||!running||VpnHold||shutting||pending||!engine.Alive||cards[0].Rule.Effective<0)return;
        voice.Read();
        (DateTime Time,int Profile) receipt;
        lock(discoveryGate)receipt=discoveryReceipt;
        // Only change discovery for new connections. Leave live audio and its ranking alone.
        if(book.LockedVoice<0 && voice.TakeStreamRetry(receipt.Time,receipt.Profile,book.VoiceIndex)){
            int previous=book.VoiceIndex;
            book.VoiceIndex=(previous+1)%9;
            try{Apply();}catch{book.VoiceIndex=previous;throw;}
            Log.Add(ActionKind.Switch,Area.Voice,Outcome.Backup,book.VoiceIndex+1,previous+1);
            Event(Ui.L("Discord · повтор трансляции через UDP ","Discord · next stream attempt via UDP ")+(book.VoiceIndex+1),Card.Amber);
            Paint();
            return;
        }
        if(!voice.RetryRoute)return;
        if(!voice.Applied(receipt.Time,receipt.Profile,book.VoiceIndex)){
            voice.Unconfirmed();
            Log.Add(ActionKind.VoiceDiscovery,Area.Voice,Outcome.Unverified,book.VoiceIndex+1);
            Event(Ui.L("Discord · нет подтверждения UDP от движка. Замер исключён из рейтинга.",
                "Discord · no UDP confirmation from the engine. Result excluded from rankings."),Card.Amber);
            Paint();
            return;
        }
        if(book.LockedVoice>=0)return;
        try{UpdateCall();Backup();Paint();}
        catch(Exception e){Problem(e);}
    }
    void UpdateCall(){
        if(voiceStarted!=voice.Connected){
            voiceStarted=voice.Connected;
            sessionVoice=voicePicked=book.VoiceIndex;
        }
        if(!voice.Live)sessionVoice=voicePicked=book.VoiceIndex;
        if(!voice.Fresh&&!(voice.VoiceBad&&voice.CanSwitch))return;
        var table=book.Sets[2];
        if(voice.Heard||voice.VoiceBad){
            table.Add(voicePicked,voice.VoiceBad?-1:voice.Rtt,true);
            if(!voice.VoiceBad && book.LockedVoice<0 && book.VoiceIndex==voicePicked)table.Winner=voicePicked;
        }
        if(book.LockedVoice>=0||!voice.VoiceBad||!voice.CanSwitch||(!voice.RetryRoute&&DateTime.Now<voiceFreeze)||book.VoiceIndex!=voicePicked)return;
        var best=table.Table(9).FirstOrDefault(x=>x.Id!=voicePicked&&x.Wins>=2&&x.Last>=0);
        int target=best?.Id??Enumerable.Range(1,8).Select(n=>(voicePicked+n)%9).OrderBy(n=>table.Stats(n,Ranking.Now).Count).First();
        bool failedRoute=voice.RetryRoute;
        book.VoiceIndex=target;
        try{Apply();}catch{book.VoiceIndex=voicePicked;throw;}
        voice.Switched();voiceFreeze=DateTime.Now.AddMinutes(2);
        if(failedRoute)sessionVoice=target;
        string msg=failedRoute?Ui.L($"Discord · нет маршрута RTC. Следующая попытка — UDP {target+1}.",$"Discord · no RTC route. Next attempt uses UDP {target+1}."):Ui.L("Голос  ·  UDP ","Voice  ·  UDP ")+(target+1)+Ui.L(" для следующего подключения. Текущий звонок сохранён."," on next connection. The current call is preserved.");
        Log.Add(ActionKind.Switch,Area.Voice,Outcome.Backup,target+1,voicePicked+1);
        book.Record(msg);Event(msg,Card.Amber);Notify(msg);
    }
    void UpdateRates(){
        long seen=System.Threading.Interlocked.Read(ref Engine.VideoAt);
        rateText=seen>0&&Environment.TickCount64-seen<30000?
            Ui.L("Googlevideo  ·  новое подключение","Googlevideo  ·  new connection"):"";
        if(tg==null){mediaText=Ui.L("Локальный прокси выключен","Local proxy off");return;}
        long now=Environment.TickCount64;
        long bytes=System.Threading.Interlocked.Read(ref tg.MediaBytes);
        if(now-rateAt>=1500){
            double mbps=Math.Max(0,bytes-mediaLast)*.008/Math.Max(1,now-rateAt);
            mediaText=Ui.L($"Медиа Telegram  ·  {bytes/1048576d:F2} МБ   /   {mbps:F2} Мбит/с",$"Telegram media  ·  {bytes/1048576d:F2} MB   /   {mbps:F2} Mbps");
            rateAt=now;mediaLast=bytes;
        }
    }
    bool Choose(int i,bool emergency=false){
        var c=cards[i];var r=c.Rule;
        if(r.Mode!=0 || c.Last==null)return false;
        // A faster redirector says nothing about the path used for actual video.
        if(i==1&&wire?.Video==null&&fails[i]<3)return false;
        int old=r.Profile;
        var ranking=i==1?VideoRanking:book.Sets[i];
        if(i==0&&voice.Fresh&&!emergency&&fails[i]<3&&ranking.DiscordStats(old,Ranking.Now).Streak<2)return false;
        int target=i==0?ranking.SelectDiscord(old,emergency||fails[i]>=3,Ranking.Now):ranking.Select(old,emergency||fails[i]>=3);
        if(target==old)return false;
        bool fallback=emergency||fails[i]>=3||(i==0?ranking.DiscordStats(old,Ranking.Now).Streak>0:ranking.Stats(old,Ranking.Now).Streak>=3);
        r.Profile=target;fails[i]=0;
        try{Apply();}catch{r.Profile=ranking.Winner=old;throw;}
        Log.Add(ActionKind.Switch,(Area)(i+1),fallback?Outcome.Backup:Outcome.Faster,target+1,old+1);
        string reason=fallback?Ui.L("резерв","backup"):Ui.L("выше рейтинг","higher ranking");
        string text=Ui.L($"{c.Name}  ·  {old+1:00} → {target+1:00}  ·  {reason}, новые соединения",$"{c.Name}  ·  {old+1:00} → {target+1:00}  ·  {reason}, new connections");
        book.Record(text);Event(text,Card.Green);Notify(text);Save();c.Clear();next=DateTime.Now.AddSeconds(3);
        return true;
    }
    internal void Boost(){nextRace=nextTg=default;Request();}
    async void Scout(){
        if(VpnHold||dcLaunching||scouting||wire==null||pending||shutting||!running||!engine.Alive||DateTime.Now<nextRace)return;
        scouting=true;
        var gen=generation;var w=wire;
        try{
            async Task<(int s,int id,Report report)?> Check(int s){
                var rule=cards[s].Rule;
                if(rule.Mode!=0)return null;
                if(s==0){
                    if(DateTime.UtcNow<nextDiscordSpare||DateTime.UtcNow<discordBackoff||voice.Fresh&&cards[0].Healthy)return null;
                    int candidate=book.Sets[0].NextDiscord(rule.Profile,Ranking.Now);
                    var full=await FullDownload(w,candidate,true);
                    return full==null?null:(s,candidate,full);
                }
                int id=VideoRanking.Candidate(rule.Profile);
                return (s,id,await Probes.Matched(s,w,id,false));
            }
            var tests=new[]{Check(0),Check(1)};
            bool tryTg=tg!=null&&cards[2].Rule.Mode==0&&DateTime.Now>=nextTg;
            Task? also=tryTg?CheckTg(tg!,gen):null;
            var res=await Task.WhenAll(tests);
            if(also!=null)await also;
            if(gen!=generation||shutting||!running)return;
            bool rateLimit=false;
            foreach(var item in res){
                if(!item.HasValue)continue;
                var (s,id,r)=item.Value;
                if(s==1&&w.Video!=wire?.Video)continue;
                Log.Probe(s,id+1,r,true);
                if(r.RateLimited){rateLimit=true;continue;}
                var b=book.Sets[s];
                if(s==0)b.RecordDiscord(id,r,false);else VideoRanking.Add(id,r.Verified?r.Ms:-2,false);
                if(!busy && !dcLaunching && !pending && cards[s].Rule.Mode==0)Choose(s);
            }
            var counts=new[]{book.Sets[0].ConfirmedCount,book.Sets[1].ConfirmedCount};
            bool exploring=cards[1].Rule.Mode==0 && VideoRanking.ConfirmedCount<32 && VideoRanking.Samples.Select(x=>x.Id).Distinct().Count()<32;
            raceText=Ui.L($"Проверено   ·   Discord {counts[0]}/32     YouTube {counts[1]}/32     UDP {book.Sets[2].Table(9).Count(r=>r.Count>0)}/9",$"Verified   ·   Discord {counts[0]}/32     YouTube {counts[1]}/32     UDP {book.Sets[2].Table(9).Count(r=>r.Count>0)}/9");
            nextRace=DateTime.Now.AddSeconds(rateLimit?180:(exploring?8:45)*(prefs.Quiet?3:1));
            Backup();Paint();
        }catch(Exception e){
            if(!shutting){Event(Ui.L("Проверка резерва  ·  ","Backup check  ·  ")+e.GetType().Name,Card.Amber);nextRace=DateTime.Now.AddSeconds(45);}
        }finally{scouting=false;}
    }
    async Task CheckTg(TelegramBridge proxy,int gen){
        int round=mediaTest++;
        int path=round%4;
        var tasks=dc.Select((d,i)=>{
            if(path==1&&d>0)return Task.FromResult(-2);
            var series=book.Sets[i+3];
            var candidate=series.Stats(path,Ranking.Now);
            var best=series.Stats(series.Winner,Ranking.Now);
            // Back off repeatedly failing alternatives only while a fresh route is healthy.
            if(path!=series.Winner&&candidate.Streak>=3&&candidate.Age<1800&&
               best is {Last:>=0 and <2500,Age:<900})return Task.FromResult(-2);
            return proxy.TestRoute(d,path);
        }).ToArray();
        var values=await Task.WhenAll(tasks);
        if(gen!=generation||shutting||proxy!=tg)return;
        for(int i=0;i<4;i++){
            if(values[i]==-2)continue;
            var series=book.Sets[i+3];
            Log.Add(ActionKind.Route,Area.Telegram,values[i]<0?Outcome.Failed:values[i]>2500?Outcome.Slow:Outcome.Ok,path+1,dc[i],values[i]);
            series.Add(path,values[i],false);
            int old=series.Winner;
            int id=series.Select(old,series.Stats(old,Ranking.Now).Streak>0);
            if(old!=id){
                Log.Add(ActionKind.Switch,Area.Telegram,Outcome.Auto,id+1,old+1,dc[i]);
                string text=$"Telegram DC{Math.Abs((int)dc[i])}"+(dc[i]<0?Ui.L(" медиа"," media"):"")+"  →  "+Catalog.Routes[id];
                book.Record(text);Event(text);
            }
            if(series.Stats(id,Ranking.Now) is {Last:>=0,Age:<=1800})proxy.Favor(dc[i],id);
        }
        nextTg=DateTime.Now.AddSeconds((round<7?17:110)*(prefs.Quiet?3:1));
    }
}
