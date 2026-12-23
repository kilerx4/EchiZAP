using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Net.Sockets;
namespace EchiZAP;
static class MacTests {
    public static async Task Run(){
        void Assert(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("OK "+name);}
        using(var input=typeof(MacTests).Assembly.GetManifestResourceStream("Portrait.png")!)
            AvatarTests.Run(input,Assert);
        await UpdateTests.Run(Assert);
        using var relay=new Relay(new Wire("test",1,IPAddress.Loopback));
        Assert(Relay.Service("discord.com")==0&&Relay.Service("gateway.discord.gg")==0&&Relay.Service("r1.googlevideo.com")==1,"domain lists");
        Assert(new[]{"otherdiscord.com","discord.com.evil","127.0.0.1","bad..youtube.com","username@discord.com"}.All(x=>Relay.Service(x)<0),"host boundaries");
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false});
        var pac=await http.GetStringAsync(relay.PacUrl(0));
        Assert(pac.Contains("PROXY 127.0.0.1:"+relay.Port)&&pac.Contains("DIRECT"),"PAC over loopback");
        var youtube=await http.GetStringAsync(relay.PacUrl(1));
        Assert(pac.Contains("discord.com")&&!pac.Contains("youtube.com")&&youtube.Contains("youtube.com")&&!youtube.Contains("discord.com"),"separate service PACs");
        Assert(!youtube.Contains("dnsResolve")&&!youtube.Contains("google.com'")&&!youtube.Contains("googleapis.com'||dnsDomainIs(h,'.googleapis.com')"),"no DNS lookups or global Google wildcard");
        Assert(new[]{"www.avito.ru","www.googleapis.com","google.com","googleusercontent.com","dns.google","github.com","app.youtube.com.evil","t.me"}.All(x=>Relay.Service(x)<0),"shared-CDN and local services outside PAC");
        Assert(!TlsHello.MatchesHost(Array.Empty<byte>(),"discord.com"),"reject truncated ClientHello");
        using var client=new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,relay.Port);
        await client.GetStream().WriteAsync("CONNECT localhost:443 HTTP/1.1\r\n\r\n"u8.ToArray());
        var reply=new byte[12];await client.GetStream().ReadExactlyAsync(reply);
        Assert(Encoding.ASCII.GetString(reply).EndsWith("403"),"reject out of scope CONNECT");
        var selector=new Selector();
        Assert(!selector.Update(-1,150,1)&&selector.Update(-1,155,2)&&selector.Plan==2,"two failures before failover");
        Assert(!selector.Update(150,140,3)&&selector.Plan==2,"no flapping");
        var b=Encoding.ASCII.GetBytes("12345678901234567890123456789discord.com");
        Assert(Enumerable.Range(0,Relay.Count).Select(i=>string.Join("-",Relay.Cuts(i,b,"discord.com"))).Distinct().Count()==Relay.Count,"ten distinct plans");
        var first=IPAddress.Parse("1.1.1.1");
        var second=IPAddress.Parse("1.0.0.1");
        int calls=0;
        var cancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Socket> Fake(string ip,int port,CancellationToken token){
            calls++;
            if(ip==first.ToString()){
                try{await Task.Delay(Timeout.Infinite,token);}
                finally{cancelled.TrySetResult(token.IsCancellationRequested);}
            }
            if(ip!=second.ToString()||port!=443)throw new Exception();
            return new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        }
        using var limit=new CancellationTokenSource(4000);
        using var winner=await Relay.FirstAddress(new[]{first,first,second},Fake,limit.Token);
        Assert(await cancelled.Task.WaitAsync(limit.Token)&&calls==2,"slow first address cancelled, duplicate skipped");
        foreach(var bad in new[]{Array.Empty<IPAddress>(),new[]{second,IPAddress.Loopback}}){
            try{using var unexpected=await Relay.FirstAddress(bad,Fake,limit.Token);throw new Exception();}
            catch(System.IO.IOException){}
        }
        Assert(calls==2,"reject empty and mixed private answers before dialing");
        await LocalTls();
        Assert(true,"HTTPS and reply via all ten CONNECT plans");
    }
    static async Task LocalTls(){
        using var limit=new CancellationTokenSource(30000);
        var ct=limit.Token;
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req=new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256);
        using var tempCert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(10));
        using var cert=new X509Certificate2(tempCert.Export(X509ContentType.Pfx));
        using var target=new TcpListener(IPAddress.Loopback,0);
        target.Start();
        using var relay=new Relay((IPEndPoint)target.LocalEndpoint);
        // A permitted CONNECT host must not relay another SNI on a shared IP.
        using(var mismatch=new TcpClient()){
            await mismatch.ConnectAsync(IPAddress.Loopback,relay.Port,ct);
            var conn=mismatch.GetStream();
            await conn.WriteAsync("CONNECT discord.com:443 HTTP/1.1\r\n\r\n"u8.ToArray(),ct);
            await conn.ReadExactlyAsync(new byte["HTTP/1.1 200 Connection Established\r\n\r\n"u8.Length],ct);
            using var foreign=new SslStream(conn);
            try{
                await foreign.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="www.avito.ru"},ct);
                throw new Exception("Mismatched TLS host accepted");
            }catch(System.IO.IOException){}catch(System.Security.Authentication.AuthenticationException){}
            if(target.Pending())throw new Exception("Connected before SNI validation");
            Console.WriteLine("OK reject mismatched CONNECT and TLS names before dialing upstream");
        }
        async Task Serve(){
            using var local=await target.AcceptTcpClientAsync(ct);
            using var ssl=new SslStream(local.GetStream());
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert},ct);
            byte[] buf=new byte[4096];
            int n=await ssl.ReadAsync(buf,ct);
            if(!Encoding.ASCII.GetString(buf,0,n).StartsWith("GET / "))throw new Exception("HTTP request");
            await ssl.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\npass"u8.ToArray(),ct);
            await ssl.ShutdownAsync();
        }
        for(int i=0;i<Relay.Count;i++){
            relay.Plans[0]=i;
            var server=Serve();
            using var handler=new SocketsHttpHandler{UseProxy=true,Proxy=new WebProxy("http://127.0.0.1:"+relay.Port),
                SslOptions=new SslClientAuthenticationOptions{RemoteCertificateValidationCallback=(_,peer,_,_)=>cert.Equals(peer)}};
            using var client=new HttpClient(handler);
            Console.WriteLine("Testing plan "+(i+1));
            try{if(await client.GetStringAsync("https://discord.com/",ct)!="pass")throw new Exception("HTTP reply");}
            catch{if(server.IsFaulted)await server;throw;}
            await server;
        }
    }
    internal static async Task Native(){
        var w=Wire.Detect();
        if(w==null){Console.WriteLine("No physical IPv4 adapter");return;}
        using var r=new Relay(w);
        var samples=await Task.WhenAll(Enumerable.Range(0,2).Select(s=>Probes.Measure(s,w with{ProxyPort=r.Port})));
        using var tg=new TelegramBridge(w,null);
        var result=await tg.Measure();
        Console.WriteLine($"::notice title=Direct checks::Discord {samples[0].Ms}, YouTube {samples[1].Ms}, Telegram {result.Ms} ms (-1 unavailable)");
    }
    public static async Task Live(){
        var w=Wire.Detect()??throw new Exception("No network");
        using var r=new Relay(w);
        for(int i=0;i<Relay.Count;i++){
            r.Plans[0]=r.Plans[1]=i;
            var tests=await Task.WhenAll(Enumerable.Range(0,2).Select(s=>Probes.Measure(s,w with{ProxyPort=r.Port})));
            Console.WriteLine($"{i+1} {tests[0].Detail} {tests[1].Detail} connections {r.Connections[0]} / {r.Connections[1]}");
            if(tests.Any(x=>x.Detail.Contains("429")))break;
            await Task.Delay(1500);
        }
    }
}
