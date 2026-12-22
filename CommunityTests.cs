using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;
internal static class CommunityTests{
    internal static async Task Live(bool save=false){
        if(save&&!Options.Read().Community){Environment.ExitCode=1;return;}
        Directory.CreateDirectory(Options.Home);
        string log=Path.Combine(Options.Home,"pool-test.log");
        File.WriteAllText(log,"");
        string home=save?Options.Home:Directory.CreateDirectory(Path.Combine(Options.Home,"test-"+Guid.NewGuid().ToString("N"))).FullName;
        void Print(string text)=>File.AppendAllText(log,text+"\n");
        try{
            var wire=Wire.Detect()??throw new IOException();
            using var pool=new Community(wire,home);
            await pool.Refresh(true,8);
            Print($"Found {pool.Found}, tested {pool.Tested}, working {pool.Working}, saved {pool.Saved}, fetch error {pool.FeedError}");
            using var bridge=new TelegramBridge(wire,null){DiagnosticPoolOnly=true,Pool=pool};
            using var restored=new Community(wire,home);
            if(restored.Working!=0||restored.Saved!=pool.Saved)throw new IOException();
            Print("Cache restored, startup revalidation required");
            foreach(short dc in new short[]{2,4}){
                if(pool.Pick(dc) is {} proxy){
                    int ms=await proxy.Test(wire,dc,CancellationToken.None);
                    Print($"DC{dc} fresh confirmation {ms} ms");
                    if(ms<0)continue;
                    using var timeout=new CancellationTokenSource(9000);
                    await BridgeTests.ThroughLoopback(bridge,dc,timeout.Token);
                    Print($"DC{dc} loopback via public MTProxy OK");
                }
            }
            Print("DONE");
        }catch(Exception e){Print("FAIL "+e.GetType().Name);Environment.ExitCode=1;}
        finally{
            string cache=Path.Combine(home,"public-pool.bin");
            if(!save){
                if(File.Exists(cache))File.Delete(cache);
                Directory.Delete(home);
            }
        }
    }
}
