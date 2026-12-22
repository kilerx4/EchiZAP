using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace EchiZAP;

internal static class UpdateInstaller {
    const string Executable="Contents/MacOS/EchiZAP.Mac";
    [DllImport("libSystem.B.dylib",EntryPoint="renamex_np",SetLastError=true)]
    static extern int Exchange(string a,string b,uint flags);
    static void Swap(string a,string b){
        if(Exchange(a,b,0x00000002)!=0)throw new IOException("Cannot swap application bundles",Marshal.GetLastPInvokeError());
    }
    static async Task Run(string tool,CancellationToken cancel,params string[] args){
        var info=new ProcessStartInfo(tool){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var p=Process.Start(info)??throw new IOException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        var output=p.StandardOutput.ReadToEndAsync();
        var error=p.StandardError.ReadToEndAsync();
        try{await p.WaitForExitAsync(timeout.Token);}
        catch{try{p.Kill();await p.WaitForExitAsync();}catch{}throw;}
        await Task.WhenAll(output,error);
        if(p.ExitCode!=0)throw new IOException(Path.GetFileName(tool)+" failed");
    }

    static async Task Verify(string app,Version version,CancellationToken ct){
        foreach(var path in new[]{app,Path.Combine(app,"Contents"),Path.Combine(app,"Contents/MacOS"),
                                  Path.Combine(app,"Contents/Info.plist"),Path.Combine(app,Executable)}){
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        }
        var doc=XDocument.Load(Path.Combine(app,"Contents/Info.plist"));
        string? Value(string key)=>doc.Root?.Element("dict")?.Elements("key").SingleOrDefault(e=>e.Value==key)?.ElementsAfterSelf().FirstOrDefault()?.Value;
        if(Value("CFBundleIdentifier")!="com.avgrain.echizap"||Value("CFBundleExecutable")!="EchiZAP.Mac"||
           Value("CFBundleVersion")!=version.ToString()||Value("CFBundleShortVersionString")!=version.ToString())
            throw new InvalidDataException();
        await Run("/usr/bin/codesign",ct,"--verify","--strict","--deep",app);
    }

    internal static Task Install(ReleaseAsset release,IProgress<int> progress,CancellationToken cancel)=>Task.Run(async ()=>{
        string exe=Environment.ProcessPath??throw new IOException();
        var target=new FileInfo(exe).Directory?.Parent?.Parent??throw new IOException();
        if(!OperatingSystem.IsMacOS()||target.Name!="EchiZAP.app"||Path.Combine(target.FullName,Executable)!=exe||
           target.FullName.StartsWith("/Volumes/",StringComparison.Ordinal)||target.FullName.Contains("/AppTranslocation/"))
            throw new UnauthorizedAccessException();
        await Verify(target.FullName,ReleaseFeed.Current,cancel);
        var dir=Directory.CreateTempSubdirectory("echizap-");
        string image=Path.Combine(dir.FullName,"release.dmg");
        try{
            await ReleaseFeed.Download(release,image,progress,cancel);
            progress.Report(101);
            await SwapImage(target.FullName,image,release,UpdateHandoff.Prepare,cancel);
        }finally{
            try{File.Delete(image);dir.Delete();}catch{}
        }
    },cancel);

    internal static async Task SwapImage(string target,string image,ReleaseAsset release,
        Func<string,Version,string,CancellationToken,Task> prepare,CancellationToken ct){
        if(!OperatingSystem.IsMacOS())throw new PlatformNotSupportedException();
        using var locked=File.OpenRead(image);
        if(release.Name!=ReleaseFeed.Name||Convert.ToHexString(await SHA256.HashDataAsync(locked,ct))!=release.Hash)
            throw new InvalidDataException();
        var mount=Directory.CreateTempSubdirectory("echizap-mount-");
        string root=Path.Combine(Path.GetDirectoryName(target)!,".echizap-"+Guid.NewGuid().ToString("N"));
        string staged=Path.Combine(root,"EchiZAP.app");
        bool attached=false,canDelete=true,created=false;
        try{
            Directory.CreateDirectory(root,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            created=true;
            await Run("/usr/bin/hdiutil",ct,"attach","-nobrowse","-readonly","-mountpoint",mount.FullName,image);
            attached=true;
            string source=Path.Combine(mount.FullName,"EchiZAP.app");
            await Verify(source,release.Version,ct);
            await Run("/usr/bin/ditto",ct,source,staged);
            await Verify(staged,release.Version,ct);
            await Run("/usr/bin/hdiutil",CancellationToken.None,"detach",mount.FullName);
            attached=false;
            ct.ThrowIfCancellationRequested();
            Swap(staged,target);
            try{
                await prepare(Path.Combine(target,Executable),release.Version,"mac",ct);
            }catch{
                canDelete=false;
                Swap(staged,target);
                canDelete=true;
                throw;
            }
        }finally{
            if(attached)try{await Run("/usr/bin/hdiutil",CancellationToken.None,"detach",mount.FullName);}catch{}
            try{mount.Delete();}catch{}
            if(created&&canDelete)try{Directory.Delete(root,true);}catch{}
        }
    }
}
