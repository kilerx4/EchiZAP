using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Collections.Generic;
namespace EchiZAP;

// A single address per leg. Never splice an HTML success on one node
// together with a download from a different one. No cookies or login.
internal static class DiscordProbe {
    const string Api="https://discord.com/api/v10/gateway";
    const string Gateway="wss://gateway.discord.gg/?v=10&encoding=json";
    const int MaxScript=32*1024*1024;
    static readonly Dictionary<string,string> hashes=new();
    internal static SocketsHttpHandler Handler(Wire wire,IPAddress ip,bool launch=false)=>new(){
        UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
        // On launch one dead TCP/TLS endpoint must not consume the 18 s
        // budget for all five. Leave the script transfer budget unchanged.
        ConnectTimeout=launch?TimeSpan.FromMilliseconds(2500):Timeout.InfiniteTimeSpan,
        AutomaticDecompression=DecompressionMethods.All,
        ConnectCallback=async (ctx,ct)=>{
            if(ctx.DnsEndPoint.Port!=443||!CaptureScope.IsDiscord(ip))throw new IOException();
            return new NetworkStream(await wire.Dial(ip.ToString(),443,ct).ConfigureAwait(false),true);
        },
        PlaintextStreamFilter=(ctx,ct)=>{
            if(wire.Progress!=null)Interlocked.Increment(ref wire.Progress.Tls);
            return ValueTask.FromResult(ctx.PlaintextStream);
        }
    };
    internal static async Task<string> Digest(Stream input,CancellationToken ct,long? expected=null){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];
        int total=0,n;
        while((n=await input.ReadAsync(buffer,ct).ConfigureAwait(false))!=0){
            total+=n;
            if(total>MaxScript)throw new InvalidDataException();
            hash.AppendData(buffer,0,n);
        }
        if(total<256*1024||expected.HasValue&&total!=expected.Value)throw new InvalidDataException();
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    // Same versioned file should have identical decoded bytes. This is
    // consistency checking, not an external signature or a pinned build.
    internal static bool Consistent(string url,string digest){
        lock(hashes){
            if(hashes.TryGetValue(url,out var known))return known==digest;
            if(hashes.Count>=8)hashes.Clear();
            hashes[url]=digest;
            return true;
        }
    }
    static async Task<byte[]> Small(HttpContent body,int cap,CancellationToken ct){
        using var input=await body.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var data=new byte[cap+1];
        int n=await input.ReadAtLeastAsync(data,data.Length,false,ct).ConfigureAwait(false);
        if(n==0||n>cap)throw new InvalidDataException();
        return data[..n];
    }
    internal static bool ValidApi(byte[] data){
        try{
            using var json=JsonDocument.Parse(data);
            return json.RootElement.TryGetProperty("url",out var u)&&
                u.GetString() is "wss://gateway.discord.gg" or "wss://gateway.discord.gg/";
        }catch(Exception e) when(e is JsonException or InvalidOperationException){return false;}
    }
    internal static async Task<Sample> Download(HttpClient http,CancellationToken ct){
        var watch=Stopwatch.StartNew();
        string stage="HTML";
        try{
            string url;
            using(var page=await http.GetAsync(DiscordStart.Page,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                if(page.StatusCode!=HttpStatusCode.OK)return new(-1,"HTTP "+(int)page.StatusCode);
                var html=Encoding.UTF8.GetString(await Small(page.Content,512*1024,ct).ConfigureAwait(false));
                url=DiscordStart.Asset(html)??throw new InvalidDataException();
            }
            stage="JS";
            string digest;
            using(var asset=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                if(asset.StatusCode!=HttpStatusCode.OK)return new(-1,"HTTP "+(int)asset.StatusCode);
                if(asset.Content.Headers.ContentType?.MediaType?.Contains("javascript",StringComparison.OrdinalIgnoreCase)!=true)
                    return new(-1,"JS");
                using var input=await asset.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                digest=await Digest(input,ct,asset.Content.Headers.ContentLength).ConfigureAwait(false);
            }
            stage="API";
            using var api=await http.GetAsync(Api,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(api.StatusCode!=HttpStatusCode.OK)return new(-1,"HTTP "+(int)api.StatusCode);
            if(!ValidApi(await Small(api.Content,4096,ct).ConfigureAwait(false)))return new(-1,"API");
            if(!Consistent(url,digest))return new(-1,"JS");
            return new((int)watch.ElapsedMilliseconds);
        }catch(OperationCanceledException){return new(-1,stage+" timeout");}
        catch(Exception){return new(-1,stage);}
    }
    static async Task<JsonDocument> Message(WebSocket ws,CancellationToken ct){
        var buf=new byte[8192];int used=0;
        while(used<buf.Length){
            var frame=await ws.ReceiveAsync(buf.AsMemory(used),ct).ConfigureAwait(false);
            if(frame.MessageType!=WebSocketMessageType.Text)throw new IOException();
            used+=frame.Count;
            if(frame.EndOfMessage)return JsonDocument.Parse(buf.AsMemory(0,used));
        }
        throw new InvalidDataException();
    }
    internal static async Task<bool> Exchange(WebSocket ws,CancellationToken ct){
        using var hello=await Message(ws,ct).ConfigureAwait(false);
        var e=hello.RootElement;
        if(e.GetProperty("op").GetInt32()!=10||e.GetProperty("d").GetProperty("heartbeat_interval").GetInt32()<=0)return false;
        await Task.Delay(Random.Shared.Next(200,551),ct).ConfigureAwait(false);
        await ws.SendAsync("{\"op\":1,\"d\":null}"u8.ToArray().AsMemory(),WebSocketMessageType.Text,true,ct).ConfigureAwait(false);
        using var ack=await Message(ws,ct).ConfigureAwait(false);
        return ack.RootElement.GetProperty("op").GetInt32()==11;
    }
    static async Task<Sample> Heartbeat(Wire wire,IPAddress ip,CancellationToken ct,bool launch){
        var sw=Stopwatch.StartNew();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(8500);
        using var http=new HttpMessageInvoker(Handler(wire,ip,launch));
        using var ws=new ClientWebSocket();
        try{
            await ws.ConnectAsync(new Uri(Gateway),http,deadline.Token).ConfigureAwait(false);
            if(!await Exchange(ws,deadline.Token).ConfigureAwait(false))return new(-1,"WS ACK");
            var result=new Sample((int)sw.ElapsedMilliseconds);
            try{await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",deadline.Token).ConfigureAwait(false);}catch{}
            return result;
        }catch(OperationCanceledException){return new(-1,"WS timeout");}
        catch(Exception){return new(-1,"WS ACK");}
    }
    internal static async Task<(Sample Sample,bool Verified)> Leg(Wire wire,int profile,IPAddress ip,bool gateway,CancellationToken ct,bool launch=false){
        var w=wire with{Candidate=profile,Ports=new(),Progress=new()};
        long start=Environment.TickCount64;
        Sample sample;
        if(gateway)sample=await Heartbeat(w,ip,ct,launch).ConfigureAwait(false);
        else{
            using var http=new HttpClient(Handler(w,ip,launch)){DefaultRequestVersion=HttpVersion.Version20,
                DefaultVersionPolicy=HttpVersionPolicy.RequestVersionOrLower,Timeout=TimeSpan.FromSeconds(15)};
            http.DefaultRequestHeaders.UserAgent.ParseAdd("EchiZAP/2.0");
            sample=await Download(http,ct).ConfigureAwait(false);
        }
        await Task.Delay(90).ConfigureAwait(false);
        bool verified=!w.Ports.IsEmpty&&w.Ports.All(p=>Engine.Seen(p,start));
        if(verified&&!ct.IsCancellationRequested&&sample.Error!="HTTP 429")
            DiscordStart.Recent.Remember(wire,profile,gateway,ip,sample.Ok,Environment.TickCount64);
        return (sample,verified);
    }
    // Visit widely separated addresses early, without baking specific IPs into the ranking.
    internal static int Node(int round,int count)=>count==5?(round%5)*3%5:round%count;
    internal static async Task<Report> Run(Wire link,int id,int round,CancellationToken stop){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(18000);
        async Task<(Sample Sample,bool Verified)> Check(bool gate){
            try{
                var ips=await DiscordStart.Addresses(gate?"gateway.discord.gg":"discord.com",limit.Token).ConfigureAwait(false);
                if(ips.Length!=0)return await Leg(link,id,ips[Node(round,ips.Length)],gate,limit.Token).ConfigureAwait(false);
            }catch{}
            return (new Sample(-1,"DNS"),false);
        }
        var pair=await Task.WhenAll(Check(false),Check(true)).ConfigureAwait(false);
        return new Report(pair[0].Sample,pair[1].Sample,Ui.L("Загрузка","Download"),"ACK",
            !stop.IsCancellationRequested&&pair.All(x=>x.Verified)){Full=true};
    }
}
