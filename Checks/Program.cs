// Isolated test executable. No engine, no production settings, no admin manifest.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
namespace EchiZAP;
static class SupportLog{
    internal static string Version=>typeof(Program).Assembly.GetName().Version!.ToString(3);
}
static class Options{
    internal static string Home=>Path.GetDirectoryName(Environment.ProcessPath!)!;
}
static class Program{
    static string Hash(string file){using var stream=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(stream));}
    static async Task<int> Main(string[] args){
        string home=Options.Home;
        string file(string name)=>Path.Combine(home,name);
        try{
            if(args.Length==1&&args[0]==UpdateHandoff.Child){
                if(File.Exists(file("fail-ready")))return 4;
                if(!UpdateHandoff.Accept()||!UpdateHandoff.Paused)return 5;
                File.WriteAllText(file("resumed"),SupportLog.Version);
                await Task.Delay(1800);
                return 0;
            }
#if MAC_APP
            string image=Path.GetFullPath(args[0]);
            string target=Path.Combine(Directory.CreateTempSubdirectory("echizap-fixture-").FullName,"EchiZAP.app");
            Directory.CreateDirectory(target);
            string marker=Path.Combine(target,"original");
            File.WriteAllText(marker,"old");
            var release=new ReleaseAsset(new Version(args[1]),ReleaseFeed.Name,Hash(image),new FileInfo(image).Length);
            try{
                await UpdateInstaller.SwapImage(target,image,release,(_,_,_,_)=>throw new ApplicationException("simulate failure"),default);
                return 8;
            }catch(ApplicationException){}
            if(!File.Exists(marker))throw new IOException("Bundle rollback");
            await UpdateInstaller.SwapImage(target,image,release,UpdateHandoff.Prepare,default);
            if(File.Exists(marker))throw new IOException("Bundle not replaced");
            // Close the private input pipe on exit. The new GUI then aborts before starting services.
            Console.WriteLine("OK native image validation, rollback, swap and startup");
#else
            string target=Environment.ProcessPath!;
            string prior=Hash(target),next=file("next.bin");
            var release=new ReleaseAsset(new Version(2,3,0),ReleaseFeed.Name,Hash(next),new FileInfo(next).Length);
            if(SupportLog.Version!="2.2.1"||Hash(next)==prior)throw new IOException("Wrong fixture");
            async Task Swap(ReleaseAsset asset){
                string stage=file("staged.part");
                File.Copy(next,stage,true);
                await UpdateInstaller.Swap(target,stage,asset,Guid.NewGuid().ToString("N"),CancellationToken.None);
            }
            foreach(var bad in new[]{release with{Hash=new string('0',64)},release with{Version=new Version(2,4,0)},release with{Version=new Version(2,2,1)}}){
                try{await Swap(bad);return 6;}catch(InvalidDataException){}
                if(Hash(target)!=prior)throw new IOException("Changed before validation");
            }
            File.WriteAllText(file("fail-ready"),"");
            try{await Swap(release);return 7;}catch(IOException e){if(Hash(target)!=prior)throw new IOException("Did not restore old executable",e);}
            File.Delete(file("fail-ready"));
            File.WriteAllText(file("rollback-ok"),prior);
            string portable=file("portable.bin");File.Copy(target,portable);
            if(UpdateInstaller.SyncCopy(next,portable,release.Hash)||Hash(portable)!=prior)throw new IOException("Overwrote modified copy");
            if(!UpdateInstaller.SyncCopy(next,portable,prior)||Hash(portable)!=release.Hash)throw new IOException("Portable sync");
            await Swap(release);
            if(Hash(target)!=release.Hash)throw new IOException("Wrong replacement");
            UpdateHandoff.Complete(true);
#endif
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);if(OperatingSystem.IsWindows())File.WriteAllText(file("failure.txt"),e.ToString());return 2;}
    }
}
