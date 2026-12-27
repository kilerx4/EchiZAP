using System;

namespace EchiZAP;

internal static class DiscordVoiceTests {
    const string Call="[RTCConnection(1, default)] RTC connection state: ";
    const string Stream="[RTCConnection(2, stream)] RTC connection state: ";
    const string Begin="AUTHENTICATING => RTC_CONNECTING", Fail="RTC_CONNECTING => NO_ROUTE", Success="RTC_CONNECTING => RTC_CONNECTED";
    internal static void Run(Action<bool,string> check){
        var at=new DateTime(2026,1,1,12,0,0);
        var voice=new Voice();
        voice.ConsumeMain(Call+Begin,at);
        voice.ConsumeRtc(Call+Begin,at.AddMilliseconds(1));
        voice.RecordDiscovery(at.AddMilliseconds(10),1,1);
        voice.RecordDiscovery(at.AddMilliseconds(1015),1,8);
        voice.ConsumeRtc(Call+Success,at.AddMilliseconds(1180));
        voice.ConsumeMain(Call+Success,at.AddMilliseconds(1181));
        voice.Inspect(at.AddSeconds(2));
        check(voice.Live&&voice.ConnectedProfile==7&&voice.ConnectedBase==0,"RTC credits last applied discovery plan on a successful retry");
        voice.ConsumeMain(Stream+Begin,at.AddSeconds(3));
        voice.RecordDiscovery(at.AddSeconds(3.01),1,1);
        voice.RecordDiscovery(at.AddSeconds(4.01),1,8);
        voice.RecordDiscovery(at.AddSeconds(6.02),1,4);
        voice.ConsumeMain(Stream+Fail,at.AddSeconds(9.03));
        voice.Inspect(at.AddSeconds(9.5));
        check(voice.StreamFailure&&!voice.RetryRoute&&!voice.Applied(0)&&voice.ConnectedProfile==7&&
            voice.Live&&!voice.VoiceBad,"RTC stream failure never rotates the working call profile");
        voice.ConsumeMain(Stream+Begin,at.AddSeconds(10.2));
        voice.Inspect(at.AddSeconds(10.25));
        check(!voice.StreamFailure&&!voice.RetryRoute,"RTC stream reconnect clears its own failure");
        voice.RecordDiscovery(at.AddSeconds(10.26),2,2);
        voice.ConsumeRtc(Stream+Success,at.AddSeconds(10.41));
        voice.Inspect(at.AddSeconds(10.6));
        check(!voice.StreamFailure&&voice.ConnectedProfile==7,"RTC stream recovered independently of audio");
        var silent=new Voice();
        silent.ConsumeMain(Call+Begin,at);
        silent.ConsumeMain(Call+Success,at.AddMilliseconds(185));
        silent.Inspect(at.AddSeconds(1));
        check(silent.Live&&silent.ConnectedProfile==null,"RTC missing engine receipt cannot create a winning profile");
        silent.ConsumeRtc("[default] Outbound audio stats packets sent: 250, packets failed to send: 0",at.AddSeconds(60));
        silent.Inspect(at.AddSeconds(61));
        check(silent.Silent&&!silent.Heard&&!silent.CanSwitch,"RTC no inbound counters warn without scoring silence as a route failure");
        silent.ConsumeRtc("[default] Inbound stats for user: 1, audio ssrc: 2, packets received: 5, lost: 0, audio frames normal: 7",at.AddSeconds(62));
        silent.Inspect(at.AddSeconds(63));
        check(silent.Heard&&!silent.Silent,"RTC audio frames clear the missing inbound warning");
        var failed=new Voice();
        failed.ConsumeMain(Call+Begin,at);
        failed.RecordDiscovery(at.AddSeconds(0.01),1,1);
        failed.RecordDiscovery(at.AddSeconds(1.02),1,8);
        failed.RecordDiscovery(at.AddSeconds(3.02),1,4);
        failed.ConsumeMain(Call+Fail,at.AddSeconds(6.03));
        failed.Inspect(at.AddSeconds(6.6));
        check(failed.Applied(0)&&!failed.Applied(3)&&failed.FailedMask==(1|128|8)&&
            Voice.NextUntested(0,failed.FailedMask)==1,"RTC failed sequence excludes all three already tried profiles");
        failed.ConsumeMain(Call+Begin,at.AddSeconds(8));
        failed.Inspect(at.AddSeconds(8.2));
        check(!failed.NoRoute&&!failed.Applied(0),"RTC new attempt retires the previous no-route event");
        var overlap=new Voice();
        overlap.ConsumeMain(Call+Begin,at);
        overlap.RecordDiscovery(at.AddMilliseconds(15),2,2);
        overlap.ConsumeRtc(Stream+Begin,at.AddMilliseconds(75));
        overlap.RecordDiscovery(at.AddMilliseconds(80),2,7);
        overlap.ConsumeMain(Call+Success,at.AddMilliseconds(145));
        overlap.ConsumeMain(Stream+Fail,at.AddSeconds(6.08));
        overlap.Inspect(at.AddSeconds(6.25));
        check(overlap.Live&&overlap.ConnectedProfile==null&&!overlap.RetryRoute,
            "RTC concurrent discoveries are excluded instead of sharing an acknowledgement");
        var late=new Voice();
        late.ConsumeMain(Call+Begin,at);
        late.RecordDiscovery(at.AddMilliseconds(70),1,1);
        late.ConsumeMain(Call+Success,at.AddMilliseconds(100));
        late.Inspect(at.AddMilliseconds(250));
        late.ConsumeRtc(Stream+Begin,at.AddMilliseconds(50));
        late.ConsumeRtc(Stream+Fail,at.AddMilliseconds(6050));
        late.Inspect(at.AddMilliseconds(6200));
        check(late.Live&&late.ConnectedProfile==null&&!late.RetryRoute,
            "RTC late stream log invalidates overlapping call and stream receipts");
        var adjacent=new Voice();
        adjacent.ConsumeMain(Call+Begin,at);
        adjacent.RecordDiscovery(at.AddMilliseconds(20),2,2);
        adjacent.ConsumeMain(Call+Success,at.AddMilliseconds(95));
        adjacent.ConsumeMain(Stream+Begin,at.AddMilliseconds(110));
        adjacent.RecordDiscovery(at.AddMilliseconds(120),5,5);
        adjacent.ConsumeMain(Stream+Fail,at.AddMilliseconds(6150));
        adjacent.Inspect(at.AddMilliseconds(6200));
        check(adjacent.ConnectedProfile==1&&adjacent.StreamFailure&&!adjacent.RetryRoute,"RTC nearby non-overlapping call and stream remain separate");
        adjacent.ConsumeMain(Stream+Begin,at.AddSeconds(8));
        adjacent.Inspect(at.AddSeconds(8.1));
        check(adjacent.ConnectedProfile==1,"RTC a later stream cannot reopen the previous call acknowledgement window");
        var gap=new Voice();
        gap.ConsumeMain(Call+Begin,at);
        gap.ConsumeMain(Call+Success,at.AddMilliseconds(100));
        gap.RecordDiscovery(at.AddMilliseconds(110),1,8);
        gap.ConsumeMain(Stream+Begin,at.AddMilliseconds(120));
        gap.ConsumeMain(Stream+Fail,at.AddMilliseconds(6120));
        gap.Inspect(at.AddMilliseconds(6200));
        check(gap.Live&&gap.StreamFailure&&gap.ConnectedProfile==null&&!gap.RetryRoute,
            "RTC one receipt in the gap between voice and stream belongs to neither");
        var reverse=new Voice();
        reverse.ConsumeMain(Stream+Begin,at);
        reverse.ConsumeMain(Stream+Success,at.AddMilliseconds(100));
        reverse.RecordDiscovery(at.AddMilliseconds(110),1,8);
        reverse.ConsumeMain(Call+Begin,at.AddMilliseconds(120));
        reverse.ConsumeMain(Call+Fail,at.AddMilliseconds(6120));
        reverse.Inspect(at.AddMilliseconds(6200));
        check(reverse.NoRoute&&!reverse.Applied(0)&&!reverse.StreamFailure,
            "RTC a delayed stream receipt cannot disqualify a new call profile");
        const string second="[RTCConnection(3, default)] RTC connection state: ";
        const string secondStream="[RTCConnection(4, stream)] RTC connection state: ";
        const string end="RTC_CONNECTED => DISCONNECTED";
        var change=new Voice();
        change.ConsumeMain(Call+Begin,at);
        change.RecordDiscovery(at.AddMilliseconds(5),1,1);
        change.ConsumeMain(Call+Success,at.AddMilliseconds(90));
        change.ConsumeMain(Stream+Begin,at.AddSeconds(1));
        change.ConsumeMain(Stream+Fail,at.AddSeconds(7));
        change.Inspect(at.AddSeconds(7.05));
        check(change.Live&&change.StreamFailure,"RTC prior channel has an independently failed stream");
        change.ConsumeMain(second+Begin,at.AddSeconds(7.1));
        change.RecordDiscovery(at.AddSeconds(7.12),4,4);
        change.ConsumeMain(Call+Fail,at.AddSeconds(7.14));
        change.Inspect(at.AddSeconds(7.15));
        check(!change.Live&&!change.StreamFailure&&!change.RetryRoute&&!change.Applied(3),
            "RTC a previous connection cannot fail the replacement channel");
        change.ConsumeMain(second+Success,at.AddSeconds(7.2));
        change.ConsumeMain(Call+end,at.AddSeconds(7.25));
        change.ConsumeMain(Stream+Fail,at.AddSeconds(7.26));
        change.Inspect(at.AddSeconds(7.3));
        check(change.Live&&!change.StreamFailure&&change.ConnectedProfile==3,
            "RTC stale disconnect and stream timeout cannot disturb a new channel");
        change.ConsumeMain(Stream+Begin,at.AddSeconds(8));
        change.ConsumeMain(secondStream+Begin,at.AddSeconds(8.02));
        change.ConsumeMain(Stream+Fail,at.AddSeconds(8.1));
        change.Inspect(at.AddSeconds(8.2));
        check(change.Live&&!change.StreamFailure&&change.ConnectedProfile==3,
            "RTC two different streams within 100 ms are not duplicates");
        change.ConsumeMain(secondStream+Fail,at.AddSeconds(14));
        change.Inspect(at.AddSeconds(14.1));
        check(change.Live&&change.StreamFailure&&!change.VoiceBad&&change.ConnectedProfile==3,
            "RTC current stream reports its own failure while voice stays connected");
        var quick=new Voice();
        for(int i=0;i<8;i++){
            string current=i%2==0?Call:second,old=i%2==0?second:Call;
            var tick=at.AddMilliseconds(250*i);
            quick.ConsumeMain(current+Begin,tick);
            quick.RecordDiscovery(tick.AddMilliseconds(4),i+1,i+1);
            quick.ConsumeMain(current+Success,tick.AddMilliseconds(30));
            quick.ConsumeRtc(old+end,tick.AddMilliseconds(40));
            quick.Inspect(tick.AddMilliseconds(60));
            check(quick.Live&&quick.ConnectedProfile==i&&!quick.RetryRoute,"RTC rapid channel change "+i);
        }
        var sameTick=new Voice();
        sameTick.ConsumeMain(Call+Begin,at);
        sameTick.RecordDiscovery(at,2,2);
        sameTick.ConsumeMain(Call+Success,at);
        sameTick.Inspect(at.AddMilliseconds(30));
        check(sameTick.Live&&sameTick.ConnectedProfile==1,"RTC distinct transitions in one timestamp are retained");
        var touching=new Voice();
        touching.ConsumeMain(Call+Begin,at);
        touching.RecordDiscovery(at.AddMilliseconds(100),2,2);
        touching.ConsumeMain(Call+Success,at.AddMilliseconds(100));
        touching.ConsumeMain(second+Begin,at.AddMilliseconds(100));
        touching.ConsumeMain(second+Success,at.AddMilliseconds(150));
        touching.Inspect(at.AddMilliseconds(200));
        check(touching.Live&&touching.ConnectedProfile==null,"RTC receipt exactly on shared channel boundary stays unassigned");
        var native=new Voice();
        int reports=0;
        native.DiscoveryResult+=(_,_,_)=>reports++;
        const string firstSocket="(udp_socket.cpp:116): TryConnect: 104.29.149.33:50001 with ssrc: 1";
        const string nextSocket="(udp_socket.cpp:116): TryConnect: 104.29.149.33:50002 with ssrc: 2";
        const string finish="(udp_socket.cpp:447): ConnectionAttemptFinished: succeeded";
        native.ConsumeRtc(firstSocket,at);
        native.ConsumeRtc(nextSocket,at.AddMilliseconds(20));
        native.ConsumeRtc(finish,at.AddMilliseconds(50));
        native.ConsumeRtc(finish,at.AddMilliseconds(100));
        check(reports==0,"RTC unlabelled socket completions during overlap cannot be attributed");
        native.ConsumeRtc(firstSocket,at.AddSeconds(12));
        native.ConsumeRtc(finish,at.AddSeconds(12.1));
        check(reports==1,"RTC confirmed native reporting returns after overlap");
        native.ConsumeRtc(firstSocket,at.AddSeconds(13));
        native.ConsumeRtc(nextSocket,at.AddSeconds(13.02));
        native.ResetDiscovery(at.AddSeconds(14));
        native.ConsumeRtc(finish,at.AddSeconds(13.2));
        native.ConsumeRtc(firstSocket,at.AddSeconds(14.1));
        native.ConsumeRtc(finish,at.AddSeconds(14.2));
        check(reports==2,"RTC switching network clears overlapping sockets and rejects delayed reports");
        var unfinished=new Voice();
        unfinished.ConsumeMain(Call+Begin,at);
        unfinished.RecordDiscovery(at.AddMilliseconds(10),1,1);
        unfinished.ConsumeMain(second+Begin,at.AddMilliseconds(20));
        unfinished.RecordDiscovery(at.AddMilliseconds(30),1,8);
        unfinished.ConsumeMain(Call+Fail,at.AddMilliseconds(40));
        unfinished.ConsumeMain(second+Success,at.AddMilliseconds(80));
        unfinished.Inspect(at.AddMilliseconds(100));
        check(unfinished.Live&&!unfinished.NoRoute&&unfinished.ConnectedProfile==null,
            "RTC two overlapping calls never share a socket receipt");
        var series=new Voice();
        int FailCall(int delay,int primary,int secondProfile,int third,int port){
            var start=at.AddSeconds(delay);
            series.ConsumeMain(Call+Begin,start);
            series.ConsumeRtc($"(udp_socket.cpp:116): TryConnect: 104.29.149.33:{port} with ssrc: 1",start.AddMilliseconds(4));
            series.RecordDiscovery(start.AddMilliseconds(8),primary,primary);
            series.RecordDiscovery(start.AddMilliseconds(1010),primary,secondProfile);
            series.RecordDiscovery(start.AddMilliseconds(3010),primary,third);
            series.ConsumeMain(Call+Fail,start.AddMilliseconds(6020));
            series.Inspect(start.AddMilliseconds(6200));
            return series.Applied(primary-1)?Voice.NextUntested(primary-1,series.FailedMask):-1;
        }
        check(FailCall(1,5,2,7,50002)==5&&FailCall(10,6,3,9,50002)==7,
            "RTC repeated call failures on one server exclude the previous six plans");
        check(FailCall(19,6,3,9,50025)==6,
            "RTC switching call server clears that server's failure history");
        var pending=new Voice();
        pending.ConsumeMain(Call+Begin,at);
        pending.RecordDiscovery(at.AddMilliseconds(20),1,1);
        pending.Inspect(at.AddSeconds(131));
        check(pending.Issue&&!pending.Live&&!pending.CanSwitch&&!pending.Applied(0),
            "RTC unfinished discovery remains unconfirmed and cannot switch profiles");
        pending.ConsumeRtc("[default] Transport stats for user: 1, rtt: 92 [ms]",at.AddSeconds(132));
        pending.Inspect(at.AddSeconds(133));
        check(pending.Live&&pending.Fresh&&!pending.Issue&&pending.ConnectedProfile==null,
            "RTC recovers on fresh transport stats after a missing terminal event");
        pending.ConsumeMain(Call+Begin,at.AddSeconds(134));
        pending.Inspect(at.AddSeconds(265));
        pending.ConsumeMain(Call+Begin,at.AddSeconds(266));
        pending.RecordDiscovery(at.AddSeconds(266.01),4,4);
        pending.ConsumeMain(Call+Success,at.AddSeconds(266.2));
        pending.Inspect(at.AddSeconds(266.3));
        check(pending.Live&&!pending.Issue&&pending.ConnectedProfile==3,
            "RTC new attempt replaces an incomplete one");
        var manual=new Voice();
        manual.ConsumeMain(Call+Begin,at);
        foreach(var ms in new[]{10,1010,3020})manual.RecordDiscovery(at.AddMilliseconds(ms),9,9);
        manual.ConsumeMain(Call+Success,at.AddSeconds(3.2));
        manual.Inspect(at.AddSeconds(3.3));
        check(manual.ConnectedProfile==8&&manual.ConnectedBase==8,"RTC fixed direct UDP remains direct on all retries");
        manual.ConsumeRtc("[default] Inbound stats for user: 1, audio ssrc: 2, packets received: 5, lost: 0, audio frames normal: 7",at.AddSeconds(4));
        manual.ConsumeRtc("[default] Transport stats for user: 1, rtt: 92 [ms]",at.AddSeconds(4));
        manual.Inspect(at.AddSeconds(4.1));
        check(manual.Heard&&manual.Fresh&&manual.Rtt==92,"RTC session contains active metrics before a network reset");
        manual.ResetDiscovery(at.AddSeconds(5));
        manual.ConsumeMain(Call+Begin,at.AddSeconds(4.7));
        manual.RecordDiscovery(at.AddSeconds(4.95),9,9);
        manual.ConsumeMain(Call+Success,at.AddSeconds(4.98));
        manual.ConsumeRtc("[default] Transport stats for user: 1, rtt: 121 [ms]",at.AddSeconds(4.99));
        manual.Inspect(at.AddSeconds(5.1));
        check(!manual.Live&&!manual.Heard&&!manual.Fresh&&manual.Rtt==0&&manual.ConnectedProfile==null,
            "RTC ignores delayed events and metrics from the previous network");
        manual.ConsumeMain(Call+Begin,at.AddSeconds(5.01));
        manual.ConsumeMain(Call+Success,at.AddSeconds(5.15));
        manual.Inspect(at.AddSeconds(5.2));
        check(manual.Live&&manual.ConnectedProfile==null,"RTC old receipt within dispatch grace cannot cross network boundary");
        var stale=new Voice();
        stale.RecordDiscovery(at.AddSeconds(-1),5,5);
        stale.RecordDiscovery(at.AddMilliseconds(2),0,1);
        stale.RecordDiscovery(at.AddMilliseconds(8),1,10);
        stale.ConsumeMain(Call+Begin,at);
        stale.ConsumeRtc(Call+Fail,at.AddSeconds(6));
        stale.Inspect(at.AddSeconds(6.2));
        check(!stale.Applied(4)&&!stale.Applied(0),"RTC invalid or stale receipt cannot trigger a rotation");
        Attempts(check,at);
    }

    static void Attempts(Action<bool,string> check,DateTime at){
        const string cancel="RTC_CONNECTING => RTC_DISCONNECTED";
        const string echo="(udp_socket.cpp:696): Sending echo";
        const string success="(udp_socket.cpp:447): ConnectionAttemptFinished: succeeded";
        const string stats="[default] Transport stats for user: 1, rtt: 30 [ms]";
        const string other="[RTCConnection(3, default)] RTC connection state: ";
        static string Socket(int port)=>$"(udp_socket.cpp:116): TryConnect: 104.29.149.33:{port} with ssrc: 1";
        static void Start(Voice v,DateTime t,int port=50002){
            v.ConsumeMain(Call+Begin,t);
            v.ConsumeRtc(Call+Begin,t.AddMilliseconds(1));
            v.ConsumeRtc(Socket(port),t.AddMilliseconds(4));
            v.ConsumeRtc(echo,t.AddMilliseconds(5));
        }
        static void Sends(Voice v,DateTime t,int first,int second,int last){
            v.RecordDiscovery(t.AddMilliseconds(8),first,first);
            v.ConsumeRtc(echo,t.AddMilliseconds(1015));
            v.RecordDiscovery(t.AddMilliseconds(1020),first,second);
            v.ConsumeRtc(echo,t.AddMilliseconds(3025));
            v.RecordDiscovery(t.AddMilliseconds(3030),first,last);
        }
        static void Cancel(Voice v,DateTime t,int pollDelay=180){
            v.ConsumeMain(Call+cancel,t);
            v.ConsumeRtc(Call+cancel,t.AddMilliseconds(1));
            v.ConsumeMain(Call+"RTC_DISCONNECTED => DISCONNECTED",t.AddMilliseconds(2));
            v.ConsumeMain(Call+"DISCONNECTED => CONNECTING",t.AddMilliseconds(3));
            v.ConsumeMain(Call+"CONNECTING => RTC_DISCONNECTED",t.AddMilliseconds(4));
            v.ConsumeMain(Call+"RTC_DISCONNECTED => DISCONNECTED",t.AddMilliseconds(5));
            v.Inspect(t.AddMilliseconds(pollDelay));
        }
        // Replay two long interrupted joins, a short working one, NO_ROUTE,
        // then a quick exit. The callback timings and plans are synthetic.
        var sequence=new Voice();
        var rank=new Ranking();
        Start(sequence,at);
        Sends(sequence,at,6,3,9);
        Cancel(sequence,at.AddMilliseconds(4473));
        var first=sequence.TakeAttempt(5,true);
        check(first is {End:Voice.AttemptEnd.Cancelled,Duration:4473,Echoes:3,Receipts:3,Primary:6,Actual:9,TryBackup:true}&&
            !sequence.VoiceBad&&!sequence.NoRoute&&sequence.FailedMask==(32|4|256),
            "RTC interrupted after 4473 ms can try a new plan without declaring NO_ROUTE");
        check(sequence.TakeAttempt(5,true)==null,"RTC duplicate terminal transitions generate one decision and log row");
        int next=Shell.NextVoice(rank,5,sequence.FailedMask);
        check(next==6&&rank.Samples.Count==0,"RTC cancelled join excludes tried plans without adding a negative score");
        sequence.Switched();
        var b=at.AddMilliseconds(5222);
        Start(sequence,b,19301);
        Sends(sequence,b,7,5,2);
        Cancel(sequence,b.AddMilliseconds(4112));
        check(sequence.TakeAttempt(next,true) is {Duration:4112,TryBackup:true}&&sequence.FailedMask==(64|16|2),
            "RTC second cancelled join uses only this server's retries");
        int next2=Shell.NextVoice(rank,next,sequence.FailedMask);
        check(next2==7,"RTC second interruption advances to an untried plan");
        sequence.Switched();
        var c=b.AddMilliseconds(4626);
        Start(sequence,c,50006);
        sequence.RecordDiscovery(c.AddMilliseconds(8),8,8);
        sequence.ConsumeRtc(success,c.AddMilliseconds(36));
        sequence.ConsumeMain(Call+Success,c.AddMilliseconds(57));
        sequence.Inspect(c.AddMilliseconds(165));
        check(sequence.TakeAttempt(next2,true)==null,"RTC fast success waits for a real transport measurement");
        sequence.ConsumeRtc(stats,c.AddMilliseconds(749));
        sequence.Inspect(c.AddMilliseconds(900));
        check(sequence.TakeAttempt(next2,true) is {End:Voice.AttemptEnd.Connected,Duration:57,TransportRtt:30,Actual:8,TryBackup:false}&&
            !sequence.Heard&&!sequence.TakeRtt()&&sequence.TakeAttempt(next2,true)==null,
            "RTC 57 ms connected + native success credits RTT once without claiming speech");
        sequence.ConsumeRtc(stats,c.AddMilliseconds(10750));
        sequence.Inspect(c.AddMilliseconds(10800));
        check(sequence.TakeRtt()&&!sequence.TakeRtt(),"RTC a fresh transport row can be scored once again");
        sequence.ConsumeMain(Call+"RTC_CONNECTED => RTC_DISCONNECTED",c.AddMilliseconds(15865));
        sequence.Inspect(c.AddSeconds(16));
        check(sequence.TakeAttempt(next2,true)==null,"RTC leaving an established channel is not a cancelled join");
        var d=c.AddMilliseconds(16662);
        Start(sequence,d,19306);
        Sends(sequence,d,8,4,1);
        sequence.ConsumeRtc("(udp_socket.cpp:447): ConnectionAttemptFinished: failed",d.AddMilliseconds(6022));
        sequence.ConsumeMain(Call+Fail,d.AddMilliseconds(6023));
        sequence.Inspect(d.AddMilliseconds(6140));
        check(sequence.TakeAttempt(next2,true) is {End:Voice.AttemptEnd.NoReply,Duration:6023,TryBackup:false}&&
            sequence.RetryRoute&&sequence.Applied(next2),"RTC NO_ROUTE stays distinct from a cancelled join");
        sequence.Switched();
        sequence.ConsumeMain(Call+"NO_ROUTE => RTC_DISCONNECTED",d.AddMilliseconds(8872));
        var e=d.AddMilliseconds(9002);
        Start(sequence,e,19306);
        sequence.RecordDiscovery(e.AddMilliseconds(8),9,9);
        Cancel(sequence,e.AddMilliseconds(791));
        check(sequence.TakeAttempt(8,true) is {End:Voice.AttemptEnd.Cancelled,Duration:791,TryBackup:false}&&
            !sequence.RetryRoute,"RTC 791 ms exit does not reuse the previous NO_ROUTE or switch");

        Voice Repeated(){
            var v=new Voice();
            Start(v,at);
            Sends(v,at,6,3,9);
            return v;
        }
        var stop=at.AddMilliseconds(4112);
        bool everyTick=true;
        // All timer offsets after the final 5 ms of duplicate state messages.
        // The next RTC_CONNECTING arrived only 514 ms after the shorter exit.
        for(int delay=5;delay<305;delay++){
            var timer=Repeated();
            Cancel(timer,stop,delay);
            var decision=timer.TakeAttempt(5,true);
            if(decision==null&&delay+300<514){
                timer.Inspect(stop.AddMilliseconds(delay+300));
                decision=timer.TakeAttempt(5,true);
            }
            everyTick&=decision is {TryBackup:true}&&timer.TakeAttempt(5,true)==null;
        }
        check(everyTick,"RTC every 300 ms timer offset can switch once before the next 514 ms join");
        var manual=Repeated();
        Cancel(manual,stop);
        check(manual.TakeAttempt(5,false) is {TryBackup:false}&&manual.FailedMask==0&&manual.TakeAttempt(5,true)==null,
            "RTC manual choice cannot rotate now or later when Auto is restored");
        var noRouteManual=Repeated();
        noRouteManual.ConsumeMain(Call+Fail,at.AddSeconds(6));
        noRouteManual.Inspect(at.AddSeconds(6.1));
        noRouteManual.TakeAttempt(5,false);
        noRouteManual.Inspect(at.AddSeconds(6.6));
        check(!noRouteManual.RetryRoute&&!noRouteManual.Applied(5),"RTC a manual NO_ROUTE does not rotate on return to Auto");
        var wrong=Repeated();
        Cancel(wrong,stop);
        check(wrong.TakeAttempt(6,true) is {TryBackup:false},"RTC callbacks for another initial profile cannot rotate");
        var mixed=Repeated();
        mixed.RecordDiscovery(at.AddMilliseconds(3050),7,2);
        Cancel(mixed,stop);
        check(mixed.TakeAttempt(5,true) is {TryBackup:false,Primary:0},"RTC mixed engine profiles stay unconfirmed");
        var noReceipt=new Voice();
        Start(noReceipt,at);
        noReceipt.ConsumeRtc(echo,at.AddMilliseconds(1015));
        noReceipt.ConsumeRtc(echo,at.AddMilliseconds(3025));
        Cancel(noReceipt,stop);
        check(noReceipt.TakeAttempt(5,true) is {TryBackup:false,Echoes:3,Receipts:0},"RTC echoes alone cannot switch");
        var duplicated=new Voice();
        Start(duplicated,at);
        for(int i=6;i<10;i++){
            duplicated.ConsumeRtc(echo,at.AddMilliseconds(i));
            duplicated.RecordDiscovery(at.AddMilliseconds(i),6,6);
        }
        Cancel(duplicated,stop);
        check(duplicated.TakeAttempt(5,true) is {TryBackup:false,Echoes:1},"RTC duplicate native sends do not make retries");
        var duplicateReceipt=Repeated();
        duplicateReceipt.RecordDiscovery(at.AddMilliseconds(3031),6,9);
        Cancel(duplicateReceipt,stop);
        check(duplicateReceipt.TakeAttempt(5,true) is {TryBackup:false},"RTC multiple receipts for one send are ambiguous");
        var single=new Voice();
        Start(single,at);
        Sends(single,at,6,6,6);
        Cancel(single,stop);
        check(single.TakeAttempt(5,true) is {TryBackup:false},"RTC a single fixed plan is not a verified automatic retry sequence");
        var late=new Voice();
        Start(late,at);
        late.RecordDiscovery(at.AddMilliseconds(10),6,6);
        late.ConsumeRtc(echo,at.AddMilliseconds(1015));
        late.RecordDiscovery(at.AddMilliseconds(1020),6,3);
        late.ConsumeRtc(echo,at.AddMilliseconds(3025));
        late.RecordDiscovery(at.AddMilliseconds(4000),6,9);
        Cancel(late,stop);
        check(late.TakeAttempt(5,true) is {TryBackup:false},"RTC unrelated late receipt cannot confirm the last echo");
        var native=Repeated();
        native.ConsumeRtc(success,at.AddMilliseconds(3060));
        Cancel(native,stop);
        check(native.TakeAttempt(5,true) is {TryBackup:false},"RTC native success vetoes a subsequent cancelled join");
        var reply=Repeated();
        Cancel(reply,stop);
        check(reply.TakeAttempt(5,true,at.AddMilliseconds(4)) is {TryBackup:false},
            "RTC observed UDP reply vetoes provisional rotation without a native completion");
        var partial=new Voice();
        Start(partial,at);
        partial.ConsumeRtc(echo,at.AddMilliseconds(1015));
        partial.RecordDiscovery(at.AddMilliseconds(1020),6,6);
        partial.ConsumeRtc(echo,at.AddMilliseconds(3025));
        partial.RecordDiscovery(at.AddMilliseconds(3030),6,3);
        Cancel(partial,stop);
        check(partial.TakeAttempt(5,true,at.AddSeconds(-1)) is {TryBackup:true,Receipts:2}&&partial.FailedMask==(32|4),
            "RTC two timed retries suffice when an earlier socket replied and the first send was missed");
        var parallel=Repeated();
        parallel.ConsumeRtc(Socket(50006),at.AddMilliseconds(3100));
        Cancel(parallel,stop);
        check(parallel.TakeAttempt(5,true) is {TryBackup:false},"RTC unidentified parallel UDP attempts cannot rotate");
        var crossed=Repeated();
        crossed.ConsumeRtc(Socket(50006),at.AddMilliseconds(3100));
        crossed.ConsumeRtc(success,at.AddMilliseconds(3120));
        crossed.ConsumeMain(Call+Success,at.AddMilliseconds(3160));
        crossed.ConsumeRtc(stats,at.AddMilliseconds(3800));
        crossed.Inspect(at.AddSeconds(4));
        check(crossed.Live&&crossed.ConnectedProfile==null&&crossed.TakeAttempt(5,true) is {TransportRtt:0},
            "RTC unrelated simultaneous native sockets cannot establish a winning voice profile");
        var stream=Repeated();
        stream.ConsumeMain(Stream+Begin,at.AddMilliseconds(3060));
        stream.ConsumeMain(Stream+Success,at.AddMilliseconds(3100));
        Cancel(stream,stop);
        check(stream.TakeAttempt(5,true) is {TryBackup:false},"RTC concurrent stream prevents provisional voice rotation");
        var replaced=Repeated();
        Cancel(replaced,stop);
        replaced.ConsumeMain(other+Begin,stop.AddMilliseconds(40));
        replaced.ConsumeMain(Call+cancel,stop.AddMilliseconds(60));
        replaced.Inspect(stop.AddMilliseconds(220));
        check(replaced.TakeAttempt(5,true)==null&&!replaced.NoRoute,"RTC a new join supersedes the earlier cancelled attempt");
        var paused=Repeated();
        paused.ResetDiscovery(stop.AddMilliseconds(-10));
        Cancel(paused,stop);
        check(paused.TakeAttempt(5,true)==null,"RTC VPN pause clears attempts and receipts before delayed disconnect");
        var stale=Repeated();
        Cancel(stale,stop);
        stale.Inspect(stop.AddSeconds(5));
        check(stale.TakeAttempt(5,true)==null,"RTC re-reading old log data never starts a provisional switch");
        var unverified=new Voice();
        Start(unverified,at);
        unverified.RecordDiscovery(at.AddMilliseconds(12),6,6);
        unverified.ConsumeMain(Call+Success,at.AddMilliseconds(57));
        unverified.ConsumeRtc(stats,at.AddMilliseconds(650));
        unverified.Inspect(at.AddMilliseconds(800));
        check(unverified.TakeAttempt(5,true) is {TransportRtt:0,TryBackup:false},
            "RTC fast transport score requires native success even with a positive RTT");
    }
}
