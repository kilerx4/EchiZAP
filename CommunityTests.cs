using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;
internal static class CommunityTests{
    internal static async Task Live(){
        Directory.CreateDirectory(Options.Home);
        string log=Path.Combine(Options.Home,"pool-test.log");
        File.WriteAllText(log,"");
        string home=Directory.CreateDirectory(Path.Combine(Options.Home,"test-"+Guid.NewGuid().ToString("N"))).FullName;
        void Print(string text)=>File.AppendAllText(log,text+"\n");
        try{
            var wire=Wire.Detect()??throw new IOException();
            using var pool=new Community(wire,home);
            await pool.Refresh(true,8);
            Print($"Found {pool.Found}, tested {pool.Tested}, working {pool.Working}, saved {pool.Saved}, fetch error {pool.FeedError}");
            foreach(short dc in new short[]{2,4}){
                if(pool.Pick(dc) is {} proxy){
                    int ms=await proxy.Test(wire,dc,CancellationToken.None);
                    Print($"DC{dc} fresh confirmation {ms} ms");
                }
            }
            Print("DONE");
        }catch(Exception e){Print("FAIL "+e.GetType().Name);}
        finally{
            string cache=Path.Combine(home,"public-pool.bin");
            if(File.Exists(cache))File.Delete(cache);
            Directory.Delete(home);
        }
    }
}
