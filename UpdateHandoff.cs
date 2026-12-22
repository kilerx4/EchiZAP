using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

// A private pair of inherited pipes. No updater scripts, URLs, file paths or
// executable names are accepted on the command line.
internal static class UpdateHandoff {
    internal const string Child="--update-child";
    static Process? pending;
    static string ticket="";
    internal static bool Updated{get;private set;}
    internal static string PriorHash{get;private set;}="";
    internal static bool Paused{get;private set;}
    internal static async Task Prepare(string executable,Version version,string cleanup,CancellationToken ct){
        var info=new ProcessStartInfo(executable){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(executable)!,
            RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)
        };
        info.ArgumentList.Add(Child);
        var child=Process.Start(info)??throw new IOException();
        try{
            var reply=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(35),ct).ConfigureAwait(false);
            if(reply!="ready "+version||child.HasExited)throw new IOException("Startup check failed");
            pending=child;ticket=cleanup;
        }catch{
            try{child.StandardInput.Close();if(!child.WaitForExit(2000))child.Kill();child.WaitForExit(4000);}catch{}
            child.Dispose();throw;
        }
    }

    // Only signal after the previous instance released its mutex, driver and relay.
    internal static void Complete(bool paused){
        if(pending==null)return;
        using var child=pending;pending=null;
        try{
            child.StandardInput.WriteLine((paused?"paused":"start")+" "+ticket);
            child.StandardInput.Close();
        }catch(IOException){}
    }

    // Called after constructing the window, before starting timers or opening sockets.
    internal static bool Accept(){
        try{
            if(!Console.IsInputRedirected||!Console.IsOutputRedirected)return false;
            using var writer=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
            using var reader=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
            writer.WriteLine("ready "+SupportLog.Version);
            var line=Task.Run(reader.ReadLine).WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
            if(line==null||line.Length>140)return false;
            string[] parts=line.Split(' ',2);
            if(parts.Length!=2||parts[0] is not ("paused" or "start"))return false;
            Paused=parts[0]=="paused";
            Updated=true;
#if !MAC_APP
            if(parts[1].Length==97&&parts[1][32]=='.')PriorHash=parts[1][33..];
            _=Task.Run(()=>UpdateInstaller.Cleanup(parts[1]));
#endif
            return true;
        }catch{return false;}
    }
}
