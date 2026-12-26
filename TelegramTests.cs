using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

internal static class TelegramTests {
    internal static async Task Run(Action<bool,string> check){
        check(TelegramBridge.WarmLifetime(-2)==1500&&TelegramBridge.WarmLifetime(-4)==1500&&
              TelegramBridge.WarmLifetime(2)==14000,"Telegram media spares are reserved for bursts, chat pool unchanged");
        var wire=new Wire("Loopback",1,IPAddress.Loopback);
        using var bridge=new TelegramBridge(wire,null);
        check(!bridge.RecentFailure&&bridge.LastFailed==0,"Telegram fresh relay starts with no failed DC");
        var media=bridge.Plan(-4,2);
        check(media.Where(x=>x.Path<4).SequenceEqual(bridge.Plan(-4,0))&&
              media[0]==(1,0)&&media[1]==(0,120)&&media.Single(x=>x.Path==4).Delay>120,
              "Telegram public pool never delays direct media alternatives");
        check(bridge.Plan(2,2).All(x=>x.Path!=1)&&bridge.Plan(1,2).All(x=>x.Path<4),
              "Telegram main DC skips duplicate media name and limits public candidates");
        bridge.Remember(-4,0,false);
        bridge.Remember(4,0,true);
        check(bridge.Plan(-4,0)[0].Path==1&&bridge.Plan(4,0)[0].Path==0,
              "Telegram media failure leaves the chat route healthy");
        foreach(var p in new[]{1,2,3})bridge.Remember(-4,p,false);
        check(bridge.Plan(-4,2).Any(x=>x==(4,0)),"Telegram known direct failures start public fallback immediately");
        bridge.Update(wire,3);
        check(bridge.Plan(-4,2)[0].Path==3&&bridge.Plan(-4,2).All(x=>x.Path<4),
              "Telegram manual route excludes public proxies");
        bridge.Update(wire,0);
        bridge.Remember(-2,1,true,3137);
        check(bridge.Plan(-2,0)[0].Path==0&&bridge.Known(-2,1,true),
              "Telegram slow media response changes the next path without marking a healthy endpoint dead");
        bridge.Remember(-2,0,false);
        check(bridge.Plan(-2,0)[0].Path==1,"Telegram slow media is retained when the other WS route failed");
        bridge.Remember(-2,1,true);
        bridge.Update(wire with{Index=2},0);
        check(!bridge.Known(-2,1,true),"Telegram revalidates routes when physical link changes");
        const long now=1500;
        NodeState Node(string host,int dc2,int dc4){
            var n=new NodeState{Node=new PublicNode(host,443,new string('0',32))};
            n.Measured(dc2,dc4);n.Update(now,Math.Max(dc2,dc4),6,true);
            return n;
        }
        var a=Node("a.example.org",100,1100);
        var b=Node("b.example.org",350,170);
        NodeState[] pool={a,b};
        check(Community.Rank(pool,2,now)[0]==a.Node&&Community.Rank(pool,4,now)[0]==b.Node,
              "Telegram ranks public nodes by the requested DC");
        check(a.Ready(2,now)&&!a.Ready(-2,now),"Telegram media requires separate service confirmation");
        a.Confirmed(-2,now);
        check(a.Ready(-2,now)&&!a.Ready(-2,now+300),"Telegram media tickets expire");
        a.Reject(-2,now);
        check(Community.Rank(pool,-2,now).SequenceEqual(new[]{b.Node})&&a.Ready(2,now)&&a.Ready(4,now),
              "Telegram public media failure preserves both chat DCs");
        a.Confirmed(-4,now);a.Reject(4,now);
        check(a.Ready(-4,now)&&!a.Eligible(4,now)&&a.Eligible(4,now+25)&&!a.Ready(4,now+25),
              "Telegram public chat backoff preserves media and requires fresh service proof");
        check(!a.Ready(2,now+300)&&a.Eligible(2,now+300),"Telegram stale public confirmation requires recheck");
        check(Community.Rank(pool,2,now+5400).Length==0&&Community.Rank(pool,3,now).Length==0,
              "Telegram public selection rejects stale or unsupported targets");
        b.Mask=0;
        check(Community.Recheck(pool,now+1,false).SequenceEqual(new[]{b.Node})&&Community.Rank(pool,4,now+1).Length==0,
              "Telegram freshly restored public nodes are rechecked immediately without being trusted");
        await ForwardTests(bridge,check);
        await RouteTests(wire,check);
    }

    // Both sides use loopback and generated bootstrap requests. The fake DC
    // echoes only the fields checked by BridgeTests, without a Telegram login.
    static async Task RouteTests(Wire wire,Action<bool,string> check){
        using var lifetime=new CancellationTokenSource(10000);
        var ct=lifetime.Token;
        var jobs=new ConcurrentBag<Task>();
        var packets=new ConcurrentBag<(short Dc,int Path,string Nonce)>();
        async Task Serve(TcpClient client,int path){
            using(client){
                var stream=client.GetStream();
                var header=new byte[64];
                // A losing, unused client socket closes before the header.
                if(await stream.ReadAsync(header.AsMemory(0,1),ct)==0)return;
                await stream.ReadExactlyAsync(header.AsMemory(1),ct);
                using var receive=new TransportCipher(header,null,false);
                using var send=new TransportCipher(header,null,true);
                receive.Apply(header);
                short dc=BitConverter.ToInt16(header,60);
                var packet=new byte[44];
                await stream.ReadExactlyAsync(packet,ct);receive.Apply(packet);
                packets.Add((dc,path,Convert.ToHexString(packet.AsSpan(28,16))));
                if(dc==-4&&path==0)return;
                BitConverter.GetBytes(0x05162463u).CopyTo(packet,24);
                if(dc==-2&&path==1)packet[28]^=1;
                send.Apply(packet);
                await stream.WriteAsync(packet,ct);
            }
        }
        async Task<TgUpstream> Open(Wire link,int id,bool media,int path,CancellationToken cancel){
            if(!link.SameLink(wire)||path>1)throw new IOException();
            using var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try{
                await socket.ConnectAsync(listener.LocalEndpoint,cancel);
                jobs.Add(Serve(await listener.AcceptTcpClientAsync(cancel),path));
                return TgUpstream.ForTest(new NetworkStream(socket,true),path);
            }catch{socket.Dispose();throw;}
        }
        using var bridge=new TelegramBridge(wire,null){OpenDirect=Open};
        bridge.Remember(-4,0,true);
        bool closed=false;
        try{await BridgeTests.ThroughLoopback(bridge,-4,ct);}
        catch(IOException){closed=true;}
        check(closed&&bridge.LastFailed==-4&&bridge.Known(-4,0,false)&&packets.Count==1,
              "Telegram dropped media packet is not replayed on another route");
        await BridgeTests.ThroughLoopback(bridge,4,ct);
        check(bridge.LastFailed==-4&&bridge.Known(4,0,true),
              "Telegram chat success does not hide a media failure");
        await BridgeTests.ThroughLoopback(bridge,-4,ct);
        check(!bridge.RecentFailure&&bridge.Preferred(-4)==1&&bridge.Known(-4,1,true),
              "Telegram next client connection recovers via the other media route");
        await BridgeTests.ThroughLoopback(bridge,-2,ct);
        check(bridge.Known(-2,1,false)&&bridge.Preferred(-2)==0&&packets.Count(x=>x.Dc==-2&&x.Path==1)==1,
              "Telegram handshake with an invalid service reply does not win");
        await Task.WhenAll(jobs).WaitAsync(ct);
        check(packets.Select(x=>x.Nonce).Distinct().Count()==packets.Count,
              "Telegram disposable probes and client messages use separate packets");
    }

    static async Task ForwardTests(TelegramBridge bridge,Action<bool,string> check){
        using var lifetime=new CancellationTokenSource(10000);
        var ct=lifetime.Token;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        foreach(var scenario in new[]{"idle","timeout","closed","received"}){
            using var origin=new TcpClient();
            await origin.ConnectAsync(IPAddress.Loopback,port,ct);
            using var up=await listener.AcceptTcpClientAsync(ct);
            using var local=new TcpClient();
            await local.ConnectAsync(IPAddress.Loopback,port,ct);
            using var down=await listener.AcceptTcpClientAsync(ct);
            using var upstream=TgUpstream.ForTest(up.GetStream());
            using var relay=new TgPipe(-2,0xdddddddd);
            using var downstream=new TgPipe(-2,0xdddddddd);
            using var client=new TgPipe(-2,0xdddddddd);
            using var fromClient=new TransportCipher(client.Header,null,false);
            fromClient.Apply(new byte[64]);
            int replies=0;
            var forwarding=bridge.Forward(down.GetStream(),fromClient,downstream.Receive,relay,upstream,
                0xdddddddd,true,ct,_=>Interlocked.Increment(ref replies),160);
            if(scenario=="idle"){
                await Task.Delay(250,ct);
                check(!forwarding.IsCompleted,"Telegram idle socket has no first-packet deadline");
                local.Client.Shutdown(SocketShutdown.Send);
                check(await forwarding.WaitAsync(ct),"Telegram local close does not penalize the server");
                continue;
            }
            byte[] frame={4,0,0,0,1,2,3,4};
            client.Send.Apply(frame);
            await local.GetStream().WriteAsync(frame,ct);
            var sent=new byte[8];
            await origin.GetStream().ReadExactlyAsync(sent,ct);
            if(scenario=="received"){
                await origin.GetStream().WriteAsync(sent,ct);
                await local.GetStream().ReadExactlyAsync(sent,ct);
                await Task.Delay(250,ct);
                check(!forwarding.IsCompleted&&replies==1&&origin.Available==0,
                      "Telegram first reply clears deadline and does not replay client packets");
                origin.Client.Shutdown(SocketShutdown.Send);
                check(await forwarding.WaitAsync(ct),"Telegram completed stream is healthy");
            }else{
                if(scenario=="closed")origin.Client.Shutdown(SocketShutdown.Send);
                check(!await forwarding.WaitAsync(ct)&&replies==0,"Telegram rejects a silent route on "+scenario);
            }
        }
    }
}
