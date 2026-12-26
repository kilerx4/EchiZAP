using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

// Optional end-to-end Windows diagnostic. Both sides are owned sockets on
// loopback. No Discord account, connecting to public servers or audio capture.
internal static class VoiceLoop {
    internal static async Task Run(){
        Directory.CreateDirectory(Options.Home);
        using var log=new StreamWriter(Path.Combine(Options.Home,"voice-local.log")){AutoFlush=true};
        var sources=new List<UdpClient>();
        try{
            if(!Engine.DiagnosticMode(Environment.GetCommandLineArgs().Skip(1).ToArray())||
                Process.GetProcessesByName("winws2").Length!=0)throw new InvalidOperationException();
            var loop=IPAddress.Loopback;
            using var sink=new UdpClient(AddressFamily.InterNetwork){ExclusiveAddressUse=true};
            int port=0;
            for(int p=50050;p<=50100;p++){
                try{sink.Client.Bind(new IPEndPoint(loop,p));port=p;break;}catch(SocketException){}
            }
            if(port==0)throw new IOException();
            for(int i=0;i<18;i++){
                var source=new UdpClient(AddressFamily.InterNetwork){ExclusiveAddressUse=true};
                sources.Add(source);source.Client.Bind(new IPEndPoint(loop,0));source.Connect(loop,port);
            }
            int[] modes=[0,-1,-1];
            int link=NetworkInterface.LoopbackInterfaceIndex;
            var raw=CaptureScope.Filter(modes,link);
            string ports=string.Join(" or ",sources.Select(x=>"localPort=="+((IPEndPoint)x.Client.LocalEndPoint!).Port));
            string filter="("+raw.Replace("!loopback","loopback")+" and localAddr==127.0.0.1 and remoteAddr==127.0.0.1 and udp and remotePort=="+port+" and ("+ports+"))";
            var args=Engine.Build(modes,link).Replace(raw,filter)
                .Replace("--applist=dc:Discord.exe","--applist=dc:"+Engine.QuotedName(Engine.CurrentName))
                .Replace("--lua-init=@pulse.lua","--lua-init=pl_selftest=true --lua-init=@pulse.lua");
            if(link<=0||!args.Contains("--wf-raw=\""+filter+"\"")||
               !filter.Contains(" and loopback and ")||args.Contains("--applist=dc:Discord.exe"))
                throw new InvalidOperationException();
            Engine.Install();
            using var engine=new Engine();
            var events=new ConcurrentQueue<(int Primary,int Actual)>();
            engine.VoiceDiscovery+=(primary,actual)=>events.Enqueue((primary,actual));
            Engine.SetRules(modes,0);
            await engine.Switch(args);
            int passed=0;
            for(int i=0;i<sources.Count;i++){
                int profile=i%9+1;
                Engine.SetRules(modes,profile-1);
                var data=new byte[74];
                data[1]=1;data[3]=70;
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4),234567+i);
                if(i>=9)BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(72),50001);
                var client=sources[i];
                var expected=(IPEndPoint)client.Client.LocalEndPoint!;
                int received=0;
                events.Clear();
                for(int attempt=0;attempt<6;attempt++){
                    await client.SendAsync(data,data.Length);
                    using var limit=new CancellationTokenSource(100);
                    try{
                        while(true){
                            var packet=await sink.ReceiveAsync(limit.Token);
                            if(expected.Equals(packet.RemoteEndPoint)&&packet.Buffer.SequenceEqual(data)){received++;break;}
                        }
                    }catch(OperationCanceledException){}
                    await Task.Delay(45);
                }
                var sample=events.ToArray();
                var matched=sample.Count(e=>e.Primary==profile&&e.Actual==profile);
                log.WriteLine($"profile={profile} nonzero={i>=9} original={received}/6 applied={matched} total={sample.Length}");
                if(received==6&&matched is >=5 and <=6&&matched==sample.Length&&Engine.LastError.Length==0)passed++;
            }
            log.WriteLine($"profiles={passed}/18 loopback_only=true");
            if(passed!=18)Environment.ExitCode=2;
        }catch(Exception e){
            log.WriteLine("ERROR "+e.GetType().Name);Environment.ExitCode=1;
        }finally{foreach(var client in sources)client.Dispose();}
    }
}
