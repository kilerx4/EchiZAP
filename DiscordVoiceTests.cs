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
    }
}
