using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Transfer=EchiZAP.YouTubeRelay.Transfer;

namespace EchiZAP;
internal static class RelayRecoveryTests {
    internal static void Run(Action<bool,string> check){
        const long now=100000;
        var ip=IPAddress.Parse("93.184.216.34");
        VideoNode Node(string host,IPAddress address)=>VideoNode.Verify(host,address,[address])!;
        var a=Node("rr1---sn-1234.googlevideo.com",ip);
        var b=Node("rr2---sn-1234.googlevideo.com",ip);
        var c=Node(a.Host,IPAddress.Parse("93.184.216.35"));
        var choice=new MediaChoice();
        choice.TcpWorks(a,5,Ranking.Now);choice.Focus(a);
        int Preferred(VideoNode node)=>YouTubeRelay.Preferred(choice,node,0);
        check(Preferred(a)==5&&Preferred(b)==27&&Preferred(c)==27,
            "window profile must match both SNI and address, regardless of UI focus");

        var recovery=new YouTubeRelay.Recovery();
        YouTubeRelay.Plan Begin(VideoNode node,long time=now)=>recovery.Begin(node,recovery.Start(),time);
        var old=Begin(a);
        old.Next(9);
        var resolving=recovery.Start();
        var stream=Begin(a);
        int first=stream.Next(Preferred(a));
        choice.TcpWorks(a,13,Ranking.Now);choice.Focus(b);
        int second=stream.Next(Preferred(a)),third=stream.Next(Preferred(a));
        check(first==5&&second==27&&third==13,"one fixed profile order during ClientHello retries");
        recovery.Observe(stream,Transfer.Data,now);
        recovery.Observe(old,Transfer.NoHandshake,now+1);
        var delayed=recovery.Begin(a,resolving,now+2);
        delayed.Next(4);
        recovery.Observe(delayed,Transfer.NoHandshake,now+3);
        check(recovery.TimeoutMs(a,now+4)==1250&&recovery.Status(now+4)==1&&recovery.Status(now+12000)==0,
            "late timeouts including delayed DNS cannot cool or flag a confirmed transfer");
        check(Begin(a).Next(4)==third&&Begin(a).Next(4)==third&&Begin(b).Next(4)==4&&Begin(c).Next(4)==4,
            "parallel connections reuse the actual successful profile only on the matching node");
        check(Begin(a,now+60000).Next(4)==4,"successful window profile expires");

        recovery=new();
        void Stall(VideoNode node){
            var plan=Begin(node);
            plan.Next(27);plan.Next(null);plan.Next(null);
            recovery.Observe(plan,Transfer.NoHandshake,now);
        }
        Stall(a);
        check(recovery.TimeoutMs(a,now)==600&&recovery.TimeoutMs(b,now)==1250&&recovery.TimeoutMs(c,now)==1250&&
              Begin(a).Next(27)==YouTubeRelay.MediaPlan(27,3)&&Begin(b).Next(27)==27,
            "only the stalled SNI and IP advance and receive a shorter retry budget");
        Stall(b);
        check(recovery.Status(now)==0,"a single stall on each of two aliases is not a repeated stall");
        Stall(a);
        check(recovery.Status(now)==-1&&recovery.Status(now+15000)==0&&recovery.TimeoutMs(a,now+20000)==1250,
            "two stalls on one node have bounded warning and retry budgets");
        var restored=Begin(a);
        restored.Next(27);
        recovery.Observe(restored,Transfer.Data,now+1);
        check(recovery.Status(now+1)==1&&recovery.TimeoutMs(a,now+1)==1250&&recovery.TimeoutMs(b,now+1)==600,
            "confirmed bytes clear only that node's cooldown");

        recovery=new();
        for(int i=0;i<2;i++){
            var missed=Begin(a);
            missed.Next(27);
            recovery.Observe(missed,Transfer.AlternateUsed,now);
            recovery.Observe(Begin(b),Transfer.AlternateUsed,now);
        }
        check(recovery.TimeoutMs(a,now)<recovery.TimeoutMs(c,now)&&recovery.TimeoutMs(b,now)==1250&&
              Begin(a).Next(27)==YouTubeRelay.MediaPlan(27,2)&&recovery.Status(now)==0,
            "fallback skips the slow address next time without flagging the transfer or untried addresses");
        recovery=new();
        var manual=Begin(a);
        check(manual.Next(YouTubeRelay.Preferred(choice,a,1))==-1&&manual.Next(null)==-1,
            "manual profiles do not rotate on retry");
        recovery.Observe(manual,Transfer.Data,now);
        check(Begin(a).Next(9)==9,"manual transfer cannot select a profile for auto mode");
        var pending=Enumerable.Range(0,32).Select(id=>{
            var plan=Begin(a);plan.Next(id);return plan;
        }).ToArray();
        Parallel.For(0,pending.Length,i=>recovery.Observe(pending[i],
            i==7||i==24?Transfer.Data:i%2==0?Transfer.NoHandshake:Transfer.Stall,now+1));
        check(Begin(a).Next(9)==24&&recovery.TimeoutMs(a,now+2)==1250&&recovery.Status(now+12001)==0,
            "newest successful connection wins out-of-order completions and concurrent timeouts");
        var ordinal=Begin(c);
        check(ordinal.Next(null)==0&&ordinal.Next(null)==1,"custom dialers keep their own retry ordering");
        recovery.Observe(ordinal,Transfer.Data,now);
        check(Begin(c).Next(null)==1,"custom dialer retains its successful ordinal");
    }
}
