using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Linq;
namespace EchiZAP;
// Interoperability check: a new, unauthenticated client requests the first
// Telegram bootstrap message, verifies only its type and echoed nonce, then disconnects.
// No login, account data, authorization or further handshake.
static class BridgeTests {
    static byte[] Request(TgPipe pipe,out byte[] nonce){
        var packet=new byte[44];BitConverter.GetBytes(40).CopyTo(packet,0);
        BitConverter.GetBytes(((long)DateTimeOffset.UtcNow.ToUnixTimeSeconds()<<32)+(RandomNumberGenerator.GetInt32(1<<28)*4L)).CopyTo(packet,12);
        BitConverter.GetBytes(20).CopyTo(packet,20);
        BitConverter.GetBytes(0xbe7e8ef1u).CopyTo(packet,24);
        nonce=RandomNumberGenerator.GetBytes(16);nonce.CopyTo(packet,28);
        pipe.Send.Apply(packet);
        return packet;
    }
    static void Check(TgPipe pipe,byte[] result,byte[] nonce){
        pipe.Receive.Apply(result);
        if(BitConverter.ToUInt32(result,24)!=0x05162463u||!result.AsSpan(28,16).SequenceEqual(nonce))throw new IOException("Unexpected reply");
    }
    internal static async Task Confirm(TgUpstream up,short dc,CancellationToken cancel){
        using var pipe=new TgPipe(dc,0xdddddddd,up.ProxyKey);
        var packet=Request(pipe,out var nonce);
        await up.Write(pipe.Header,cancel);
        await up.Write(packet,cancel);
        var result=new byte[44];
        for(int pos=0;pos<result.Length;){
            int n=await up.Read(result.AsMemory(pos),cancel);
            if(n<=0)throw new EndOfStreamException();
            pos+=n;
        }
        Check(pipe,result,nonce);
    }
    internal static async Task ThroughLoopback(TelegramBridge bridge,short dc,CancellationToken cancel){
        using var local=new TcpClient();
        await local.ConnectAsync(IPAddress.Loopback,bridge.Port,cancel);
        var stream=local.GetStream();
        var key=Convert.FromHexString(bridge.Link.Split("secret=dd")[1]);
        using var pipe=new TgPipe(dc,0xdddddddd,key);
        await stream.WriteAsync(pipe.Header,cancel);
        var packet=Request(pipe,out var nonce);
        await stream.WriteAsync(packet.AsMemory(0,3),cancel);
        await stream.WriteAsync(packet.AsMemory(3),cancel);
        var result=new byte[44];await stream.ReadExactlyAsync(result,cancel);
        Check(pipe,result,nonce);
    }
    public static async Task Run(bool perf=false){
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP");
        Directory.CreateDirectory(folder);
        string log=Path.Combine(folder,perf?"latency-test.log":"bridge-test.log");
        File.WriteAllText(log,"");
        void Print(string s)=>File.AppendAllText(log,s+Environment.NewLine);
        try{
            var wire=Wire.Detect()!;Print(wire.Name);
            using var bridge=new TelegramBridge(wire,null);
            int ok=0,attempted=0;
            for(int round=0;round<(perf?4:1);round++){
            foreach(short dc in new short[]{2,4,-2,-4}){
                attempted++;
                try{
                    var sw=Stopwatch.StartNew();
                    using var ct=new CancellationTokenSource(7500);
                    await ThroughLoopback(bridge,dc,ct.Token);
                    ok++;
                    Print("DC "+dc+" OK, "+sw.ElapsedMilliseconds+" ms");
                    if(bridge.LastTransfer is {} t&&t.Dc==dc)
                        Print($"path {dc} {t.Path} open {t.OpenMs} ms first {t.FirstMs} ms reused {(t.Reused?1:0)}");
                }catch(Exception e){Print("DC "+dc+" "+e.GetType().Name);}
                if(perf)await Task.Delay(420);
            }
            }
            Print($"loopback {ok}/{attempted}");
            // Alternate routes are measured independently and may legitimately
            // be unavailable. A failed end-to-end loopback test is a failure.
            if(ok!=attempted)Environment.ExitCode=1;
            if(perf){Print("pool "+bridge.Hits);Print("DONE");return;}
            Print("rx "+bridge.InBytes+" tx "+bridge.OutBytes);foreach(short dc in new short[]{2,4,-2,-4}){
                foreach(int path in dc>0?new[]{0,2,3}:new[]{0,1,2,3}){
                    int ms=await bridge.TestRoute(dc,path);
                    Print($"route {dc} {path} {ms}");
                    await Task.Delay(350);
                }
            }
            Print("DONE");
        }catch(Exception ex){Print("FAIL "+ex.GetType().Name);Environment.ExitCode=1;}
    }
    public static async Task Diagnose(){
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP");
        Directory.CreateDirectory(folder);
        string log=Path.Combine(folder,"phases.log");
        File.WriteAllText(log,"");
        void Print(string s)=>File.AppendAllText(log,s+Environment.NewLine);
        try{
            var wire=Wire.Detect()!;Print(wire.Name);
            Print("dc tcp tls ws confirmation total");
            for(int i=0;i<5;i++){
                foreach(short dc in new short[]{2,4,-2,-4}){
                    var sw=Stopwatch.StartNew();
                    try{
                        using var timeout=new CancellationTokenSource(6500);
                        using var up=await TgUpstream.Connect(wire,Math.Abs((int)dc),dc<0,0,timeout.Token);
                        long ws=sw.ElapsedMilliseconds;
                        await Confirm(up,dc,timeout.Token);
                        long end=sw.ElapsedMilliseconds;
                        SupportLog.Current.Add(ActionKind.Timing,Area.Telegram,end>=1000?Outcome.Slow:Outcome.Ok,1,dc,(int)up.TcpAt,(int)(up.TlsAt-up.TcpAt),(int)(ws-up.TlsAt),(int)(end-ws));
                        Print($"{dc} {up.TcpAt} {up.TlsAt-up.TcpAt} {ws-up.TlsAt} {end-ws} {end}");
                    }catch(Exception e){SupportLog.Current.Add(ActionKind.Timing,Area.Telegram,SupportLog.Error(e),1,dc,(int)sw.ElapsedMilliseconds);Print(dc+" "+e.GetType().Name+" "+sw.ElapsedMilliseconds);}
                    await Task.Delay(750);
                }
            }
            Print("DONE");
        }catch(Exception ex){Print("FAIL "+ex.GetType().Name);}
    }
}
