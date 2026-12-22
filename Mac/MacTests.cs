using System;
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
        using var relay=new Relay(new Wire("test",1,IPAddress.Loopback));
        Assert(Relay.Service("discord.com")==0&&Relay.Service("gateway.discord.gg")==0&&Relay.Service("r1.googlevideo.com")==1,"domain lists");
        Assert(new[]{"otherdiscord.com","discord.com.evil","127.0.0.1","bad..youtube.com","username@discord.com"}.All(x=>Relay.Service(x)<0),"host boundaries");
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false});
        var pac=await http.GetStringAsync(relay.PacUrl);
        Assert(pac.Contains("PROXY 127.0.0.1:"+relay.Port)&&pac.Contains("DIRECT"),"PAC over loopback");
        using var client=new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,relay.Port);
        await client.GetStream().WriteAsync("CONNECT localhost:443 HTTP/1.1\r\n\r\n"u8.ToArray());
        var reply=new byte[12];await client.GetStream().ReadExactlyAsync(reply);
        Assert(Encoding.ASCII.GetString(reply).EndsWith("403"),"reject out of scope CONNECT");
        var selector=new Selector();
        Assert(!selector.Update(-1,150,1)&&selector.Update(-1,155,2)&&selector.Plan==2,"two failures before failover");
        Assert(!selector.Update(150,140,3)&&selector.Plan==2,"no flapping");
        var b=Encoding.ASCII.GetBytes("123456789discord.com");
        Assert(Enumerable.Range(0,Relay.Count).Select(i=>(i>=6?"TLS":"TCP")+string.Join("-",Relay.Cuts(i,b,"discord.com"))).Distinct().Count()==Relay.Count,"ten distinct plans");
        Assert(Enumerable.Range(6,4).All(i=>Relay.Records(i,b,"discord.com").SelectMany(x=>x.Skip(5)).SequenceEqual(b.Skip(5))),"TLS reassembly");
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
