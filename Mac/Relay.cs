using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace EchiZAP;

// Loopback HTTP CONNECT. Scope is enforced here as well as by the PAC file.
// TLS authenticates end-to-end in the caller, no installed CA or plaintext access.
internal sealed class Relay : IDisposable {
    static string[] Domains(string file){
        using var r=new StreamReader(typeof(Relay).Assembly.GetManifestResourceStream(file)!);
        return r.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    }
    static readonly string[][] lists={Domains("hosts.txt"),Domains("youtube.txt")};
    readonly TcpListener listener;
    readonly CancellationTokenSource life=new();
    readonly SemaphoreSlim capacity=new(128);
    readonly Wire adapter;
    readonly IPEndPoint? localFixture;
    internal int Port {get;}
    internal readonly int[] Plans=new int[2];
    internal readonly int[] Connections=new int[2];
    internal const int Count=10;
    internal string PacUrl(int service)=>"http://127.0.0.1:"+Port+(service==0?"/discord.pac":"/youtube.pac");
    internal Relay(IPEndPoint fixture):this(new Wire("fixture",1,IPAddress.Loopback)){
        if(!IPAddress.IsLoopback(fixture.Address))throw new ArgumentException();
        localFixture=fixture;
    }
    internal Relay(Wire wire,int port=0){
        adapter=wire;
        listener=new TcpListener(IPAddress.Loopback,port);
        listener.Start(96);
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        _=Serve(life.Token);
    }
    internal static int Service(string name){
        if(name.Length>253||name.Split('.').Any(part=>part.Length is 0 or >63||part[0]=='-'||part[^1]=='-'||
            part.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-')))return -1;
        return Array.FindIndex(lists,domains=>domains.Any(d=>name==d||name.EndsWith("."+d,StringComparison.Ordinal)));
    }
    internal string Pac(int service){
        var tests=lists[service].Select(d=>$"h=='{d}'||dnsDomainIs(h,'.{d}')");
        return "function FindProxyForURL(url,host){var h=host.toLowerCase();if(("+string.Join("||",tests)+
            ")&&/^(https|wss):\\/\\/[^\\/:?#]+(:443)?([\\/?#]|$)/i.test(url))return 'PROXY 127.0.0.1:"+Port+"; DIRECT';return 'DIRECT';}";
    }
    async Task Serve(CancellationToken ct){
        while(!ct.IsCancellationRequested){
            try{
                var client=await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if(!capacity.Wait(0)){client.Dispose();continue;}
                _=Run(client,ct);
            }catch when(ct.IsCancellationRequested){break;}
            catch{await Task.Delay(300).ConfigureAwait(false);}
        }
    }
    static async Task<string> Request(Stream input,CancellationToken ct){
        var b=new byte[8192];
        for(int i=0;i<b.Length;i++){
            await input.ReadExactlyAsync(b.AsMemory(i,1),ct).ConfigureAwait(false);
            if(i>=3&&b.AsSpan(i-3,4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(b,0,i+1).Split("\r\n",2)[0];
        }
        throw new IOException();
    }
    static async Task Reply(Stream s,string status,string body,CancellationToken ct){
        var b=Encoding.ASCII.GetBytes("HTTP/1.1 "+status+"\r\nConnection: close\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nCache-Control: no-store\r\nContent-Length: "+body.Length+"\r\n\r\n"+body);
        await s.WriteAsync(b,ct).ConfigureAwait(false);
    }
    // A CONNECT authority alone cannot authorize an arbitrary site sharing the same CDN.
    // Verify the exact TLS server name before opening an upstream connection.
    internal static bool MatchesHost(byte[] hello,string host){
        int pos=0;
        int Read(int n){
            if(pos+n>hello.Length)throw new InvalidDataException();
            int value=0;
            while(n-->0)value=(value<<8)|hello[pos++];
            return value;
        }
        void Skip(int n){
            if(n>hello.Length-pos)throw new InvalidDataException();
            pos+=n;
        }
        try{
            if(Read(1)!=22||Read(1)!=3)return false;
            Skip(1);
            if(Read(2)!=hello.Length-5||Read(1)!=1||Read(3)!=hello.Length-9)return false;
            Skip(34);
            Skip(Read(1));Skip(Read(2));Skip(Read(1));
            if(Read(2)!=hello.Length-pos)return false;
            bool found=false;
            while(pos<hello.Length){
                int type=Read(2),size=Read(2);
                if(type!=0){Skip(size);continue;}
                if(found||size!=5+host.Length||Read(2)!=size-2||Read(1)!=0||Read(2)!=host.Length)return false;
                int start=pos;Skip(host.Length);
                if(!Encoding.ASCII.GetString(hello,start,host.Length).Equals(host,StringComparison.OrdinalIgnoreCase))return false;
                found=true;
            }
            return found;
        }catch(InvalidDataException){return false;}
    }
    internal static int[] Cuts(int plan,byte[] record,string host){
        int pos=record.AsSpan().IndexOf(Encoding.ASCII.GetBytes(host));
        int domain=pos>5?pos+1:6;
        int mid=pos>5?pos+host.Length/2:8;
        int end=pos>5?pos+host.Length-1:8;
        int[] cuts=plan switch{
            1=>new[]{1},2=>new[]{5},3=>new[]{domain},4=>new[]{1,domain},5=>new[]{2,5,domain},
            6=>new[]{mid},7=>new[]{domain,mid,end},8=>new[]{1,5,mid},9=>new[]{1,domain,end},_=>Array.Empty<int>()
        };
        return cuts.Where(x=>x>0&&x<record.Length).Distinct().Order().ToArray();
    }
    async Task<NetworkStream> Connect(string host,CancellationToken ct){
        if(localFixture!=null){
            var s=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try{await s.ConnectAsync(localFixture,ct);return new NetworkStream(s,true);}
            catch{s.Dispose();throw;}
        }
        var ips=await Dns.GetHostAddressesAsync(host+".",AddressFamily.InterNetwork,ct);
        if(ips.Length==0||!ips.All(PublicNode.Public))throw new IOException();
        return new NetworkStream(await adapter.Dial(ips[0].ToString(),443,ct),true);
    }
    async Task Run(TcpClient local,CancellationToken stop){
        using var lifeTime=CancellationTokenSource.CreateLinkedTokenSource(stop);
        using(local)try{
            lifeTime.CancelAfter(12000);
            var ct=lifeTime.Token;
            local.NoDelay=true;
            var input=local.GetStream();
            var parts=(await Request(input,ct)).Split(' ');
            if(parts.Length==3&&parts[0]=="GET"&&parts[1] is "/youtube.pac" or "/discord.pac"){
                await Reply(input,"200 OK",Pac(parts[1]=="/discord.pac"?0:1),ct);return;
            }
            var host=parts.Length==3&&parts[0]=="CONNECT"&&parts[1].EndsWith(":443",StringComparison.Ordinal)
                ?parts[1][..^4].ToLowerInvariant():"";
            int index=Service(host);
            if(index<0){await Reply(input,"403 Forbidden","",ct);return;}
            int plan=Volatile.Read(ref Plans[index]);
            await input.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),ct);
            byte[] prefix=new byte[5];await input.ReadExactlyAsync(prefix,ct);
            int size=256*prefix[3]+prefix[4];
            if(prefix[0]!=22||prefix[1]!=3||size is <4 or >16384)return;
            var record=new byte[5+size];prefix.CopyTo(record,0);
            await input.ReadExactlyAsync(record.AsMemory(5),ct);
            if(!MatchesHost(record,host))return;
            using var remote=await Connect(host,ct);
            int start=0;
            foreach(int end in Cuts(plan,record,host)){
                await remote.WriteAsync(record.AsMemory(start,end-start),ct);
                await Task.Delay(plan>=8?85:12,ct);start=end;
            }
            await remote.WriteAsync(record.AsMemory(start),ct);
            Interlocked.Increment(ref Connections[index]);
            lifeTime.CancelAfter(Timeout.Infinite);
            var outgoing=input.CopyToAsync(remote,32768,ct);
            var incoming=remote.CopyToAsync(input,32768,ct);
            await Task.WhenAny(outgoing,incoming);
            lifeTime.Cancel();await Task.WhenAll(outgoing,incoming);
        }catch{}finally{capacity.Release();}
    }
    public void Dispose(){life.Cancel();listener.Stop();life.Dispose();}
}
