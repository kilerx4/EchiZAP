using Avalonia;
using System;
using System.IO;
namespace EchiZAP;
static class Ui{
    internal static bool En=true;
    internal static string L(string ru,string en)=>En?en:ru;
}
static class Options{
    internal static string Home=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Library","Application Support","EchiZAP");
}
static class Program{
    [STAThread] public static void Main(string[] args){
        if(args.Length==1&&args[0]=="--check-update"){ReleaseFeed.Probe().GetAwaiter().GetResult();return;}
        if(Array.IndexOf(args,"--offline")>=0){
            SupportTests.Run((ok,label)=>{if(!ok)throw new Exception(label);Console.WriteLine("OK "+label);});
            MacTests.Run().GetAwaiter().GetResult();
            return;
        }
        if(Array.IndexOf(args,"--native-check")>=0){MacTests.Native().GetAwaiter().GetResult();return;}
        if(Array.IndexOf(args,"--live")>=0){MacTests.Live().GetAwaiter().GetResult();return;}
        App.Updating=args.Length==1&&args[0]==UpdateHandoff.Child;
        App.Smoke=Array.IndexOf(args,"--smoke")>=0;
        if(!OperatingSystem.IsMacOS()&&!App.Smoke)return;
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        UpdateHandoff.Complete(App.Paused);
    }
}
