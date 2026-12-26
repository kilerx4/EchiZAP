using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal sealed class Antigravity : IDisposable {
    static readonly HashSet<string> hosts=new(StringComparer.OrdinalIgnoreCase){
        "daily-cloudcode-pa.googleapis.com","aicode.googleapis.com","cloudcode-pa.googleapis.com",
        "oauth2.googleapis.com","accounts.google.com","generativelanguage.googleapis.com",
        "www.googleapis.com","antigravity.google","people.googleapis.com","userinfo.googleapis.com",
        "openidconnect.googleapis.com","www.gstatic.com","lh3.googleusercontent.com","clients6.google.com",
        "antigravity-pa.googleapis.com","oauth2.google.com","play.googleapis.com","cloudresourcemanager.googleapis.com",
        "aiplatform.googleapis.com","firebaseremoteconfig.googleapis.com","firebaseinstallations.googleapis.com",
        "content.googleapis.com","apis.google.com","antigravity.google.com"
    };
    internal static string? Target(string request){
        var line=request.Split(' ');
        if(line.Length!=3||line[0]!="CONNECT"||line[2] is not ("HTTP/1.1" or "HTTP/1.0")||
            !line[1].EndsWith(":443",StringComparison.Ordinal))return null;
        var name=line[1][..^4].ToLowerInvariant();
        return hosts.Contains(name)||AntigravityRoutes.Accepts(name)?name:null;
    }

    readonly CancellationTokenSource life=new();
    readonly TcpListener listener=new(IPAddress.Loopback,0){ExclusiveAddressUse=true};
    int connections;
    readonly Func<int,int,bool> owns;
    readonly Func<string,CancellationToken,Task<Socket>> connect;
    internal readonly int Port;
    int replies,failures,stopped;
    internal bool Active=>Volatile.Read(ref stopped)==0;
    internal int Replies=>Volatile.Read(ref replies);
    internal int Failures=>Volatile.Read(ref failures);

    internal Antigravity(Func<int,int,bool> owner,Func<string,CancellationToken,Task<Socket>> dial){
        owns=owner;connect=dial;
        listener.Start(64);
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        var ct=life.Token;
        _=Task.Run(()=>Serve(ct));
    }

    readonly AntigravityRoutes? routes;
    internal bool Smart=>routes!=null;
    internal string ProviderName=>routes?.LastProvider??"";
    internal Antigravity(Func<int,int,bool> owner,AntigravityRoutes smart):this(owner,smart.Open){routes=smart;}
    internal static Antigravity Start(bool smart=false){
        if(!File.Exists(AntigravityLaunch.App))throw new FileNotFoundException();
        foreach(var p in Process.GetProcessesByName("Antigravity")){
            using(p)if(!p.HasExited)throw new InvalidOperationException();
        }
        var relay=smart?new Antigravity(AntigravityLaunch.Owns,new AntigravityRoutes()):
            new Antigravity(AntigravityLaunch.Owns,Dial);
        try{
            var child=AntigravityLaunch.Start(relay.Port);
            _=relay.Watch(child);
            return relay;
        }catch{relay.Dispose();throw;}
    }
    async Task Watch(Process child){
        using(child)try{await child.WaitForExitAsync(life.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        finally{Dispose();}
    }
    internal static async Task<Socket> Dial(string host,CancellationToken ct){
        var wire=Wire.Detect()??throw new IOException();
        var ips=await SecureDns.Lookup(host,ct);
        if(ips.Length==0||!ips.All(PublicNode.Public))throw new IOException();
        var addresses=ips.Distinct().Take(3).ToArray();
        return await Connector.First(Enumerable.Range(0,addresses.Length).ToArray(),350,
            (i,token)=>wire.Dial(addresses[i].ToString(),443,token),ct);
    }
    async Task Serve(CancellationToken ct){
        try{
            while(!ct.IsCancellationRequested){
                var local=await listener.AcceptTcpClientAsync(ct);
                if(Interlocked.Increment(ref connections)>64){Interlocked.Decrement(ref connections);local.Dispose();continue;}
                _=Handle(local,ct);
            }
        }catch when(ct.IsCancellationRequested){}
        catch{Dispose();}
    }
    static async Task<string> Request(NetworkStream s,CancellationToken ct){
        var bytes=new byte[8192];
        for(int i=0;i<bytes.Length;i++){
            await s.ReadExactlyAsync(bytes.AsMemory(i,1),ct);
            if(i>=3&&bytes.AsSpan(i-3,4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(bytes,0,i+1).Split("\r\n",2)[0];
        }
        throw new IOException();
    }
    async Task Handle(TcpClient local,CancellationToken stop){
        bool authorized=false,established=false;
        string? host=null;
        IPAddress? upstreamAddress=null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        using(local)try{
            limit.CancelAfter(12000);
            var ct=limit.Token;
            local.NoDelay=true;
            var input=local.GetStream();
            host=Target(await Request(input,ct));
            authorized=owns(((IPEndPoint)local.Client.RemoteEndPoint!).Port,Port);
            if(!authorized||host==null){
                await input.WriteAsync("HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(),ct);
                return;
            }
            await input.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),ct);
            byte[] hdr=new byte[5];await input.ReadExactlyAsync(hdr,ct);
            int size=256*hdr[3]+hdr[4];
            if(hdr[0]!=22||size is <4 or >16384)return;
            var buf=new byte[5+size];hdr.CopyTo(buf,0);
            await input.ReadExactlyAsync(buf.AsMemory(5),ct);
            if(!TlsHello.MatchesHost(buf,host))return;
            using var socket=await connect(host,ct);
            upstreamAddress=(socket.RemoteEndPoint as IPEndPoint)?.Address;
            using var upstream=new NetworkStream(socket,false);
            await upstream.WriteAsync(buf,ct);
            await upstream.ReadExactlyAsync(hdr,ct);
            int responseSize=256*hdr[3]+hdr[4];
            if(hdr[0]!=22||hdr[1]!=3||responseSize is <4 or >16384)return;
            var hello=new byte[responseSize];
            await upstream.ReadExactlyAsync(hello,ct);
            if(hello[0]!=2)return;
            await input.WriteAsync(hdr,ct);
            await input.WriteAsync(hello,ct);
            established=true;
            Interlocked.Increment(ref replies);
            limit.CancelAfter(Timeout.Infinite);
            var send=input.CopyToAsync(upstream,32768,ct);
            var receive=upstream.CopyToAsync(input,32768,ct);
            await Task.WhenAny(send,receive);
            limit.Cancel();
            await Task.WhenAll(send,receive);
        }catch{}finally{
            if(authorized&&!established&&!stop.IsCancellationRequested){
                if(host!=null&&upstreamAddress!=null)routes?.Reject(host,upstreamAddress);
                Interlocked.Increment(ref failures);
            }
            Interlocked.Decrement(ref connections);
        }
    }
    public void Dispose(){
        if(Interlocked.Exchange(ref stopped,1)!=0)return;
        life.Cancel();listener.Stop();routes?.Dispose();life.Dispose();
    }
}
