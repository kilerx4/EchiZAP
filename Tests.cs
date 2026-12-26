using System;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
namespace EchiZAP;
static class Tests{
    public static string Log=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP","test.log");
    // Only the diagnostic process can select a strategy. Do not write active.cfg,
    // start a desktop client, or persist diagnostic results in the user's rankings.
    public static async Task Links(bool extended){
        Directory.CreateDirectory(Options.Home);
        using var output=new StreamWriter(Path.Combine(Options.Home,"link-test.log")){AutoFlush=true};
        try{
            var wire=Wire.Detect()??throw new IOException("No direct adapter");
            if(System.Diagnostics.Process.GetProcessesByName("winws2").Length!=0)throw new IOException("Busy");
            Engine.Install();
            using var engine=new EngineGroup();
            var resolver=new VideoEndpoints();
            var snapshot=await resolver.Refresh(true,true);
            wire=wire with{Video=snapshot.Target};
            output.WriteLine($"mediaTarget={wire.Video!=null} scope={snapshot.Scope!="false"} browserHints={resolver.DiagnosticNodes.Length}");
            var rules=EngineGroup.Plans([0,0,-1],wire.Index,snapshot.Scope).Select(p=>
                p with{Args=p.Args.Split(" --new ")[0].Replace("--lua-init=@pulse.lua","--lua-init=pl_selftest=true --lua-init=@pulse.lua")}).ToArray();
            if(rules.Any(p=>!p.Args.EndsWith("pl_select:key=test",StringComparison.Ordinal)))throw new IOException("Non-probe profile");
            await engine.Switch(rules);
            output.WriteLine("Lua policies loaded");
            int round=0;
            foreach(var pair in new[]{(22,13),(0,0),(22,13)}){
                var dc=DiscordProbe.Run(wire,pair.Item1,round++,default);
                var yt=Probes.Matched(1,wire,pair.Item2,false);
                var checks=await Task.WhenAll(dc,yt);
                for(int i=0;i<2;i++){
                    var r=checks[i];
                    output.WriteLine($"{(i==0?"Discord":"YouTube")} profile={(i==0?pair.Item1:pair.Item2)+1} verified={r.Verified} ok={r.Ok} full={r.Full} media={r.MediaChecked} front={r.Front.Ms} data={r.Data.Ms} tls={r.Stages?.Tls} confirmed={r.Stages?.Confirmed}");
                }
                if(checks.Any(r=>r.RateLimited)){output.WriteLine("RATE LIMITED");return;}
                await Task.Delay(1500);
            }
            var nodes=resolver.DiagnosticSample(snapshot.Target);
            async Task<bool> Probe(VideoNode node,int index,int id){
                var w=wire with{Candidate=id,Ports=new(),Progress=new()};
                long before=Environment.TickCount64;
                using var bound=new System.Threading.CancellationTokenSource(2500);
                var r=await Probes.Check(w,"https://"+node.Host+"/generate_204",node.Address,bound.Token);
                await Task.Delay(100);
                bool seen=w.Ports.Any(p=>Engine.Seen(p,before));
                lock(output)output.WriteLine($"video={index} profile={id+1} google={CaptureScope.IsGoogle(node.Address)} seen={seen} TLS={w.Progress.Tls} ms={r.Ms} error={r.Error}");
                return r.Error=="HTTP 429";
            }
            if(nodes.Length>0)foreach(var id in new[]{0,13,27,5,30,15,6,31}.Concat(Enumerable.Range(0,32)).Distinct().Take(extended?32:4)){
                if((await Task.WhenAll(nodes.Select((n,i)=>Probe(n,i,id)))).Any(x=>x)){output.WriteLine("RATE LIMITED");return;}
                await Task.Delay(500);
            }
            output.WriteLine("DONE");
        }catch(Exception e){output.WriteLine("FAIL "+e.GetType().Name);Environment.ExitCode=1;}
    }
    public static async Task VerifyBest(){
        string folder=Path.GetDirectoryName(Log)!;Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"round2.log");File.WriteAllText(file,"");
        void Print(string t)=>File.AppendAllText(file,t+Environment.NewLine);
        try{
            Engine.Install();using var engine=new Engine();
            int[] current={0,15,0};Engine.SetRules(current);
            var wire=Wire.Detect()!;
            await engine.Switch(Engine.Build(current,wire.Index,await VideoEndpoints.Resolve(false)));
            string cache=Path.Combine(folder,"network-"+Catalog.Network(wire)+".json");
            var log=Journal.Read(cache);
            int[] seeds={14,15,3,1,8,2,27,29};
            foreach(int i in seeds){
                var r=await Task.WhenAll(DiscordProbe.Run(wire,i,log.Sets[0].Round(i),default),Probes.Matched(1,wire,i));
                Print($"{i+1} {r[0].Ms} {r[1].Ms} {r[0].Verified} {r[1].Verified}");
                if(r.Any(x=>x.RateLimited))break;
                log.Sets[0].RecordDiscord(i,r[0],false);
                if(r[1].MediaChecked)log.Sets[1].Add(i,r[1].Verified?r[1].Ms:-2,false);
                await Task.Delay(1500);
            }
            log.Sets[0].SelectDiscord(log.Sets[0].Winner,false,Ranking.Now);
            {
                const int n=1;
                var best=log.Sets[n].Table(32).FirstOrDefault(x=>x.Wins>=2&&x.Last>=0);
                if(best!=null)log.Sets[n].Winner=best.Id;
                Print("best 0 "+(log.Sets[0].Winner+1));
                Print("best "+n+" "+(log.Sets[n].Winner+1));
            }
            log.Save(cache);Print("DONE");
        }catch(Exception e){Print(e.ToString());}
    }
    public static async Task Bench(){
        string folder=Path.GetDirectoryName(Log)!;Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"bench.log");File.WriteAllText(file,"");
        void Print(string t)=>File.AppendAllText(file,t+Environment.NewLine);
        try{
            Engine.Install();using var engine=new Engine();
            int[] current={0,1,0};Engine.SetRules(current);
            var wire=Wire.Detect()!;
            await engine.Switch(Engine.Build(current,wire.Index,await VideoEndpoints.Resolve(false)));int pid=engine.Pid;
            Print("Engine "+pid);
            string cache=Path.Combine(folder,"network-"+Catalog.Network(wire)+".json");
            var log=Journal.Read(cache);
            for(int i=0;i<32;i++){
                var r=await Task.WhenAll(DiscordProbe.Run(wire,i,log.Sets[0].Round(i),default),Probes.Matched(1,wire,i));
                Print($"{i+1} {r[0].Ms} {r[1].Ms} {r[0].Verified} {r[1].Verified} {r[0].Detail}   {r[1].Detail}");
                if(Engine.LastError!=""){Print(Engine.LastError);Engine.LastError="";continue;}
                if(pid!=engine.Pid)throw new IOException("unexpected PID");
                if(r.Any(x=>x.RateLimited))break;
                log.Sets[0].RecordDiscord(i,r[0],false);
                if(r[1].MediaChecked)log.Sets[1].Add(i,r[1].Verified?r[1].Ms:-2,false);
                await Task.Delay(1300);
            }
            log.Sets[0].SelectDiscord(log.Sets[0].Winner,false,Ranking.Now);
            {
                const int n=1;
                var best=log.Sets[n].Table(32).FirstOrDefault(x=>x.Wins>0&&x.Last>=0);
                if(best!=null)log.Sets[n].Winner=best.Id;
            }
            log.Save(cache);
            Print("end pid "+engine.Pid);
        }catch(Exception e){Print(e.ToString());}
    }
    public static async Task Run(){
        Directory.CreateDirectory(Path.GetDirectoryName(Log)!);File.WriteAllText(Log,"");
        void Print(string s)=>File.AppendAllText(Log,s+Environment.NewLine);
        void Assert(bool b,string s){if(!b)throw new Exception(s);Print("OK "+s);}
        try{
            Engine.Install(); await DriverScopeTests.Run(Assert); var t=DateTime.Now;
            var ranks=new Ranking();
            ranks.Add(0,170,true);ranks.Add(0,160,true);ranks.Add(1,80,false);
            Assert(ranks.Select(0)==0,"keep healthy after one candidate");
            for(int j=0;j<3;j++)ranks.Add(0,-1,true);
            Assert(ranks.Select(0)==1,"switch to working backup");
            Assert(ranks.Select(1)==1,"cooldown");
            var manual=new Policy{Mode=32};Assert(manual.Effective==31,"fixed");
            manual.Mode=-1;Assert(manual.Effective==-1,"disabled");
            Assert(Catalog.Names.Length==32 && Catalog.Voices.Length==9,"catalog");
            var v=new Voice();
            v.ConsumeMain("[RTCConnection(1, default)] RTC connection state: RTC_CONNECTING => RTC_CONNECTED",t);
            v.ConsumeRtc("[default] Inbound stats for user: 1, audio ssrc: 2, packets received: 5, lost: 0, audio frames normal: 7",t);
            v.Inspect(t);Assert(v.Heard&&v.Live&&!v.Silent,"voice");
            v.ConsumeRtc("[default] Outbound audio stats packets sent: 200, packets failed to send: 0",t.AddSeconds(60));
            v.Inspect(t.AddSeconds(61));Assert(v.CanSwitch,"stalled voice");v.Switched();
            v.Inspect(t.AddSeconds(62));Assert(!v.CanSwitch,"no repeat on silence");
            var quality=new Voice();
            quality.ConsumeMain("[RTCConnection(1, default)] RTC connection state: RTC_CONNECTING => RTC_CONNECTED",t);
            for(int j=1;j<=3;j++){
                var at=t.AddSeconds(10*j);
                quality.ConsumeRtc($"[default] Inbound stats for user: 1, audio ssrc: 2, packets received: {j*80}, lost: {j*20}, audio frames normal: {j*138}",at);
                quality.ConsumeRtc($"[default] Transport stats for user: 1, rtt: {100*j} [ms]",at);
                quality.Inspect(at);
            }
            Assert(quality.Loss==20 && quality.Variation>0 && quality.Stall,"packet loss and RTT fluctuation");
            var recent=new Ranking();recent.Add(0,840,true);recent.Add(0,875,true);recent.Add(1,225,false);recent.Add(1,201,false);
            Assert(recent.Select(0)==1,"proactive promotion");
            var blocked=new Ranking();
            blocked.Add(3,120,false);blocked.Add(3,-1,false);blocked.Add(4,-2,false);
            Assert(blocked.Select(1,true)==1 && blocked.Stats(4,Ranking.Now).Count==0,"ignore failed and unverified reserve");
            var slow=new Ranking();
            slow.Add(1,2700,true);slow.Add(1,3000,true);slow.Add(4,170,false);
            Assert(slow.Select(1)==1,"two slow responses do not force switch");
            slow.Add(1,2700,true);
            Assert(slow.Select(1)==4,"three slow responses promote reserve");
            var close=new Ranking();
            for(int j=0;j<4;j++){close.Add(0,200,true);close.Add(1,174,false);}
            Assert(close.Select(0)==0,"keep profile for small speed improvements");
            var connecting=new Voice();
            connecting.ConsumeMain("[RTCConnection(1, default)] RTC connection state: DISCONNECTED => RTC_CONNECTING",t);
            connecting.Inspect(t.AddSeconds(41));
            Assert(connecting.CanSwitch && !connecting.Live && connecting.VoiceBad,"voice connection timeout before first packet");
            var mixed=new Journal();mixed.Sets[0].Add(1,125,false);
            Assert(mixed.Sets.Skip(1).All(s=>s.Samples.Count==0),"seven independent groups");
            Assert(!new Ranking().Samples.Any(),"new network has no history");
            var stale=new Ranking();stale.Samples.Add(new Tick(Ranking.Now-2000,1,1,false));
            Assert(stale.Select(0,true)==0,"ignore stale backup");
            Assert(new[]{0,1,2}.All(i=>Engine.Build(new[]{i,i,i},7)==Engine.Build(new[]{0,1,0},7)),"stable engine arguments");
            Assert(Engine.Build(new[]{-1,-1,-1},7)=="","all disabled");
            using var e=new Engine();
            var wire=Wire.Detect()??throw new Exception("No adapter");
            Print(wire.Name);Assert(wire.SameLink(wire with{Ports=new(),Candidate=5}),"network unchanged by diagnostic sockets");
            for(int i=0;i<3;i++){
                Engine.SetRules(new[]{i,i,i});var a=Engine.Build(new[]{i,i,i},wire.Index,await VideoEndpoints.Resolve(false));Assert(a.Split(" --new ").All(s=>s.Contains("--filter-applist=")),"app filters "+i);
                await e.Switch(a);Print("started "+e.Pid);
                var reports=await Task.WhenAll(Enumerable.Range(0,2).Select(n=>Probes.Matched(n,wire,i)));
                foreach(var r in reports)Print(r.Detail);
            }
            await e.Switch("");Assert(!e.Alive,"stop");
            for(int i=0;i<3;i++){var a=new[]{-1,-1,-1};a[i]=2;await Engine.Validate(Engine.Build(a,wire.Index,CaptureScope.Samples));}
            await KeepAlive(e,wire,Print);
            Print("DONE");
        }catch(Exception ex){Print(ex.ToString());}
    }

    static async Task KeepAlive(Engine e,Wire wire,Action<string> print){
        int[] current={0,3,0};
        var name=Engine.QuotedName(Engine.CurrentName);
        var a=Engine.Build(current,wire.Index,await VideoEndpoints.Resolve(false)).Replace("--applist=probe:"+name,"--applist=probe:NoPulseTest.exe").Replace("--applist=web:","--applist=web:"+name+",").Replace("--lua-init=@pulse.lua","--lua-init=pl_selftest=true --lua-init=@pulse.lua");
        Engine.SetRules(current);
        await e.Switch(a);
        int pid=e.Pid;
        int connections=0;
        using var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,ConnectCallback=async (ctx,ct)=>{
            connections++;return new NetworkStream(await wire.Dial(ctx.DnsEndPoint.Host,ctx.DnsEndPoint.Port,ct),true);
        }};
        using var web=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(6)};
        const string url="https://www.youtube.com/generate_204";
        using var response=await web.GetAsync(url);response.EnsureSuccessStatusCode();if((int)response.StatusCode!=204)throw new IOException("unexpected status");
        await Task.Delay(150);
        print("Initial selection "+Engine.Hot);
        if(Engine.Hot!="2:4")throw new IOException("wrong initial profile "+Engine.Hot);
        Engine.SetRules(new[]{14,14,1},2);await e.Switch(a);
        using var same=await web.GetAsync(url);same.EnsureSuccessStatusCode();if((int)same.StatusCode!=204)throw new IOException("unexpected status");
        if(connections!=1||pid!=e.Pid)throw new IOException("socket replaced");
        print("OK same TCP socket, HTTP 204 before and after, pid "+pid);
        using var cdn=await web.GetAsync("https://redirector.googlevideo.com/",HttpCompletionOption.ResponseHeadersRead);
        await Task.Delay(150);
        if(Engine.Hot!="2:15")throw new IOException("wrong new profile "+Engine.Hot);
        print("OK new connection selected "+Engine.Hot);
        await Task.Delay(1150);
        using var cdn2=await web.GetAsync("https://redirector.googlevideo.com/",HttpCompletionOption.ResponseHeadersRead);
        await Task.Delay(200);
        if(Engine.VideoAt==0)throw new IOException("missing Googlevideo handshake");
        print("OK outbound Googlevideo handshake, no incoming meter");
        await e.Switch("");
    }
}
