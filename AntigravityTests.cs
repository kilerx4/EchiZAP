using System;
using System.IO;
using System.Net;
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
    internal static async Task Run(Action<bool,string> check){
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
