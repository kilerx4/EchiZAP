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
    internal int? MediaCandidate{get;init;}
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
    internal int? MediaProfile{get;init;}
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
                Check(wire.MediaCandidate is int id?wire with{Candidate=id}:wire,"https://"+node.Host+"/generate_204",node.Address);
#else
            var media=Check(wire,"https://redirector.googlevideo.com/");
#endif
            var checks=await Task.WhenAll(Check(wire,"https://www.youtube.com/generate_204"),media,Check(wire,"https://youtubei.googleapis.com/"));
            // Keep the limiting front-end result visible and the existing CDN column.
            bool api=checks[0].Ok&&(!checks[2].Ok||checks[2].Ms>=checks[0].Ms);
#if ECHIZAP_WINDOWS
            return new Report(api?checks[2]:checks[0],checks[1],api?"API":Ui.L("Сайт","Site"),
                node==null?Ui.L("Редирект","Redirect"):Ui.L("Видеосервер","Video server")){MediaChecked=node!=null,MediaProfile=node==null?null:wire.MediaCandidate??wire.Candidate};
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
internal static class Ext{
    internal static bool AnyAndDispose(this Process[] all){foreach(var p in all)p.Dispose();return all.Length>0;}
}

#endif
