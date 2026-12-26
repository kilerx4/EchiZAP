using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal static class AntigravityTests {
    const string Host="cloudcode-pa.googleapis.com";
    internal static async Task Live(){
        Directory.CreateDirectory(Options.Home);
        using var output=new StreamWriter(Path.Combine(Options.Home,"antigravity-test.log")){AutoFlush=true};
        using var relay=new Antigravity((src,dst)=>AntigravityLaunch.Owner(src,dst)==Environment.ProcessId,new AntigravityRoutes());
        using var client=new HttpClient(new SocketsHttpHandler{
            UseCookies=false,AllowAutoRedirect=false,UseProxy=true,
            Proxy=new WebProxy("http://127.0.0.1:"+relay.Port)
        }){Timeout=TimeSpan.FromSeconds(14)};
        int successes=0;
        var names=new[]{Host,"daily-cloudcode-pa.googleapis.com","aicode.googleapis.com","generativelanguage.googleapis.com"};
        foreach(var name in names){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            try{
                int before=relay.Replies;
                using var head=new HttpRequestMessage(HttpMethod.Head,"https://"+name+"/");
                using var response=await client.SendAsync(head,HttpCompletionOption.ResponseHeadersRead);
                int status=(int)response.StatusCode;
                if(relay.Replies<=before||relay.ProviderName==""||status is <200 or >=500 or 403 or 407 or 421 or 429)throw new IOException();
                output.WriteLine($"{name} {relay.ProviderName} TLS verified HEAD {status} {timer.ElapsedMilliseconds} ms");
                successes++;
            }catch(Exception e){output.WriteLine($"{name} failed {e.GetType().Name} {timer.ElapsedMilliseconds} ms");}
        }
        output.WriteLine($"Transport {successes}/{names.Length}; account and Gemini inference not tested");
        if(successes!=names.Length)Environment.ExitCode=1;
    }
    static async Task Smart(Action<bool,string> check){
        check(AntigravityRoutes.Accepts(Host)&&AntigravityRoutes.Accepts("daily-cloudcode-pa.googleapis.com")&&
            new[]{"accounts.google.com","oauth2.googleapis.com","www.googleapis.com","google.com","youtube.com",Host+".evil",Host+":443","evil"+Host}.All(n=>!AntigravityRoutes.Accepts(n)),
            "SmartDNS only for exact Antigravity APIs, no sign-in or shared sites");
        check(new[]{"127.0.0.1","169.254.169.254","10.0.0.1","192.168.1.1","::1","8.47.69.0","142.250.1.1"}.All(s=>!AntigravityRoutes.Candidate(IPAddress.Parse(s))),
            "SmartDNS rejects private, link-local, direct Google and placeholder addresses");
        var wire=new Wire("test",1,IPAddress.Loopback);
        var ip1=IPAddress.Parse("93.184.216.34");
        var ip2=IPAddress.Parse("93.184.216.35");
        int queries=0,probes=0,dials=0;
        DnsPool.Server Test(string label,IPAddress address)=>new(label,(h,t,c)=>{
            if(h!=Host||t!=1)throw new Exception("Query scope");
            Interlocked.Increment(ref queries);
            return Task.FromResult(new DnsMessage.Answer([address],45));
        });
        Task<Socket> Dial(Wire w,IPAddress ip,CancellationToken cancel){
            Interlocked.Increment(ref dials);
            return Task.FromResult(new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp));
        }
        Task Validate(Wire w,string h,IPAddress address,CancellationToken c){
            Interlocked.Increment(ref probes);
            if(!address.Equals(ip2))throw new IOException("TLS unavailable");
            return Task.CompletedTask;
        }
        using var stop=new CancellationTokenSource(5000);
        using var smart=new AntigravityRoutes([Test("first",ip1),Test("backup",ip2)],Validate,Dial);
        try{using var unexpected=await smart.OpenSmart(wire,"accounts.google.com",stop.Token);throw new Exception("Scope");}
        catch(IOException){check(queries==0,"SmartDNS blocked before querying an authentication endpoint");}
        using(var success=await smart.OpenSmart(wire,Host,stop.Token))
            check(queries==2&&probes==2&&dials==1&&smart.LastProvider=="backup","SmartDNS verifies the fallback before forwarding");
        using(var reuse=await smart.OpenSmart(wire,Host,stop.Token))
            check(queries==2&&probes==2&&dials==2,"SmartDNS reuses only a verified choice on the same adapter");
        using(var changed=await smart.OpenSmart(wire with{Index=2},Host,stop.Token))
            check(probes==4&&dials==3,"SmartDNS link change requires a new certificate probe");
        smart.Reject(Host,ip2);
        using(var retry=await smart.OpenSmart(wire with{Index=2},Host,stop.Token))
            check(probes==6&&dials==4,"SmartDNS evicts a failed upstream");
        using var blocked=new AntigravityRoutes([Test("local",IPAddress.Loopback)],Validate,Dial);
        try{using var unexpected=await blocked.OpenSmart(wire,Host,stop.Token);throw new Exception("Private address");}
        catch(IOException){check(probes==6&&dials==4,"No direct fallback or private connection on SmartDNS failure");}
    }
    internal static async Task Run(Action<bool,string> check){
        await Smart(check);
        string Line(string host)=>"CONNECT "+host+":443 HTTP/1.1";
        foreach(string host in new[]{"127.0.0.1","[::1]","www.google.com","avito.ru","mail.google.com",
            "drive.google.com",Host+".evil",Host+"@example.org","*.googleapis.com","evil"+Host,Host+":80"})
            if(Antigravity.Target(Line(host))!=null)throw new IOException("Host scope");
        check(Antigravity.Target(Line(Host.ToUpperInvariant()))==Host&&Antigravity.Target(Line("oauth2.googleapis.com"))!=null&&
            Antigravity.Target("CONNECT "+Host+":80 HTTP/1.1")==null&&Antigravity.Target("GET "+Host+":443 HTTP/1.1")==null,
            "Antigravity exact CONNECT scope and port");
        check(AntigravityLaunch.AllowedPath(AntigravityLaunch.App)&&AntigravityLaunch.AllowedPath(AntigravityLaunch.Backend)&&
            !AntigravityLaunch.AllowedPath(null)&&!AntigravityLaunch.AllowedPath("Antigravity.exe")&&
            !AntigravityLaunch.AllowedPath(AntigravityLaunch.App+".bak"),"Antigravity installed paths only");
        using var limit=new CancellationTokenSource(12000);
        var ct=limit.Token;
        using var target=new TcpListener(IPAddress.Loopback,0);
        target.Start();
        int calls=0;
        async Task<Socket> Dial(string host,CancellationToken cancel){
            Interlocked.Increment(ref calls);
            if(host!=Host)throw new IOException();
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(target.LocalEndpoint,cancel);
            return socket;
        }
        async Task<NetworkStream> Request(Antigravity relay,int status,string host=Host){
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback,relay.Port,ct);
            var stream=new NetworkStream(socket,true);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(Line(host)+"\r\n\r\n"),ct);
            var expected=Encoding.ASCII.GetBytes(status==200?"HTTP/1.1 200 Connection Established\r\n\r\n":"HTTP/1.1 403");
            var data=new byte[expected.Length];await stream.ReadExactlyAsync(data,ct);
            if(!data.AsSpan().SequenceEqual(expected))throw new IOException("CONNECT status");
            return stream;
        }
        using(var locked=new Antigravity(AntigravityLaunch.Owns,Dial))
        using(var denied=await Request(locked,403))check(calls==0,"Antigravity rejects unrelated Windows process");
        using var relay=new Antigravity((src,dst)=>AntigravityLaunch.Owner(src,dst)==Environment.ProcessId,Dial);
        using(var denied=await Request(relay,403,"www.avito.ru"))check(calls==0,"Antigravity rejects unrelated domain");
        using(var other=await Request(relay,200)){
            using var ssl=new SslStream(other);
            try{
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="www.google.com"},ct);
                throw new Exception("SNI accepted");
            }catch(IOException){}catch(AuthenticationException){}
            check(calls==0&&!target.Pending(),"Antigravity rejects mismatched TLS name before dialing");
        }
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req=new CertificateRequest("CN="+Host,key,HashAlgorithmName.SHA256);
        using var tmp=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(10));
        using var cert=new X509Certificate2(tmp.Export(X509ContentType.Pfx));
        async Task Serve(){
            using var incoming=await target.AcceptTcpClientAsync(ct);
            using var tls=new SslStream(incoming.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert},ct);
            byte[] data=new byte[4];
            await tls.ReadExactlyAsync(data,ct);
            if(!data.AsSpan().SequenceEqual("ping"u8))throw new IOException();
            await tls.WriteAsync("pong"u8.ToArray(),ct);
        }
        var work=Serve();
        using var conn=await Request(relay,200);
        using var client=new SslStream(conn,false,(_,peer,_,_)=>cert.Equals(peer));
        await client.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=Host},ct);
        await client.WriteAsync("ping"u8.ToArray(),ct);
        byte[] answer=new byte[4];
        await client.ReadExactlyAsync(answer,ct);
        await work;
        check(answer.AsSpan().SequenceEqual("pong"u8)&&calls==1&&relay.Replies==1&&relay.Failures==2,
            "Antigravity local TLS round trip, one upstream, separate counters");
        relay.Dispose();relay.Dispose();
        using var after=new TcpClient();
        try{await after.ConnectAsync(IPAddress.Loopback,relay.Port,ct);throw new IOException("Proxy stayed open");}
        catch(SocketException){}
        check(!relay.Active,"Antigravity shutdown releases listener");
    }
}
