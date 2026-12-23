using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections;
using System.Resources;
namespace EchiZAP;
internal static class Offline {
    sealed class Sample(int id):IDisposable{
        internal readonly int Id=id;
        internal bool Closed;
        public void Dispose()=>Closed=true;
    }
    public static async Task Run(){
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP");
        Directory.CreateDirectory(folder);
        string log=Path.Combine(folder,"offline.log");File.WriteAllText(log,"");
        void Print(string s)=>File.AppendAllText(log,s+Environment.NewLine);
        void Check(bool success,string label){
            if(!success)throw new Exception(label);
            Print("OK "+label);
        }
        try{
            SupportTests.Run(Check);
            await UpdateTests.Run(Check);
            await DnsTests.Run(Check);
            await DiscordProbeTests.Run(Check);
            await AntigravityTests.Run(Check);
            var duplicate=Engine.BuildFor(new[]{0,0,-1},7,CaptureScope.Samples,"EchiZAP (1).exe");
            Check(duplicate.Contains("--applist=probe:\"EchiZAP (1).exe\" ")&&!duplicate.Contains("probe:EchiZAP.exe"),"duplicate download uses actual name only");
            Check(new[]{"chrome.exe","EchiZAP*,.exe","EchiZAP,chrome.exe","@app.exe","EchiZAP --debug.exe","EchiZAP.exe\n","echizap\".exe"}.All(x=>Engine.ProbeName(x)==null),"no wildcard, arbitrary process or argument injection");
            var verified=new Ranking();
            for(int i=0;i<32;i++)verified.Add(i,-2,false);
            Check(verified.ConfirmedCount==0&&verified.Select(0,true)==0,"32 unverified attempts give zero confirmed profiles");
            verified.Add(1,90,false);verified.Add(1,100,false);verified.Add(2,-1,false);
            Check(verified.ConfirmedCount==2,"count distinct engine-confirmed profiles including confirmed failures");
            Check(CaptureScope.Filter(new[]{-1,-1,-1},7)=="false","empty scope when services are off");
            Check(Engine.Build(new[]{0,0,0},0)==""&&CaptureScope.Filter(new[]{0,0,0},-1)=="false","no physical adapter means no traffic");
            var outsiders=new[]{"127.0.0.1","0.0.0.0","192.168.3.1","::1","::ffff:142.251.155.17","2a00:1450::1%12","8.8.8.8","176.114.124.24"};
            Check(CaptureScope.Video(outsiders.Select(IPAddress.Parse))=="false","untrusted DNS answers cannot add driver addresses");
            const string testHost="rr2---sn-1234-ab.googlevideo.com";
            var edgeIp=IPAddress.Parse("93.184.216.34");
            var edge=VideoNode.Verify(testHost,edgeIp,[edgeIp]);
            Check(edge!=null&&CaptureScope.Video([],[edge!])=="(remoteAddr==93.184.216.34)","ISP cache requires an exact IP");
            var newIp=IPAddress.Parse("93.184.216.35");
            var newer=VideoNode.Verify("rr3---sn-1234-ab.googlevideo.com",newIp,[newIp])!;
            Check(VideoEndpoints.Pick([edge!,newer],edge,[(testHost,edgeIp)])==newer&&
                VideoEndpoints.Pick([edge!,newer],newer,[(testHost,edgeIp),(newer.Host,newIp)])==newer&&
                VideoEndpoints.Pick([],newer,[])==null,"new media node wins and survives DNS reordering until expiry");
            Check(VideoNode.Verify(testHost,edgeIp,[])==null&&VideoNode.Verify(testHost,edgeIp,[IPAddress.Parse("93.184.216.35")])==null,"no ISP admission on missing or conflicting encrypted DNS");
            Check(new[]{"googlevideo.com","redirector.googlevideo.com","rr2---sn-1234-ab.googlevideo.com.example.org","r2---sn-1234-ab.example.com","rr2---sn-1234-ab.googlevideo.com\n","rr1---sn-@.googlevideo.com"}.All(h=>VideoNode.Verify(h,edgeIp,[edgeIp])==null),"reject unrelated or malformed video hosts");
            Check(new[]{"127.0.0.1","169.254.1.1","10.0.0.1","192.168.3.1","::1","224.0.0.1","100.65.1.2","::ffff:127.0.0.1"}.Select(IPAddress.Parse).All(ip=>VideoNode.Verify(testHost,ip,[ip])==null),"private and non-public video endpoints excluded");
            Check(VideoNode.Verify(testHost,IPAddress.Parse("142.251.155.17"),[])!=null,"Google media target on standard DNS");
            Check(CaptureScope.Filter(new[]{-1,0,-1},7)=="false","YouTube DNS failure never opens ranges");
            Check(CaptureScope.Video(new[]{"142.251.155.17","2a00:1450:4001::1","142.251.155.17"}.Reverse().Select(IPAddress.Parse))==CaptureScope.Samples,"stable DNS order and duplicate removal");
            Check(CaptureScope.Video(Enumerable.Range(1,150).Select(i=>IPAddress.Parse("142.251.155."+i))).Split("remoteAddr==").Length-1==CaptureScope.Limit,"bounded address list");
            for(int mask=1;mask<=7;mask++){
                int[] modes={(mask&1)-1,(mask>>1&1)-1,(mask>>2&1)-1};
                string gate=CaptureScope.Filter(modes,7,CaptureScope.Samples);
                var rules=Engine.Build(modes,7,CaptureScope.Samples);
                Check(!rules.Contains("--wf-tcp-in")&&!rules.Contains("--wf-udp-in")&&!rules.Contains("pl_rate")&&
                    rules.Contains("--hostlist=hosts.txt")==((mask&1)!=0)&&rules.Contains("--hostlist=youtube.txt")==((mask&2)!=0)&&
                    rules.Contains("--hostlist=tgweb.txt")==((mask&4)!=0)&&rules.Contains("--ipset=telegram.txt")==((mask&4)!=0)&&
                    rules.Split(" --new ").All(p=>p.Contains("--filter-applist=")),"only enabled app and domain rules "+mask);
                Check(Engine.Build(modes,7,CaptureScope.Samples).Contains("--wf-raw=\""+gate+"\"")&&gate.Contains("remoteAddr")&&
                    gate.Contains("162.159.128.0")==((mask&1)!=0)&&gate.Contains("remoteAddr==142.251.155.17")==((mask&2)!=0)&&
                    gate.Contains("149.154.160.0")==((mask&4)!=0),"service scope "+mask);
            }
            var asm=typeof(Offline).Assembly;
            using var resources=new ResourceReader(asm.GetManifestResourceStream("EchiZAP.g.resources")!);
            var portrait=resources.Cast<DictionaryEntry>().Single(x=>x.Key.ToString()=="portrait.png");
            using var stream=(Stream)portrait.Value!;
            Check(Convert.ToHexString(SHA256.HashData(stream))=="418B671CBFC9BA1C6DA73692D2429C9E01ED6D5FA267C68F8F2427DB011DF1DE","portrait byte-for-byte");
            stream.Position=0;AvatarTests.Run(stream,Check);
            Check(asm.GetManifestResourceNames().Count(n=>n.StartsWith("Notice/"))>=9,"bundled notices");
            Ui.En=false;Check(Catalog.Names.Length==32 && Catalog.Voices.Length==9,"RU catalog");
            Ui.En=true;Check(Catalog.Names.Length==32 && Catalog.Voices.Length==9 && Catalog.Names.Concat(Catalog.Voices).Concat(Catalog.Routes).All(s=>s.All(c=>c<1024||c>1279)),"EN catalog");
            Check(VpnRoutes.Describe(0,5,0,"").StartsWith("No VPN"),"physical route");
            Check(VpnRoutes.Describe(5,0,0,"Happ")=="VPN on · Happ","active VPN");
            Check(VpnRoutes.Describe(1,4,0,"Happ").StartsWith("VPN split"),"split routes");
            Check(VpnRoutes.Describe(0,1,1,"")=="VPN unknown","unknown route");
            Print("Windows: "+VpnRoutes.Read());
            var pause=new TunnelPause();
            Check(!pause.Update(false,true,1)&&!pause.Held&&pause.Update(true,true,10)&&pause.Held,"VPN starts automatic pause");
            Check(!pause.Update(false,true,100)&&!pause.Update(true,true,6000)&&pause.Held,"VPN quick reconnect stays paused");
            Check(!pause.Update(false,true,6500)&&!pause.Update(false,false,15000)&&pause.Held,"VPN unknown route does not resume");
            Check(!pause.Update(false,true,16000)&&!pause.Update(false,true,23999)&&pause.Update(false,true,24000)&&!pause.Held,"VPN waits eight stable seconds");
            string html="<html><script src=\"/assets/web.123abc.js\"></script></html>";
            Check(DiscordStart.Asset(html)==DiscordStart.Assets+"web.123abc.js"&&DiscordStart.Asset(html[..^7])==null,"Discord complete page required after HTTP 200");
            Check(DiscordStart.Asset(html.Replace("/assets/","https://wrong.example/assets/"))==null&&
                DiscordStart.Asset(html.Replace("123abc","../other"))==null,"Discord startup same-origin script only");
            var rule=DiscordStart.Arguments(IPAddress.Parse("162.159.135.232"),IPAddress.Parse("162.159.136.234"));
            Check(rule=="--disable-quic --host-resolver-rules=\"MAP discord.com 162.159.135.232, MAP gateway.discord.gg 162.159.136.234\"","Discord launch maps two names only");
            Check(!new[]{"127.0.0.1","192.168.3.1","162.159.140.1","::1","1.1.1.1"}.Select(IPAddress.Parse).Any(CaptureScope.IsDiscord),"Discord excludes unrelated and private addresses");
            var startupVoice=new Voice();
            var stamp=DateTime.Now;
            startupVoice.ConsumeMain("splashScreenPreload: onStateUpdate: {\"status\":\"launching\"}",stamp);
            startupVoice.Inspect(stamp.AddSeconds(20));
            Check(startupVoice.LaunchStalled&&!startupVoice.VoiceBad,"Discord stuck startup distinct from audio failure");
            startupVoice.ConsumeMain("[GatewaySocket] [READY]",stamp.AddSeconds(24));
            startupVoice.Inspect(stamp.AddSeconds(24));
            Check(!startupVoice.Launching,"Discord ready clears startup warning");
            var legacyFile=Path.GetTempFileName();
            try{
                var oldBook=new Journal{DiscordProbeVersion=1};oldBook.Sets[0].Winner=17;oldBook.Sets[0].Add(17,300,true);
                oldBook.Sets[1].Winner=12;oldBook.YouTubeProbeVersion=2;oldBook.VoiceIndex=4;
                File.WriteAllText(legacyFile,System.Text.Json.JsonSerializer.Serialize(oldBook));
                var freshBook=Journal.Read(legacyFile);
                Check(freshBook.Sets[0].Winner==22&&freshBook.Sets[0].Samples.Count==0&&freshBook.Sets[1].Winner==12&&freshBook.VoiceIndex==4,"Discord short-only rankings retired independently");
                freshBook.Sets[0].Add(22,1200,true);freshBook.Save(legacyFile);
                var restored=Journal.Read(legacyFile);
                restored.YouTubeProbeVersion=1;restored.Sets[1].Add(12,77,true);
                restored.History.Add(new Tick(Ranking.Now,1,77,true));
                File.WriteAllText(legacyFile,System.Text.Json.JsonSerializer.Serialize(restored));
                var migrated=Journal.Read(legacyFile);
                Check(migrated.YouTubeProbeVersion==2&&migrated.Sets[1].Samples.Count==0&&migrated.History.Count==0&&migrated.Sets[0].Samples.Count==1&&migrated.VoiceIndex==4,"YouTube redirector-only results retired independently");
                migrated.Sets[1].Add(5,290,true);migrated.Save(legacyFile);
                Check(Journal.Read(legacyFile).Sets[1].Samples.Count==1,"media ranking survives restart");
                Check(restored.DiscordProbeVersion==2&&restored.Sets[0].Samples.Count==1,"Discord full history survives restart");
            }finally{File.Delete(legacyFile);}
            var late=new Sample(0);
            using(var fast=await Connector.First(new[]{0,1},10,async (id,ct)=>{
                if(id==0){await Task.Delay(150);return late;}return new Sample(id);
            },default)){
                Check(fast.Id==1,"fast fallback wins");
                await Task.Delay(250);
                Check(late.Closed&&!fast.Closed,"losing socket disposed");
            }
            int started=0;
            using(var first=await Connector.First(new[]{0,1,2},40,(id,ct)=>{Interlocked.Increment(ref started);return Task.FromResult(new Sample(id));},default)){
                await Task.Delay(110);Check(started==1,"no duplicate dial when fast");
            }
            try{await Connector.First(new[]{2,3},1,(p,c)=>Task.FromException<Sample>(new IOException()),default);throw new Exception("false success");}catch(IOException){Check(true,"all routes unavailable");}
            using(var timeout=new CancellationTokenSource(30)){
                try{await Connector.First(new[]{1,2},30,async(p,c)=>{await Task.Delay(200,c);return new Sample(p);},timeout.Token);throw new Exception("not cancelled");}
                catch(OperationCanceledException){Check(true,"cancel all pending routes");}
            }
            var prefs=new Options(false,false,true,false,true,false,false);
            Check(System.Text.Json.JsonSerializer.Deserialize<Options>("{\"Tray\":false,\"Notify\":true,\"Quiet\":true}")==new Options(false,true,true,true,false),"upgrade from 2.1 keeps private defaults");
            Check(System.Text.Json.JsonSerializer.Deserialize<Options>(System.Text.Json.JsonSerializer.Serialize(prefs))==prefs,"settings round trip");
            await TelegramBridge.Bulk(Check,Print);
            Print("DONE");
        }catch(Exception e){Print("FAIL "+e);Environment.ExitCode=1;}
    }
}

internal sealed partial class TelegramBridge {
    internal static async Task Bulk(Action<bool,string> check,Action<string> print){
        using var lifetime=new CancellationTokenSource(15000);
        var ct=lifetime.Token;
        using var bridge=new TelegramBridge(new Wire("Loopback",1,IPAddress.Loopback),null);
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        using var origin=new TcpClient();
        await origin.ConnectAsync(IPAddress.Loopback,port,ct);using var up=await listener.AcceptTcpClientAsync(ct);
        using var client=new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,port,ct);using var down=await listener.AcceptTcpClientAsync(ct);
        using var server=TgUpstream.ForTest(up.GetStream());
        using var relay=new TgPipe(-2,0xdddddddd);
        using var outgoing=new TgPipe(-2,0xdddddddd);
        using var source=new TransportCipher(relay.Header,null,true);
        using var target=new TransportCipher(outgoing.Header,null,true);
        var random=RandomNumberGenerator.GetBytes(65536);
        var sw=Stopwatch.StartNew();
        var pump=bridge.Pull(down.GetStream(),outgoing.Receive,relay,server,true,ct);
        var write=Task.Run(async()=>{
            byte[] buf=new byte[random.Length];
            for(int i=0;i<512;i++){
                random.CopyTo(buf,0);source.Apply(buf);
                await origin.GetStream().WriteAsync(buf,ct);
            }
            origin.Client.Shutdown(SocketShutdown.Send);
        });
        var read=new byte[random.Length];
        for(int i=0;i<512;i++){
            await client.GetStream().ReadExactlyAsync(read,ct);target.Apply(read);
            if(!read.AsSpan().SequenceEqual(random))throw new IOException("Media changed");
        }
        await Task.WhenAll(write,pump);
        check(bridge.MediaBytes==33554432&&bridge.InBytes==bridge.MediaBytes,"32 MiB loopback media, byte comparison and counters");
        print($"Loopback {268435.456/sw.Elapsed.TotalMilliseconds:F1} Mbit/s");
    }
}
