using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;
internal static class DiscordProbeTests {
    sealed class Site(string fault):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
            var r=new HttpResponseMessage(HttpStatusCode.OK);
            switch(req.RequestUri!.AbsolutePath){
                case "/app":
                    r.Content=new StringContent("<script src=\"/assets/web.testprobe.js\"></script>"+(fault=="html"?"":"</html>"));break;
                case "/assets/web.testprobe.js":
                    byte[] data=new byte[fault=="short"?192000:fault=="late"?11000000:512000];
                    if(fault=="different")data[^1]=1;
                    r.Content=new ByteArrayContent(data);
                    r.Content.Headers.ContentType=new(fault=="mime"?"text/html":"application/javascript");
                    if(fault=="late")r.Content.Headers.ContentLength=13632615;
                    break;
                case "/api/v10/gateway":
                    r.Content=new StringContent(fault=="api"?"{\"url\":\"wss://gateway.discord.gg.example\"}":"{\"url\":\"wss://gateway.discord.gg\"}");
                    if(fault=="limit")r.StatusCode=HttpStatusCode.TooManyRequests;
                    break;
                default:throw new InvalidOperationException();
            }
            return Task.FromResult(r);
        }
    }
    sealed class Gateway(int op,int ack):WebSocket {
        public bool Sent;
        public override WebSocketState State=>WebSocketState.Open;
        public override string? SubProtocol=>null;
        public override WebSocketCloseStatus? CloseStatus=>null;
        public override string? CloseStatusDescription=>null;
        public override void Abort(){}
        public override void Dispose(){}
        public override Task CloseAsync(WebSocketCloseStatus s,string? d,CancellationToken c)=>Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s,string? d,CancellationToken c)=>Task.CompletedTask;
        public override Task SendAsync(ArraySegment<byte> b,WebSocketMessageType type,bool end,CancellationToken ct){
            Sent=type==WebSocketMessageType.Text&&end&&Encoding.UTF8.GetString(b)=="{\"op\":1,\"d\":null}";
            return Task.CompletedTask;
        }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b,CancellationToken ct){
            var text=Sent?"{\"op\":"+ack+"}":"{\"op\":"+op+",\"d\":{\"heartbeat_interval\":41250}}";
            int n=Encoding.UTF8.GetBytes(text,b);
            return Task.FromResult(new WebSocketReceiveResult(n,WebSocketMessageType.Text,true));
        }
    }
    internal static async Task Run(Action<bool,string> check){
        var link=new Wire("test",1,IPAddress.Loopback);
        using(var launch=DiscordProbe.Handler(link,IPAddress.Loopback,true))
        using(var background=DiscordProbe.Handler(link,IPAddress.Loopback)){
            check(launch.ConnectTimeout.TotalMilliseconds is >0 and <=2500&&
                  background.ConnectTimeout==Timeout.InfiniteTimeSpan,"Discord startup bounds TLS per address without reducing full check budget");
        }
        var success=new Report(new(450),new(246),"","",true){Full=true};
        var failure=success with{Data=new(-1,"WS timeout")};
        check(DiscordStart.AcceptCheck(41,42,success)&&DiscordStart.AcceptCheck(41,41,failure)&&
              !DiscordStart.AcceptCheck(41,42,failure)&&!DiscordStart.AcceptCheck(41,42,success with{Full=false})&&
              !DiscordStart.AcceptCheck(41,42,success with{Verified=false})&&!DiscordStart.AcceptCheck(41,0,success)&&
              !DiscordStart.AcceptCheck(0,42,success),"preserve only verified full Discord successes across a video filter refresh");
        var hints=new DiscordAddressHints();
        IPAddress[] addresses={IPAddress.Parse("162.159.135.232"),IPAddress.Parse("162.159.136.232")};
        hints.Remember(link,22,false,addresses[1],true,100);
        check(hints.Order(link,22,false,addresses,101).SequenceEqual(addresses.Reverse())&&
              hints.Order(link,22,false,[addresses[0]],101).Length==1,"Discord verified IP preferred only while in DNS");
        check(hints.Order(link,22,true,addresses,101)[0]==addresses[0]&&hints.Order(link,21,false,addresses,101)[0]==addresses[0]&&
              hints.Order(link with{Index=2},22,false,addresses,101)[0]==addresses[0]&&
              hints.Order(link,22,false,addresses,600101)[0]==addresses[0],"Discord launch hints scoped by role, profile, adapter and expiry");
        hints.Remember(link,22,false,addresses[1],false,102);
        check(hints.Order(link,22,false,addresses,103)[0]==addresses[0],"Discord failed launch hint retires immediately");
        async Task<Sample> Test(string fault){
            using var http=new HttpClient(new Site(fault));
            return await DiscordProbe.Download(http,default);
        }
        check((await Test("")).Ok,"Discord full HTML script API");
        foreach(var error in new[]{"html","short","late","different","mime","api","limit"})
            check(!(await Test(error)).Ok,"Discord rejects "+error);
        check((await Test("")).Ok,"Discord repeated digest OK");
        check(await DiscordProbe.Exchange(new Gateway(10,11),default),"Discord Hello heartbeat ACK");
        check(!await DiscordProbe.Exchange(new Gateway(10,9),default),"Discord rejects missing ACK");
        check(!await DiscordProbe.Exchange(new Gateway(0,11),default),"Discord rejects missing Hello");
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        try{await DiscordProbe.Digest(new MemoryStream(new byte[400000]),cts.Token);check(false,"cancellation");}
        catch(OperationCanceledException){check(true,"Discord cancels active transfer");}
        long now=Ranking.Now;
        Report Sim(int ms,bool full=true,bool verified=true)=>new Report(new(ms),new(1),"Download","ACK",verified){Full=full};
        var a=new Ranking();
        a.RecordDiscord(0,Sim(-1),true);
        for(int i=0;i<20;i++)a.RecordDiscord(0,Sim(20,false),true);
        a.RecordDiscord(0,Sim(20,true,false),true);
        a.RecordDiscord(0,Sim(-1) with{Front=new(-1,"HTTP 429")},true);
        check(a.DiscordStats(0,now) is {Last:-1,Count:1,Streak:1},"Discord short success cannot hide failure");
        check(!Sim(1429).RateLimited&&(Sim(-1) with{Front=new(-1,"HTTP 429")}).RateLimited,
            "Discord does not confuse 1429 ms with a rate limit");
        var b=new Ranking();
        foreach(int ms in new[]{1700,1750,1700})b.Add(22,ms,true);
        b.Add(17,100,false);b.Add(17,-1,false);b.Add(17,100,false);
        check(b.SelectDiscord(22,false,now)==22,"Discord stable beats intermittent fast");
        b.Add(2,450,false);
        check(b.SelectDiscord(22,false,now)==22,"Discord single pass cannot displace healthy");
        b.Add(2,495,false);
        check(b.SelectDiscord(22,false,now)==2,"Discord stable repeated faster route");
        b.Add(2,-1,true);b.Add(2,-1,true);
        check(b.SelectDiscord(2,true,now+10)==2&&b.SelectDiscord(2,false,now+60)==22,"Discord cooldown then rescue");
        var c=new Ranking();
        c.Add(1,100,false);c.Add(1,200,false);c.Add(1,4500,false);
        check(c.DiscordStats(1,now).Score>1000,"Discord slow tail affects score");
        c.Add(2,250,false);c.Add(2,260,false);
        check(c.SelectDiscord(1,false,now)==2,"Discord steadier beats jitter");
        var fail=new Ranking();
        fail.Add(22,-1,true);fail.Add(22,-1,true);
        fail.Add(2,450,false);fail.Add(2,-1,false);
        fail.Add(9,-2,false);
        check(fail.SelectDiscord(22,true,now)==22,"Discord excludes failed or unverified backup");
        fail.Add(19,1000,false);
        check(fail.SelectDiscord(22,true,now+1900)==22&&fail.SelectDiscord(22,true,now)==19,"Discord emergency requires fresh full check");
        check(new Ranking().NextDiscord(22,now)==2,"Discord starts backup search with profile 3");
        check(Enumerable.Range(1,5).All(n=>Enumerable.Range(0,n).Select(i=>DiscordProbe.Node(i,n)).Distinct().Count()==n),
            "Discord rotation visits every available endpoint");
        var survey=new Ranking();
        for(int i=0;i<31;i++){
            int profile=survey.NextDiscord(22,now);
            survey.Add(profile,-1,false);
        }
        check(survey.ConfirmedCount==31,"Discord can explore every alternative");
    }
}
