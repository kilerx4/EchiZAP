using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal record Wire(string Name,int Index,IPAddress Address)
{
    public static Wire? Detect(){
        var adapters=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray();
        foreach(var n in adapters.Where(n=>n.NetworkInterfaceType==NetworkInterfaceType.Ethernet||n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211)
          .Where(n=>!Regex.IsMatch(n.Name+" "+n.Description,"happ|xray|wintun|wireguard|vpn|hyper-v|tap-windows|virtual|tailscale|tun2socks",RegexOptions.IgnoreCase))
          .OrderBy(n=>n.NetworkInterfaceType==NetworkInterfaceType.Ethernet?0:1)){
            var pr=n.GetIPProperties();
            if(OperatingSystem.IsWindows()&&!pr.GatewayAddresses.Any(g=>g.Address.AddressFamily==AddressFamily.InterNetwork))continue;
            var addr=pr.UnicastAddresses.FirstOrDefault(x=>x.Address.AddressFamily==AddressFamily.InterNetwork && !x.Address.ToString().StartsWith("169.254."));
            if(addr!=null)return new Wire(n.Name,pr.GetIPv4Properties().Index,addr.Address);
        }
        return null;
    }
    public bool SameLink(Wire? that)=>that!=null&&that.Name==Name&&that.Index==Index&&that.Address.Equals(Address);
#if MAC_APP
    public int ProxyPort{get;init;}
#endif
#if ECHIZAP_WINDOWS
    internal VideoNode? Video{get;init;}
#endif
    public int Candidate {get;init;}=-1;
    internal ProbeProgress? Progress{get;init;}
    public System.Collections.Concurrent.ConcurrentBag<int> Ports {get;init;}=new();
    public async Task<Socket> Dial(string host,int port,CancellationToken cancel){
#if ECHIZAP_WINDOWS
        var ips=await SecureDns.Lookup(host,cancel);
#else
        var ips=IPAddress.TryParse(host,out var ip)?new[]{ip}:await Dns.GetHostAddressesAsync(host.TrimEnd('.')+".",AddressFamily.InterNetwork,cancel);
#endif
        if(!IPAddress.TryParse(host,out _)&&!ips.All(PublicNode.Public))throw new IOException("Non-public address");
        ips=ips.Distinct().Take(2).ToArray();
        if(ips.Length==0)throw new IOException(Ui.L("Нет IPv4","No IPv4"));
        if(Progress!=null)Interlocked.Increment(ref Progress.Resolved);
        // Race only TCP establishment on multi-address service probes. The client
        // sends exactly one TLS handshake and one request, on the winning socket.
        async Task<Socket> Connect(int addrIndex,CancellationToken token){
            var adr=ips[addrIndex];
            var sock=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try{
                if(OperatingSystem.IsWindows())sock.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(Index));
                if(Candidate<0)sock.Bind(new IPEndPoint(Address,0));
                else{
                    for(int i=0;;i++){
                        try{sock.Bind(new IPEndPoint(Address,49152+Random.Shared.Next(512)*32+Candidate));break;}
                        catch(SocketException)when(i<18){}
                    }
                }
                await sock.ConnectAsync(adr,port,token);
                if(((IPEndPoint)sock.LocalEndPoint!).Address.Equals(Address))return sock;
                throw new IOException(Ui.L("Другой маршрут","Route changed"));
            }catch{sock.Dispose();throw;}
        }
        Socket socket;
        if(Candidate>=0&&ips.Length>1){
            socket=await Connector.First(new[]{0,1},350,Connect,cancel);
        }else{
            try{socket=await Connect(0,cancel);}
            catch(SocketException)when(ips.Length>1){socket=await Connect(1,cancel);}
        }
        if(Candidate>=0)Ports.Add(((IPEndPoint)socket.LocalEndPoint!).Port);
        return socket;
    }
}
internal sealed class ProbeProgress {
    internal int Resolved,Tls=0;
}
internal sealed record ProbeStages(int Expected,int Resolved,int Tcp,int Confirmed,int Tls){
    internal string Hint=>Resolved==0?Ui.L("Нет адресов DNS","DNS lookup failed"):
        Tcp==0?Ui.L("Нет TCP-соединения","TCP connection failed"):
        Confirmed==0?Ui.L("TCP есть, модуль не видит проверки","TCP connected, engine missed probes"):
        Ui.L("Модуль подтвердил часть проверок","Partial engine confirmation");
}
internal record Sample(int Ms,string Error=""){
    public bool Ok=>Ms>=0;
    public string Label=>Ok?Ms+Ui.L(" мс"," ms"):Error switch{
        "JS" or "HTML" or "API" or "WS ACK"=>Error+Ui.L(" · сбой"," failed"),
        "HTML timeout" or "JS timeout" or "API timeout" or "WS timeout"=>Error.Split(' ')[0]+Ui.L(" таймаут"," timeout"),
        "timeout" or "таймаут"=>Ui.L("таймаут","timeout"),"нет связи" or "offline"=>Ui.L("нет связи","offline"),
        "no TCP" or "нет TCP"=>Ui.L("нет TCP","no TCP"),"нет ответа" or "no response"=>Ui.L("нет ответа","no response"),
        "ответ API" or "API response"=>Ui.L("ответ API","API response"),_=>Error
    };
}
internal record Report(Sample Front,Sample Data,string First,string Second,bool Verified=true){
    internal bool Full{get;init;}
    internal bool MediaChecked{get;init;}
    internal bool RateLimited=>Front.Error is "HTTP 429" or "WS 429"||Data.Error is "HTTP 429" or "WS 429";
    internal ProbeStages? Stages{get;init;}
    public bool Ok=>Front.Ok && Data.Ok;
    public int Ms=>Ok?Math.Max(Front.Ms,Data.Ms):-1;
    public string Detail=>First+"  "+Front.Label+"    ·    "+(Second is "Шлюз" or "Gateway"?Ui.L("Шлюз","Gateway"):Second)+"  "+Data.Label;
}
internal static class Probes{
    internal static async Task<Sample> Check(Wire wire,string url,IPAddress? fixedAddress=null,CancellationToken cancel=default){
        var sw=Stopwatch.StartNew();
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(cancel);cts.CancelAfter(5500);
        try{
            if(url.StartsWith("tcp:")){
                using var s=await wire.Dial(url[4..],443,cts.Token);
            }else{
#if MAC_APP
                using var handler=new SocketsHttpHandler{UseProxy=true,Proxy=new WebProxy("http://127.0.0.1:"+wire.ProxyPort),UseCookies=false,AllowAutoRedirect=false};
#else
                using var handler=new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
                    PlaintextStreamFilter=(ctx,ct)=>{
                        if(wire.Progress!=null)Interlocked.Increment(ref wire.Progress.Tls);
                        return ValueTask.FromResult(ctx.PlaintextStream);
                    },
                    ConnectCallback=async (ctx,ct)=>new NetworkStream(await wire.Dial(fixedAddress?.ToString()??ctx.DnsEndPoint.Host,ctx.DnsEndPoint.Port,ct),true)};
#endif
                using var client=new HttpClient(handler);
                using var req=new HttpRequestMessage(HttpMethod.Get,url);
                req.Headers.UserAgent.ParseAdd("EchiZAP/2.0");
                bool ws=url.StartsWith("https://gateway.");
                if(ws){
                    req.Headers.Connection.Add("Upgrade");
                    req.Headers.TryAddWithoutValidation("Upgrade","websocket");
                    req.Headers.TryAddWithoutValidation("Sec-WebSocket-Version","13");
                    req.Headers.TryAddWithoutValidation("Sec-WebSocket-Key",Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));
                }
                using var res=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,cts.Token);
                int status=(int)res.StatusCode;
                if(ws && status!=101)return new(-1,"WS "+status);
#if ECHIZAP_WINDOWS
                if(url==DiscordStart.Page){
                    if(status!=200)return new(-1,"HTTP "+status);
                    var stream=await res.Content.ReadAsStreamAsync(cts.Token);
                    var data=new byte[512*1024];
                    int n=await stream.ReadAtLeastAsync(data,data.Length,false,cts.Token);
                    if(n==data.Length||DiscordStart.Asset(Encoding.UTF8.GetString(data,0,n))==null)
                        return new(-1,Ui.L("неполная страница","incomplete page"));
                }
#endif
                // GET on the YouTube API root can validly return 405. A verified TLS
                // reply is enough here. Do not send API keys or personal requests.
                if(status>=400 && !(url=="https://redirector.googlevideo.com/"&&status is 404 or 403)
                    && !(url=="https://youtubei.googleapis.com/"&&status is 404 or 405))
                    return new(-1,"HTTP "+status);
                if(url.EndsWith("generate_204") && status!=204)return new(-1,"HTTP "+status);
                if(url.EndsWith("/gateway")){
                    var buf=new byte[512]; var stream=await res.Content.ReadAsStreamAsync(cts.Token);
                    int n=await stream.ReadAtLeastAsync(buf,buf.Length,false,cts.Token);
                    if(!Encoding.UTF8.GetString(buf,0,n).Contains("wss://"))return new(-1,Ui.L("ответ API","API response"));
                }
            }
            return new((int)sw.ElapsedMilliseconds);
        }catch(OperationCanceledException){return new(-1,Ui.L("таймаут","timeout"));}
        catch(IOException){return new(-1,Ui.L("обрыв загрузки","interrupted download"));}
        catch(HttpRequestException e){return new(-1,e.HttpRequestError switch{HttpRequestError.NameResolutionError=>"DNS",HttpRequestError.SecureConnectionError=>"TLS",_=>Ui.L("нет связи","offline")});}
        catch(SocketException){return new(-1,Ui.L("нет TCP","no TCP"));}
        catch(Exception){return new(-1,Ui.L("нет ответа","no response"));}
    }
#if !MAC_APP
    public static async Task<Report> Matched(int svc,Wire wire,int id,bool page=true){
        long before=Environment.TickCount64;
        var w=wire with{Candidate=id,Ports=new(),Progress=new()};
        var main=Measure(svc,w);
        var html=svc==0&&page?DiscordStart.CheckPage(w):null;
        var report=await main;
        if(html!=null){
            var result=await html;
            if(report.Front.Ok&&(!result.Ok||result.Ms>=report.Front.Ms))
                report=report with{Front=result,First=Ui.L("Окно","App")};
        }
        await Task.Delay(65);
        var ports=w.Ports.Distinct().ToArray();
        int expected=svc==1||html!=null?3:2;
        int confirmed=ports.Count(p=>Engine.Seen(p,before));
        return report with{Verified=confirmed>=expected,
            Stages=new(expected,w.Progress.Resolved,ports.Length,confirmed,w.Progress.Tls)};
    }
#endif
    public static async Task<Report> Measure(int svc,Wire wire){
        if(svc==1){
#if ECHIZAP_WINDOWS
            var node=wire.Video;
            var media=node==null?Check(wire,"https://redirector.googlevideo.com/"):
                Check(wire,"https://"+node.Host+"/generate_204",node.Address);
#else
            var media=Check(wire,"https://redirector.googlevideo.com/");
#endif
            var checks=await Task.WhenAll(Check(wire,"https://www.youtube.com/generate_204"),media,Check(wire,"https://youtubei.googleapis.com/"));
            // Keep the limiting front-end result visible and the existing CDN column.
            bool api=checks[0].Ok&&(!checks[2].Ok||checks[2].Ms>=checks[0].Ms);
#if ECHIZAP_WINDOWS
            return new Report(api?checks[2]:checks[0],checks[1],api?"API":Ui.L("Сайт","Site"),
                node==null?Ui.L("Редирект","Redirect"):Ui.L("Видеосервер","Video server")){MediaChecked=node!=null};
#else
            return new(api?checks[2]:checks[0],checks[1],api?"YT API":"YouTube","CDN • TLS");
#endif
        }
        var pair=svc switch{
           0=>("https://discord.com/api/v10/gateway","https://gateway.discord.gg/?v=10&encoding=json","API",Ui.L("Шлюз","Gateway")),
           _=>("https://web.telegram.org/","tcp:149.154.167.50","Web",Ui.L("ЦОД • TCP","DC • TCP"))
        };
        var s=await Task.WhenAll(Check(wire,pair.Item1),Check(wire,pair.Item2));
        return new(s[0],s[1],pair.Item3,pair.Item4);
    }
}
#if !MAC_APP
internal class Policy{
    public int Profile,Mode; // 0 auto, -1 disabled, positive manual
    public int Effective=>Mode switch{0=>Profile,-1=>-1,_=>Mode-1};
}
internal sealed class Voice{
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"discord","logs");
    sealed class Tail(string file){
        long pos=-1; DateTime created;
        public IEnumerable<string> Lines(){
            string p=Path.Combine(Folder,file); if(!File.Exists(p))yield break;
            using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var birth=File.GetCreationTimeUtc(p);
            if(f.Length<pos||pos<0||created!=birth){pos=Math.Max(0,f.Length-260000);created=birth;}
            if(f.Length==pos)yield break;
            f.Position=Math.Max(pos,f.Length-350000);
            using var reader=new StreamReader(f);
            string? line;
            while((line=reader.ReadLine())!=null)yield return line;
            pos=f.Position;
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
    DateTime unconfirmed;
    internal void Unconfirmed(){unconfirmed=routeFailed;switched=now;Inspect(now);}
    internal bool Applied(DateTime receipt,int reported,int selected)=>
        RetryRoute&&discoveryStart!=default&&discoveryStart<=routeFailed&&
        routeFailed-discoveryStart<=TimeSpan.FromSeconds(15)&&
        receipt>=discoveryStart.AddMilliseconds(-150)&&receipt<=routeFailed.AddMilliseconds(200)&&
        reported==selected+1;
    internal bool NoRoute=>!Live&&routeFailed!=default&&(now-routeFailed).TotalSeconds is >=0 and <12;
    internal bool RetryRoute=>NoRoute&&routeFailed>switched&&(now-switched).TotalSeconds>=3;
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
    static DateTime Time(string line)=>line.Length>24 && DateTime.TryParseExact(line.Substring(1,23),"yyyy-MM-dd HH:mm:ss.fff",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var t)?t:default;
    public void ConsumeMain(string line,DateTime t){
        if(line.Contains("splashScreenPreload: onStateUpdate")&&line.Contains("\"launching\""))launching=t;
        if(line.Contains("[GatewaySocket]")){
           if(line.Contains("[READY]")||line.Contains("[RESUMED]"))launching=default;
           if(line.Contains("[CONNECTED]")||line.Contains("[RESUMED]")||line.Contains("[READY]")){gateFail=default;wsErrors=0;}
           else if(line.Contains("[WS CLOSED]")||line.Contains("[CONNECT]")){
               if(gateFail==default)gateFail=t; wsErrors++;
           }
        }
        if(!line.Contains(", default)] RTC connection state:"))return;
        if(line.EndsWith("=> RTC_CONNECTING"))discoveryStart=t;
        if(line.EndsWith("=> RTC_CONNECTED")){
            routeFailed=default;Live=true;connected=t;lastRx=t;lastAudio=stats=trying=highSince=sendFailure=default;Rtt=tx=sendAtRx=failed=JitterBuffer=lossSeries=incoming=missing=0;lastLoss=default;Variation=Loss=0;counters.Clear();
        }else if(line.EndsWith("=> DISCONNECTED")||line.EndsWith("=> RTC_DISCONNECTED")){
            ended=t;Live=false;trying=default;stats=default;
        }else if(line.EndsWith("=> NO_ROUTE")){
            routeFailed=ended=t;Live=false;trying=stats=default;
        }else if(trying==default)trying=t;
    }
    internal event Action<IPEndPoint,DateTime>? Discovery;
    internal event Action<bool,int,DateTime>? DiscoveryResult;
    DateTime nativeAttempt;
    int echoes;
    DateTime streamStart,streamFailed,streamHandled;
    internal bool StreamFailure=>streamFailed!=default&&(now-streamFailed).TotalSeconds is >=0 and <12;
    internal bool TakeStreamRetry(DateTime receipt,int reported,int selected){
        if(!StreamFailure||streamFailed<=streamHandled||streamStart==default||
           streamStart>streamFailed||(streamFailed-streamStart).TotalSeconds>15||
           receipt<streamStart.AddMilliseconds(-150)||receipt>streamFailed.AddMilliseconds(200)||
           reported!=selected+1||NoRoute)return false;
        streamHandled=streamFailed;
        return true;
    }
    public void ConsumeRtc(string line,DateTime t){
        if(line.Contains(", stream)] RTC connection state: ")){
            if(line.EndsWith("=> RTC_CONNECTING")){streamStart=t;streamFailed=default;}
            else if(line.EndsWith("RTC_CONNECTING => NO_ROUTE"))streamFailed=t;
            else if(line.EndsWith("=> RTC_CONNECTED"))streamFailed=streamStart=default;
            return;
        }
        if(line.Contains("udp_socket.cpp:")&&line.Contains("TryConnect: ")){
            nativeAttempt=default;
            var match=Regex.Match(line,@"TryConnect: ([0-9.]{7,15}:[0-9]{4,5}) ");
            if(match.Success&&IPEndPoint.TryParse(match.Groups[1].Value,out var ep)&&
               PublicNode.Public(ep.Address)&&ep.Port is >=19294 and <=19344 or >=50000 and <=50100)
            {
                nativeAttempt=t;echoes=0;
                Discovery?.Invoke(ep,t);
            }
        }else if(nativeAttempt!=default&&line.Contains("udp_socket.cpp:")&&t>=nativeAttempt){
            if(line.Contains("Sending echo"))echoes++;
            bool success=line.Contains("ConnectionAttemptFinished: succeeded");
            if(success||line.Contains("ConnectionAttemptFinished: failed")){
                if((t-nativeAttempt).TotalSeconds<=10)DiscoveryResult?.Invoke(success,echoes,t);
                nativeAttempt=default;
            }else if(line.Contains("Disconnect"))nativeAttempt=default;
        }
        if(!line.Contains("[default]") || t<connected || t<=ended)return;
        // A failed discovery still emits outgoing counters and an RTT of -1.
        if(!Live){
            if(trying!=default||!line.Contains("Transport stats")||!Regex.IsMatch(line,@"rtt: [1-9]\d* "))return;
            Live=true;connected=lastRx=t;routeFailed=default;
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
                Rtt=ms;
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
        now=at; bool fresh=now-stats<TimeSpan.FromSeconds(26);
        bool waiting=trying!=default && (now-trying).TotalSeconds is >35 and <130;
        bool gate=wsErrors>1 && (now-gateFail).TotalSeconds is >30 and <150;
        Silent=Live && fresh && counters.Count>0 && (now-lastRx).TotalSeconds>=35 && tx-sendAtRx>100;
        Stall=Live && fresh && ((lossSeries>=2 && (now-lastLoss).TotalSeconds<25) || (highSince!=default && (now-highSince).TotalSeconds>25) || (now-sendFailure).TotalSeconds<24);
        VoiceBad=NoRoute || waiting || Stall || (Silent && (now-lastRx).TotalSeconds>=55 && switched<connected);
        Issue=VoiceBad || gate;
        CanSwitch=NoRoute?RetryRoute:Issue && (now-switched).TotalMinutes>2;
        Status=waiting?Ui.L("Голос · долгое подключение","Voice · connection delayed"):!Live?(trying!=default?Ui.L("Голос · подключение","Voice · connecting"):Ui.L("Вне звонка","No active call")):
            !fresh?Ui.L("Голос · нет свежих данных","Voice · no recent data"):Silent?Ui.L("Голос · нет входящих пакетов","Voice · no incoming packets"):
            (now-lastAudio).TotalSeconds<17?Ui.L("Голос · идут аудиокадры","Voice · receiving audio frames"):Ui.L("Голос · ждём речь","Voice · waiting for speech");
        if(Launching&&!Live)Status=LaunchStalled?Ui.L("Окно Discord не загрузилось","Discord window delayed"):Ui.L("Ожидание запуска Discord","Waiting for Discord");
        if(NoRoute)Status=unconfirmed==routeFailed?Ui.L("RTC · модуль не увидел UDP","RTC · engine missed UDP"):Ui.L("RTC · нет ответа UDP","RTC · no UDP response");
        if(Stall)Status=Ui.L("Голос · сбой передачи","Voice · transport error");
        if(StreamFailure&&!NoRoute)Status=Ui.L("Трансляция · нет ответа UDP","Stream · no UDP response");
        if(Live&&fresh&&Rtt>0)Status+="  /  "+Rtt+Ui.L(" мс"," ms");
    }
    public void Read(){
        var at=DateTime.Now;
        if(!Process.GetProcessesByName("Discord").AnyAndDispose()){
            Live=Issue=VoiceBad=CanSwitch=Stall=Silent=false;Status=Ui.L("Discord закрыт","Discord is closed");streamStart=streamFailed=routeFailed=launching=trying=gateFail=stats=default;wsErrors=0;return;
        }
        try{
            foreach(var l in main.Lines()){var t=Time(l);if((at-t).TotalMinutes<8)ConsumeMain(l,t);}
            foreach(var l in rtc.Lines()){var t=Time(l);if((at-t).TotalSeconds<85)ConsumeRtc(l,t);}
            Inspect(at);
        }catch{Status=Ui.L("Голос · журнал недоступен","Voice · log unavailable");Issue=VoiceBad=CanSwitch=Silent=false;}
    }
}
internal static class Ext{
    internal static bool AnyAndDispose(this Process[] all){foreach(var p in all)p.Dispose();return all.Length>0;}
}

#endif
