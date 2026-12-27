using System;
using System.Linq;
using System.Net;
namespace EchiZAP;
internal static class VideoRoutingTests {
    internal static void Run(Action<bool,string> check,VideoNode edge){
        var choice=new MediaChoice();
        choice.Focus(edge);
        var now=Ranking.Now;
        var failed=new Report(new(110),new(-1),"site","media"){MediaChecked=true};
        var good=failed with{Front=new(-1),Data=new(155)};
        check(!choice.TryAlternative(failed,good with{Verified=false},1)&&
              !choice.TryAlternative(failed,good with{MediaChecked=false},1)&&
              !choice.TryAlternative(failed,good with{Data=new(-1)},1)&&
              !choice.TryAlternative(failed,good with{Data=new(3000)},1),"media fallback requires verified CDN reply");
        check(choice.TryAlternative(failed,good,27)&&choice.Selected==27&&
              !choice.TryAlternative(good,good,3),"independent page and video strategies");
        check(MediaChoice.Tag(edge)==(214363069L,1863027251L),"C# and Lua media routing tag agreement");
        var sameIp=VideoNode.Verify("rr6---sn-abcd.googlevideo.com",edge.Address,[edge.Address])!;
        var ip=IPAddress.Parse("93.184.216.35");
        var second=VideoNode.Verify(edge.Host,ip,[ip])!;
        choice.Focus(sameIp);
        check(choice.Selected==null&&choice.Find(second,now)==null&&MediaChoice.Tag(edge)!=MediaChoice.Tag(sameIp)&&
            MediaChoice.Tag(edge)!=MediaChoice.Tag(second),"no fallback sharing across SNI names or another server IP");
        check(choice.Record(sameIp,3,good,now)&&choice.Selected==3&&choice.Find(edge,now)==27,"two media routes remain independent");
        var active=Engine.RuleData([0,5,-1],1,true,choice,true);
        check(active.StartsWith("1 6 2 0 14 1 2 ",StringComparison.Ordinal)&&active.All(c=>c==' '||char.IsAsciiDigit(c)),
            "numeric media routing configuration carries no hostnames");
        check(Engine.RuleData([0,5,-1],1,false,choice,false)=="1 6 2 0 0 0"&&
            Engine.RuleData([-1,-1,0],4,true,choice,true)=="0 0 0 1 0 0","manual and disabled settings ignore all automatic rules");
        check(!choice.Record(sameIp,1,failed,now)&&choice.Selected==3&&
            !choice.Record(sameIp,3,failed with{Verified=false},now)&&
            !choice.Record(sameIp,3,failed with{Data=new(-1,"HTTP 429")},now)&&choice.Selected==3,
            "unrelated, unverified and rate-limited probes cannot clear a healthy route");
        check(choice.Record(sameIp,3,failed,now)&&choice.Selected==null&&choice.Find(edge,now)==27,
            "a confirmed timeout removes only its own route");
        check(choice.Find(edge,now+100)==null&&choice.Rules(now+100)=="","stale TCP success cannot suppress QUIC");
        for(int i=1;i<=16;i++)choice.Record(VideoNode.Verify($"rr{i}---sn-cdef.googlevideo.com",ip,[ip]),i,good,now);
        check(choice.Valid(now).Count()==MediaChoice.Limit,"bounded media route table");
        var wire=new Wire("test",8,IPAddress.Parse("192.168.10.11"));
        check(BrowserTraffic.Filter(wire,ip,56222,false)==
            "inbound and !loopback and ifIdx==8 and ip and localAddr==192.168.10.11 and remoteAddr==93.184.216.35 and localPort==56222 and remotePort==443 and tcp and tcp.PayloadLength>=1024"&&
            BrowserTraffic.Filter(wire,ip,56223,true).EndsWith("udp and udp.PayloadLength>=1024"),"passive media counters restricted to an exact incoming flow");
        try{BrowserTraffic.Filter(wire,IPAddress.Loopback,4321,false);throw new Exception("Invalid filter");}
        catch(ArgumentException){check(true,"media counters reject local networks");}
        choice.Reset();
        choice.Focus(edge);
        choice.Record(edge,13,good,now);
        check(choice.PreferTcpUntil(edge,now)==0&&choice.EmptyQuic(edge,now)&&
            choice.PreferTcpUntil(edge,now)==now+20&&choice.PreferTcpUntil(sameIp,now)==0&&
            choice.Record(edge,13,good,now+10)&&choice.PreferTcpUntil(edge,now+20)==0,
            "a 204 alone cannot block QUIC or extend a silent flow preference");
        choice.QuicWorks(edge,now);
        check(!choice.EmptyQuic(edge,now+3)&&choice.Rules(now)==""&&choice.Selected==null&&!choice.Record(edge,27,good,now)&&
            choice.Record(edge,27,good,now+121),"recent QUIC transfer takes priority over an HTTP 204 probe");
        choice.Reset();
        choice.Focus(edge);
        check(choice.TcpWorks(edge,13,now)&&choice.Selected==13&&choice.PreferTcpUntil(edge,now)==now+30&&
            choice.PreferTcpUntil(edge,now+30)==0&&
            !choice.Record(edge,13,failed,now+1)&&!choice.Record(edge,27,good,now+2)&&
            choice.Record(sameIp,27,good,now+2)&&choice.Find(edge,now+2)==13,
            "browser TCP burst survives a failed or faster small probe only for the same host and IP");
        for(int i=1;i<=16;i++)choice.Record(VideoNode.Verify($"rr{i}---sn-cdef.googlevideo.com",ip,[ip]),i,good,now+5);
        check(choice.Valid(now+5).Count()==MediaChoice.Limit&&choice.Find(edge,now+5)==13&&
            choice.Record(edge,27,good,now+91),"real transfer has eviction priority and still expires");
        choice.QuicWorks(edge,now+95);
        check(!choice.TcpWorks(edge,27,now+97)&&choice.Find(edge,now+97)==null&&
            !choice.TcpWorks(edge,32,now+250),"working QUIC is not replaced by an overlapping TCP result");
        choice.Reset();
        check(choice.Selected==null&&choice.Rules(now)=="","media selections cleared on network change");
        check(choice.CanRecheck(edge,13,now)&&!choice.CanRecheck(edge,27,now)&&
            choice.TcpWorks(edge,13,now)&&!choice.CanRecheck(edge,13,now)&&choice.CanRecheck(edge,13,now+91),
            "rechecks cannot override a recent media transfer or a different active profile");
        var signals=new MediaSignals();
        check(!signals.Add(edge,54000,false,0,4600,14)&&!signals.Add(edge,54001,false,0,4700,28),
            "empty connections with different profiles stay independent");
        signals.Clear();
        check(!signals.Add(edge,54001,false,0,5000,14)&&!signals.Add(edge,54001,false,0,5300,14)&&
            !signals.Add(edge,54002,true,0,5400,14)&&!signals.Add(edge,54002,false,-1,5500,14)&&
            !signals.Add(sameIp,54002,false,0,5600,14)&&signals.Status(edge,5700)==0,
            "an unknown count, empty QUIC or repeated socket does not imply a failed video");
        check(signals.Add(edge,54002,false,0,5800,14)&&signals.Status(edge,5900)==-2&&signals.Status(sameIp,5900)==0,
            "only separate empty TCP samples for the same host and server request another check");
        signals.Add(edge,54003,true,BrowserTraffic.Threshold,6100,14);
        check(signals.Status(edge,6200)==2&&signals.Status(sameIp,6200)==0&&signals.Status(edge,16100)==0,
            "browser data status is scoped by endpoint and expires");
        signals.Clear();
        check(signals.Status(edge,6200)==0,"network reset clears active browser samples");
        // Replay the relative timing of the observed 3+3 and 0+3 sequences.
        signals.Add(edge,54000,false,32,1000,14);
        check(!signals.Add(edge,54001,false,3,15540,14)&&signals.Add(edge,54002,false,3,16283,14)&&
            signals.Pending(edge,14,signals.Ticket(edge),16300)&&!signals.Pending(edge,28,signals.Ticket(edge),16300),
            "two distinct short TCP samples after a burst can challenge the same profile");
        int old=signals.Ticket(edge);
        signals.Clear();
        signals.Add(edge,54000,false,32,1000,14);
        check(!signals.Add(edge,54001,false,0,11582,14)&&signals.Add(edge,54002,false,3,12359,14)&&
            !signals.Pending(edge,14,old,12400),"0 plus 3 rechecks without reviving an earlier network's comparison");
        int fresh=signals.Ticket(edge);
        signals.Add(edge,54003,false,32,13347,14);
        check(!signals.Pending(edge,14,fresh,13659)&&signals.Status(edge,13659)==2&&
            !signals.Add(edge,54004,false,0,14100,14)&&!signals.Add(edge,54005,false,3,14101,14),
            "data resuming 988 ms after a short pair cancels recovery and protects the buffer");
        signals.Clear();
        check(!signals.Add(edge,54001,false,0,500,14)&&!signals.Add(edge,54001,false,0,20300,14)&&
            !signals.Add(edge,54002,false,3,20500,14)&&!signals.Add(edge,54003,false,4,20700,14)&&
            !signals.Add(edge,54004,false,0,21000,14)&&!signals.Add(edge,54005,true,3,21100,14)&&
            !signals.Add(edge,0,false,3,21200,14)&&signals.Status(edge,150000)==0,
            "replayed socket, elapsed pause, progress, QUIC or an invalid port cannot create a pair");
        signals.Clear();
        signals.Add(edge,54001,false,3,20000,14);
        signals.Add(edge,54002,false,3,21000,14);
        int turn=signals.Ticket(edge);
        signals.Advance(edge,turn+1);
        check(signals.Offset(edge)==0,"a stale comparison cannot rotate another node's candidate list");
        signals.Advance(edge,turn);
        check(signals.Offset(edge)==2&&signals.Offset(sameIp)==0&&
            MediaRecovery.Alternatives(13,0).SequenceEqual([27,5])&&
            MediaRecovery.Alternatives(13,2).SequenceEqual([30,4]),
            "repeated short samples rotate distinct backups on the same host, IP and profile");
        signals.Add(edge,54003,false,32,22000,14);
        check(signals.Offset(edge)==0,"actual data clears the retry history");
        bool complete=true;
        for(int id=0;id<32;id++){
            var seen=Enumerable.Range(0,16).SelectMany(i=>MediaRecovery.Alternatives(id,i*2)).ToArray();
            complete&=seen.Length==32&&seen.Take(31).Distinct().Count()==31&&seen.All(n=>n>=0&&n<=31&&n!=id);
        }
        check(complete,"all 32 primaries can check every other strategy without a repeat in the first 31 alternatives");
        bool pairs=true;
        for(int a=0;a<32;a++)for(int b=0;b<32;b++){
            signals.Clear();
            pairs&=!signals.Add(edge,54000,false,a,40000,14)&&
                signals.Add(edge,54001,false,b,40900,14)==(a<=3&&b<=3);
        }
        check(pairs,"1024 short/partial packet count combinations");
        signals.Clear();
        signals.Add(edge,54001,false,1,1200,14);
        signals.Add(edge,54002,false,2,1300,14);
        int stale=signals.Ticket(edge);
        signals.Prune(n=>n==sameIp);
        check(stale>0&&!signals.Pending(edge,14,stale,1400),"scope pruning cancels an outstanding check");
        choice.Reset();
        choice.TcpWorks(edge,13,now);
        MediaRecovery.Result alt=new(27,new(240),true);
        check(!choice.TryTrial(edge,13,alt,1,now+9)&&!choice.TryTrial(edge,27,alt,1,now+10)&&
            !choice.TryTrial(edge,13,alt with{Confirmed=false},1,now+10)&&
            !choice.TryTrial(edge,13,alt with{Reply=new(-1)},1,now+10)&&
            !choice.TryTrial(edge,13,alt with{Reply=new(2501)},1,now+10)&&
            !choice.TryTrial(edge,13,alt,0,now+10)&&choice.TryTrial(edge,13,alt,5,now+10),
            "a temporary trial needs repeated evidence and a confirmed alternate outside the data grace window");
        check(choice.Trial(edge,27,now+11)==5&&choice.Trial(edge,13,now+11)==0&&
            choice.Trial(sameIp,27,now+11)==0&&choice.Trial(second,27,now+11)==0&&
            !choice.Record(edge,13,good,now+12)&&!choice.CanRecheck(edge,27,now+15,true)&&
            choice.Find(edge,now+34)==27&&choice.Find(edge,now+35)==null&&choice.Rules(now+35)=="",
            "limited trial does not spread, stick, or get overwritten by concurrent 204 probes");
        check(choice.TcpWorks(edge,27,now+12)&&choice.Trial(edge,27,now+13)==0&&choice.Find(edge,now+80)==27,
            "only a real browser burst promotes a temporary profile");
        choice.QuicWorks(edge,now+15);
        check(!choice.TryTrial(edge,13,alt,6,now+16)&&choice.Find(edge,now+16)==null,
            "a live QUIC route cannot be challenged by TCP retries");
        var budget=new MediaBudget();
        var extra=VideoNode.Verify("rr7---sn-abcd.googlevideo.com",ip,[ip])!;
        var last=VideoNode.Verify("rr8---sn-abcd.googlevideo.com",ip,[ip])!;
        check(budget.Start(edge,1000,false)&&!budget.Start(edge,1001,false)&&budget.Start(sameIp,1001,false)&&
            !budget.Start(second,1002,false),"at most two independent rechecks can overlap even on a shared IP");
        budget.End(edge);budget.End(sameIp);
        check(!budget.Start(edge,1500,false)&&budget.Start(second,1500,false)&&budget.Start(extra,1500,false),
            "a failed node cannot consume the next server's recovery slot");
        budget.End(second);budget.End(extra);
        budget.Prune(_=>false);
        check(!budget.Start(last,1600,false)&&budget.Start(edge,46000,false),
            "expired destinations leave no identifiers and cannot reset the total recovery budget");
        budget=new();
        check(budget.Start(edge,1000,true)&&!budget.Start(second,2000,true)&&!budget.Start(sameIp,120999,true)&&
            budget.Start(sameIp,121000,true),"quiet mode retains the two-minute budget");
    }
}
