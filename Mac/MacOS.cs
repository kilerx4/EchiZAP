using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace EchiZAP;
internal static class MacOS {
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    static extern IntPtr CFURLCreateWithBytes(IntPtr alloc,byte[] bytes,nint length,uint encoding,IntPtr parent);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    static extern void CFRelease(IntPtr value);
    [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")]
    static extern int LSOpenCFURLRef(IntPtr url,IntPtr output);
    internal static void Telegram(string link){
        var b=System.Text.Encoding.UTF8.GetBytes(link);
        var url=CFURLCreateWithBytes(IntPtr.Zero,b,b.Length,0x08000100,IntPtr.Zero);
        if(url==IntPtr.Zero)throw new IOException();
        try{if(LSOpenCFURLRef(url,IntPtr.Zero)!=0)throw new IOException();}
        finally{CFRelease(url);}
    }
    internal static async Task Launch(int service,string pac){
        string[] names=service==0?new[]{"Discord"}:new[]{"Google Chrome","Brave Browser","Microsoft Edge","Chromium"};
        var roots=new[]{"/Applications",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Applications")};
        var app=roots.SelectMany(r=>names.Select(n=>Path.Combine(r,n+".app"))).First(Directory.Exists);
        var psi=new ProcessStartInfo("/usr/bin/open"){UseShellExecute=false};
        foreach(var arg in new[]{"-n","-a",app,"--args","--disable-quic","--proxy-pac-url="+pac})psi.ArgumentList.Add(arg);
        if(service==1){
            psi.ArgumentList.Add("--user-data-dir="+Path.Combine(Options.Home,"Browser"));
            psi.ArgumentList.Add("--no-first-run");psi.ArgumentList.Add("https://www.youtube.com/");
        }
        using var p=Process.Start(psi)!;await p.WaitForExitAsync();
        if(p.ExitCode!=0)throw new IOException();
    }
}
