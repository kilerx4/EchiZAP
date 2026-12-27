using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace EchiZAP;

internal sealed partial class Voice{
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"discord","logs");
    sealed class Tail(string file){
        long pos=-1,seen=-1; DateTime created;
        public IEnumerable<string> Lines(){
            string p=Path.Combine(Folder,file); if(!File.Exists(p))yield break;
            using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var birth=File.GetCreationTimeUtc(p);
            long length=f.Length;
            if(length<seen||pos<0||created!=birth){pos=Math.Max(0,length-260000);seen=-1;created=birth;}
            if(length==seen)yield break;
            long start=Math.Max(pos,length-350000);
            f.Position=start;
            var bytes=new byte[length-start];
            f.ReadExactly(bytes);
            // Discord can be in the middle of appending the last line. Leave
            // its bytes for the next poll rather than splitting an RTC event.
            int complete=Array.LastIndexOf(bytes,(byte)'\n')+1;
            seen=length;
            pos=start+complete;
            if(complete==0)yield break;
            using var reader=new StringReader(System.Text.Encoding.UTF8.GetString(bytes,0,complete));
            while(reader.ReadLine() is {} line)yield return line;
        }
    }
    readonly Tail main=new("renderer_js.log"), rtc=new("discord-webrtc_0");
    static readonly Regex rx=new(@"audio ssrc: (\d+), packets received: (\d+), lost: (-?\d+), audio frames normal: (\d+)");
    static readonly Regex send=new(@"packets sent: (\d+).*packets failed to send: (\d+)");
    readonly Dictionary<string,(int pkt,int normal,int lost)> counters=new();
    DateTime connected,stats,lastRx,lastAudio,trying,gateFail,switched,highSince,now;
    int tx,failed,sendAtRx,wsErrors; DateTime sendFailure;
    public bool Live,Stall,Issue,VoiceBad,CanSwitch,Silent;
    DateTime launching,routeFailed,ended,discoveryStart;
    bool expired;
    DateTime unconfirmed;
    internal void Unconfirmed(){unconfirmed=routeFailed;switched=now;Inspect(now);}
    internal bool Applied(DateTime receipt,int reported,int selected)=>
        RetryRoute&&discoveryStart!=default&&discoveryStart<=routeFailed&&
        routeFailed-discoveryStart<=TimeSpan.FromSeconds(15)&&
        receipt>=discoveryStart.AddMilliseconds(-150)&&receipt<=routeFailed.AddMilliseconds(200)&&
        reported==selected+1;
    internal bool NoRoute=>!Live&&routeFailed!=default&&(now-routeFailed).TotalSeconds is >=0 and <12;
    internal bool RetryRoute=>NoRoute&&!activeStream&&!call.AutoBlocked&&!call.Conflict&&!call.Succeeded&&
        routeFailed>switched&&(now-switched).TotalSeconds>=3;
    public bool Launching=>launching!=default&&now>=launching&&(now-launching).TotalMinutes<8;
    public bool LaunchStalled=>Launching&&(now-launching).TotalSeconds>18;
    public string Status=Ui.L("Вне звонка","No active call");
    public int Rtt;
    public DateTime Connected=>connected;
    public double Loss{get;private set;}
    public double Variation{get;private set;}
    int incoming,missing,lossSeries; DateTime lastLoss;
    public bool Fresh=>Live && (now-stats).TotalSeconds<27;
    public bool Heard=>Fresh && (now-lastAudio).TotalSeconds<20;
    public int JitterBuffer{get;private set;}
    public string Quality=>Fresh?Ui.L($"RTT {Rtt} мс   ·   разброс {Variation:F0} мс   ·   потери {Loss:F1}%   ·   буфер {JitterBuffer} мс",$"RTT {Rtt} ms   ·   variation {Variation:F0} ms   ·   loss {Loss:F1}%   ·   buffer {JitterBuffer} ms"):Ui.L("Здесь появятся данные при входе в голосовой канал.","Voice metrics will appear when you join a call.");

    public void Switched(){switched=now;gateFail=default;wsErrors=0;highSince=default;}
    void ClearAudio(){
        lastRx=lastAudio=stats=highSince=sendFailure=lastLoss=transportAt=scoredAt=default;
        Rtt=tx=sendAtRx=failed=JitterBuffer=lossSeries=incoming=missing=0;
        Variation=Loss=0;
        counters.Clear();
    }
    void ExpirePending(DateTime at){
        if(trying==default||(at-trying).TotalSeconds<130)return;
        // A missing terminal event must neither establish a healthy call nor
        // trigger a rotation. A subsequent positive transport sample can recover.
        trying=discoveryStart=default;
        expired=true;
        Live=false;
        call.Clear();
        ClearAudio();
    }
    static DateTime Time(string line)=>line.Length>24 && DateTime.TryParseExact(line.Substring(1,23),"yyyy-MM-dd HH:mm:ss.fff",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var t)?t:default;
    // Both Discord logs report state transitions. A channel can change before
    // the previous connection reports its final event. Keep just the current
    // identity for each lane in memory and never include it in diagnostics.
    sealed class StateCursor {
        string? identity,state;
        DateTime at;
        internal void Reset(){identity=state=null;at=default;}
        internal bool Accept(string line,DateTime t){
            if(t<at)return false;
            const string prefix="RTCConnection(";
            int start=line.IndexOf(prefix,StringComparison.Ordinal);
            int arrow=line.LastIndexOf("=> ",StringComparison.Ordinal);
            if(start<0||arrow<0)return false;
            start+=prefix.Length;
            int end=line.IndexOf(',',start);
            if(end-start is <1 or >128||arrow<=end)return false;
            string id=line[start..end],next=line[(arrow+3)..];
            bool begin=next=="RTC_CONNECTING";
            if(identity!=null&&identity!=id&&!begin)return false;
            if(identity==id&&state==next&&(!begin||(t-at).TotalMilliseconds<100))return false;
            identity=id;state=next;at=t;
            return true;
        }
    }
    readonly StateCursor callState=new(),streamState=new();
    public void ConsumeMain(string line,DateTime t){
        if(t<sessionStart)return;
        if(line.Contains("splashScreenPreload: onStateUpdate")&&line.Contains("\"launching\""))launching=t;
        if(line.Contains("[GatewaySocket]")){
           if(line.Contains("[READY]")||line.Contains("[RESUMED]"))launching=default;
           if(line.Contains("[CONNECTED]")||line.Contains("[RESUMED]")||line.Contains("[READY]")){gateFail=default;wsErrors=0;}
           else if(line.Contains("[WS CLOSED]")||line.Contains("[CONNECT]")){
               if(gateFail==default)gateFail=t; wsErrors++;
           }
        }
        if(line.Contains(", stream)] RTC connection state: ")){ConsumeStream(line,t);return;}
        if(!line.Contains(", default)] RTC connection state:")||!callState.Accept(line,t))return;
        expired=false;
        if(line.EndsWith("=> RTC_CONNECTING")){
            BeginDiscovery(call,t,stream);
            call.Conflict=activeStream;
            discoveryStart=trying=call.Started;
            streamEpoch=t;streamFailed=default;
            ClearAudio();
            Live=false;
            routeFailed=default;
        }
        if(line.EndsWith("=> RTC_CONNECTED")){
            call.End(t);RetireSocket();
            call.ForgetFailures();
            ClearAudio();
            routeFailed=trying=default;Live=true;connected=lastRx=t;
        }else if(line.EndsWith("=> DISCONNECTED")||line.EndsWith("=> RTC_DISCONNECTED")){
            if(!Live&&trying==call.Started&&call.Started!=default&&call.Finished==default&&
               (line.EndsWith("RTC_CONNECTING => RTC_DISCONNECTED")||line.EndsWith("RTC_CONNECTING => DISCONNECTED"))){
                call.Interrupted=true;
            }
            call.End(t);RetireSocket();
            streamEpoch=t;streamFailed=default;
            ended=t;Live=false;trying=default;stats=default;
        }else if(line.EndsWith("=> NO_ROUTE")){
            call.End(t);RetireSocket();
            routeFailed=ended=t;Live=false;trying=stats=default;
        }else if(trying==default)trying=t;
    }
    internal event Action<IPEndPoint,DateTime>? Discovery;
    internal event Action<bool,int,DateTime>? DiscoveryResult;
    DateTime nativeAttempt,nativeOverlapUntil;
    int echoes;
    DateTime streamEpoch,streamFailed;
    void ConsumeStream(string line,DateTime t){
        if(!streamState.Accept(line,t))return;
        if(line.EndsWith("=> RTC_CONNECTING")){
            activeStream=true;
            BeginDiscovery(stream,t,call);
            streamFailed=default;
        }else if(line.EndsWith("RTC_CONNECTING => NO_ROUTE")){
            activeStream=false;
            stream.End(t);
            if(stream.Started!=default&&stream.Started>=streamEpoch)streamFailed=t;
        }else if(line.EndsWith("=> RTC_CONNECTED")){
            activeStream=true;
            stream.End(t);
            streamFailed=default;
        }else if(line.EndsWith("=> RTC_DISCONNECTED")||line.EndsWith("=> DISCONNECTED")){
            activeStream=false;
            stream.End(t);
        }
    }
    internal bool StreamFailure=>Live&&streamFailed!=default&&(now-streamFailed).TotalSeconds is >=0 and <12;
    public void ConsumeRtc(string line,DateTime t){
        if(t<sessionStart)return;
        // Discord can rotate one log before the other, or deliver duplicates.
        if(line.Contains(", stream)] RTC connection state: ")){ConsumeStream(line,t);return;}
        if(line.Contains(", default)] RTC connection state: ")){ConsumeMain(line,t);return;}
        if(line.Contains("udp_socket.cpp:")&&line.Contains("TryConnect: ")){
            if(t<nativeAttempt)return;
            var previous=nativeAttempt;
            nativeAttempt=default;
            var match=Regex.Match(line,@"TryConnect: ([0-9.]{7,15}:[0-9]{4,5}) ");
            if(match.Success&&IPEndPoint.TryParse(match.Groups[1].Value,out var ep)&&
               PublicNode.Public(ep.Address)&&ep.Port is >=19294 and <=19344 or >=50000 and <=50100)
            {
                int key=HashCode.Combine(ep.Address,ep.Port);
                call.Endpoint(key,t);stream.Endpoint(key,t);
                // Native finish lines carry no connection identity. After two
                // simultaneous attempts a finish cannot be tied to the latest
                // socket, even if its timestamp follows the second start.
                // A completed RTC transition can lack a native finish. Its socket is
                // retired only after the two dispatch grace periods have passed.
                bool retired=previous==retiredSocket&&(t-retiredAt).TotalMilliseconds>EarlyMs+LateMs;
                if(previous!=default&&!retired&&(t-previous).TotalSeconds<=10)
                    nativeOverlapUntil=t.AddSeconds(10);
                call.OpenSocket(t,t<nativeOverlapUntil);
                nativeAttempt=t;echoes=0;lastEcho=default;
                Discovery?.Invoke(ep,t);
            }
        }else if(nativeAttempt!=default&&line.Contains("udp_socket.cpp:")&&t>=nativeAttempt){
            if(line.Contains("Sending echo")&&(t-lastEcho).TotalMilliseconds>=350){
                lastEcho=t;echoes++;
                call.Echo(nativeAttempt,t);
            }
            bool success=line.Contains("ConnectionAttemptFinished: succeeded");
            if(success||line.Contains("ConnectionAttemptFinished: failed")){
                if(success&&call.Socket==nativeAttempt)call.Succeeded=true;
                if(t>=nativeOverlapUntil&&(t-nativeAttempt).TotalSeconds<=10)DiscoveryResult?.Invoke(success,echoes,t);
                nativeAttempt=default;
            }else if(line.Contains("Disconnect"))nativeAttempt=default;
        }
        if(!line.Contains("[default]") || t<connected || t<=ended)return;
        ExpirePending(t);
        // A failed discovery still emits outgoing counters and an RTT of -1.
        if(!Live){
            if(trying!=default||!line.Contains("Transport stats")||!Regex.IsMatch(line,@"rtt: [1-9]\d* "))return;
            // Attaching mid-call does not identify which plan established it.
            call.Clear();call.ForgetFailures();
            ClearAudio();
            expired=false;Live=true;connected=lastRx=t;routeFailed=default;
        }
        if(line.Contains("Inbound stats")){
            var m=rx.Match(line);if(!m.Success)return;
            var key=m.Groups[1].Value;
            int p=int.Parse(m.Groups[2].Value),n=int.Parse(m.Groups[4].Value);
            counters.TryGetValue(key,out var old);
            if(p>old.pkt){lastRx=t;sendAtRx=tx;}
            if(n>old.normal)lastAudio=t;
            int lost=int.Parse(m.Groups[3].Value);
            if(p>=old.pkt){incoming+=p-old.pkt;missing+=Math.Max(0,lost-old.lost);}
            counters[key]=(p,n,lost);stats=t;
        }else if(line.Contains("Inbound audio delay stats")){
            var jb=Regex.Match(line,@"jitter buffer: (\d+)");
            if(jb.Success)JitterBuffer=int.Parse(jb.Groups[1].Value);
        }else if(line.Contains("Outbound audio stats")){
            var m=send.Match(line);if(m.Success){
                tx=int.Parse(m.Groups[1].Value);int current=int.Parse(m.Groups[2].Value);
                if(current-failed>5)sendFailure=t;failed=current;stats=t;
            }
        }else if(line.Contains("Transport stats")){
            var m=Regex.Match(line,@"rtt: (\d+)");if(m.Success){
                int ms=int.Parse(m.Groups[1].Value);
                if(Rtt>0)Variation=.7*Variation+.3*Math.Abs(ms-Rtt);
                Rtt=ms;transportAt=t;
                if(incoming+missing>0){
                    Loss=100d*missing/(incoming+missing);
                    lossSeries=Loss>=8&&incoming+missing>=30?lossSeries+1:0;
                    lastLoss=t;incoming=missing=0;
                }
                if(Rtt>=650){if(highSince==default)highSince=t;}else highSince=default;
                stats=t;
            }
        }
    }
    public void Inspect(DateTime at){
        now=at;
        ExpirePending(at);
        if(Live&&call.Finished!=default&&(at-connected).TotalSeconds is >=0 and <15)
            ResolveDiscovery(call,stream);
        bool fresh=(now-stats).TotalSeconds is >=0 and <26;
        bool waiting=trying!=default && (now-trying).TotalSeconds is >35 and <130;
        bool gate=wsErrors>1 && (now-gateFail).TotalSeconds is >30 and <150;
        // A completely missing inbound stream has no counter rows at all.
        // Warn in that case, but silence alone does not disqualify a profile.
        Silent=Live && fresh && (now-lastRx).TotalSeconds>=35 && tx-sendAtRx>100;
        Stall=Live && fresh && ((lossSeries>=2 && (now-lastLoss).TotalSeconds<25) || (highSince!=default && (now-highSince).TotalSeconds>25) || (now-sendFailure).TotalSeconds<24);
        VoiceBad=NoRoute || waiting || expired || Stall || (Silent && counters.Count>0 && (now-lastRx).TotalSeconds>=55 && switched<connected);
        Issue=VoiceBad || gate;
        CanSwitch=NoRoute?RetryRoute:!expired && Issue && (now-switched).TotalMinutes>2;
        Status=waiting?Ui.L("Голос · долгое подключение","Voice · connection delayed"):!Live?(trying!=default?Ui.L("Голос · подключение","Voice · connecting"):Ui.L("Вне звонка","No active call")):
            !fresh?Ui.L("Голос · нет свежих данных","Voice · no recent data"):Silent?Ui.L("Голос · нет входящих пакетов","Voice · no incoming packets"):
            (now-lastAudio).TotalSeconds<17?Ui.L("Голос · идут аудиокадры","Voice · receiving audio frames"):Ui.L("Голос · ждём речь","Voice · waiting for speech");
        if(Launching&&!Live)Status=LaunchStalled?Ui.L("Окно Discord не загрузилось","Discord window delayed"):Ui.L("Ожидание запуска Discord","Waiting for Discord");
        if(expired)Status=Ui.L("RTC · результат не подтверждён","RTC · outcome unconfirmed");
        if(NoRoute)Status=unconfirmed==routeFailed?Ui.L("RTC · профиль UDP не подтверждён","RTC · UDP profile unconfirmed"):Ui.L("RTC · нет ответа UDP","RTC · no UDP response");
        if(Stall)Status=Ui.L("Голос · сбой передачи","Voice · transport error");
        if(StreamFailure&&!NoRoute)Status=Ui.L("Трансляция · нет маршрута RTC","Stream · no RTC route");
        if(Live&&fresh&&Rtt>0)Status+="  /  "+Rtt+Ui.L(" мс"," ms");
    }
    public bool Read(){
        var at=DateTime.Now;
        if(!Process.GetProcessesByName("Discord").AnyAndDispose()){
            ResetDiscovery(at);
            Status=Ui.L("Discord закрыт","Discord is closed");return true;
        }
        try{
            // Both logs contain RTC events with slightly different timestamps.
            // Handle them in order so a later stream cannot inherit voice receipts.
            var entries=main.Lines().Where(l=>l.Contains("RTC connection state:")||
                    l.Contains("[GatewaySocket]")||l.Contains("splashScreenPreload: onStateUpdate"))
                .Select(l=>(Line:l,At:Time(l),Native:false))
                .Concat(rtc.Lines().Where(l=>l.Contains("RTC connection state:")||l.Contains("udp_socket.cpp:")||
                    l.Contains("[default]")).Select(l=>(Line:l,At:Time(l),Native:true)))
                .Where(e=>e.At<=at.AddSeconds(1)&&(at-e.At).TotalSeconds<(e.Native?85:480));
            foreach(var e in entries.OrderBy(e=>e.At)){
                if(e.Native)ConsumeRtc(e.Line,e.At);
                else ConsumeMain(e.Line,e.At);
            }
            Inspect(at);
            return true;
        }catch{Status=Ui.L("Голос · журнал недоступен","Voice · log unavailable");Issue=VoiceBad=CanSwitch=Silent=false;return false;}
    }
}
