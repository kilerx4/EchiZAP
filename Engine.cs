using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;

namespace EchiZAP;

internal sealed class Engine : IDisposable
{
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"EchiZAP","engine-231");
    static readonly string Exe=Path.Combine(Root,"winws2.exe");
    Process? proc;
    IntPtr job;
    public bool Alive=>proc is {HasExited:false};
    public int Pid=>Alive?proc!.Id:0;
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attr,string? name);
    [DllImport("kernel32",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr h,int cls,IntPtr data,uint size);
    [DllImport("kernel32",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr h,IntPtr p);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    public Engine(){
        job=CreateJobObject(IntPtr.Zero,null);
        var data=Marshal.AllocHGlobal(144);
        try{
            Marshal.Copy(new byte[144],0,data,144); Marshal.WriteInt32(data,16,0x2000);
            if(job==IntPtr.Zero || !SetInformationJobObject(job,9,data,144))throw new Exception(Ui.L("Windows не создала группу процессов","Windows could not create a process group"));
        }finally{Marshal.FreeHGlobal(data);}
    }
    public static void Install(){
        var asm=Assembly.GetExecutingAssembly();
        foreach(var folder in new[]{Path.GetDirectoryName(Root)!,Root}){
            Directory.CreateDirectory(folder);
            if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw new IOException(Ui.L("Недопустимый путь к модулю","Invalid engine path"));
        }
        foreach(string name in asm.GetManifestResourceNames().Where(n=>n.StartsWith("Bin/"))){
            var dest=Path.Combine(Root,name[4..]);
            using var src=asm.GetManifestResourceStream(name)!;
            using var bytes=new MemoryStream();src.CopyTo(bytes);
            var expected=bytes.ToArray();
            if(File.Exists(dest) && File.ReadAllBytes(dest).AsSpan().SequenceEqual(expected))continue;
            var tmp=dest+"."+Guid.NewGuid().ToString("N"); File.WriteAllBytes(tmp,expected); File.Move(tmp,dest,true);
        }
        var notices=Path.Combine(Root,"Notices");
        Directory.CreateDirectory(notices);
        if(File.GetAttributes(notices).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Invalid notices directory");
        foreach(var name in asm.GetManifestResourceNames().Where(n=>n.StartsWith("Notice/"))){
            var dest=Path.Combine(notices,Path.GetFileName(name));
            using var src=asm.GetManifestResourceStream(name)!;
            var tmp=dest+"."+Guid.NewGuid().ToString("N");using(var file=File.Create(tmp))src.CopyTo(file);
            File.Move(tmp,dest,true);
        }
        if(!File.Exists(Exe))throw new IOException(Ui.L("Файлы Zapret2 не найдены","Zapret2 files not found"));
    }
    public static void SetRules(int[] a,int voice=0,bool autoMedia=false){
        string path=Path.Combine(Root,"active.cfg");
        string data=$"{a[0]+1} {a[1]+1} {(a[0]<0?0:voice+1)} {a[2]+1} {(autoMedia&&a[1]>=0?28:0)}";
        if(File.Exists(path)&&File.ReadAllText(path)==data)return;
        string tmp=path+".new";File.WriteAllText(tmp,data);
        for(int i=0;;i++)try{File.Move(tmp,path,true);return;}catch(IOException)when(i<10){Thread.Sleep(6);}
    }
    // Never let an arbitrary filename add a second process, a wildcard, an
    // @file or a command-line option to the privileged engine.
    internal static string? ProbeName(string? name){
        if(name==null||name.Length>64||!System.Text.RegularExpressions.Regex.IsMatch(name,
            @"\Aechizap(?:[-_ ]v?[0-9]+(?:\.[0-9]+){0,3})?(?: ?\([0-9]{1,6}\))*\.exe\z",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return null;
        return name;
    }
    internal static string? CurrentName=>ProbeName(Path.GetFileName(Environment.ProcessPath));
    internal static int NameKind=>CurrentName is not {} name?0:name.Equals("EchiZAP.exe",StringComparison.OrdinalIgnoreCase)?1:2;
    internal static string QuotedName(string? name){
        if(ProbeName(name)==null)throw new IOException(Ui.L(
            "Закройте EchiZAP через трей, переименуйте файл в EchiZAP.exe и запустите снова.",
            "Exit EchiZAP from the tray, rename the file to EchiZAP.exe and reopen it."));
        return name!.Contains(' ')?'"'+name+'"':name;
    }
    public static string Build(int[] active,int adapter,string video="false")=>BuildFor(active,adapter,video,CurrentName);
    internal static string BuildFor(int[] active,int adapter,string video,string? name){
        if(adapter<=0||active.All(n=>n<0))return "";
        var parts=new List<string>();
        var probe=active[0]>=0||active[1]>=0?QuotedName(name):"EchiZAP.exe";
        string global="--lua-init=@zapret-lib.lua --lua-init=@zapret-antidpi.lua --lua-init=@pulse.lua "+
         "--blob=voice:@ACTIVE_DISCORD_UDP.bin --blob=q2:@quic_initial_www_google_com_2.bin --blob=q3:@quic_initial_www_google_com_3.bin --blob=stunsample:@stun.bin --blob=stun2:@stun2.bin --blob=hello:@tls_clienthello_www_google_com.bin "+
         "--applist=dc:Discord.exe --applist=probe:"+probe+" --applist=tg:Telegram.exe "+
         "--applist=web:browser.exe,chrome.exe,msedge.exe,firefox.exe,brave.exe,opera.exe,opera_gx.exe,vivaldi.exe,waterfox.exe,librewolf.exe";
        void Web(string app,string hosts,int key,string ports="443"){
            parts.Add($"--filter-applist={app} --filter-tcp={ports} {hosts} --payload=tls_client_hello --lua-desync=pl_select:key={key}");
            parts.Add($"--filter-applist={app} --filter-udp=443 {hosts} --payload=quic_initial --lua-desync=pl_select:key={key}");
        }
        if(active[0]>=0||active[1]>=0){
            string probes=(active[0]>=0?" --hostlist=hosts.txt":"")+(active[1]>=0?" --hostlist=youtube.txt":"");
            parts.Add("--filter-applist=probe --filter-tcp=443"+probes+" --payload=tls_client_hello --lua-desync=pl_select:key=test");
        }
        if(active[0]>=0){
            Web("dc","--hostlist=hosts.txt",1,"443,2053,2083,2087,2096,8443");
            parts.Add("--filter-applist=dc --filter-udp=19294-19344,50000-50100 --filter-l7=discord --payload=discord_ip_discovery --lua-desync=pl_select:key=3");
        }
        if(active[1]>=0)Web("web","--hostlist=youtube.txt",2);
        if(active[2]>=0){
            Web("web","--hostlist=tgweb.txt",4);
            Web("tg","--hostlist=tgweb.txt",4);
            parts.Add("--filter-applist=tg --filter-tcp=80,443,8888 --ipset=telegram.txt --filter-l7=mtproto,unknown --out-range=-d1 --payload=mtproto_initial,unknown --lua-desync=pl_select:key=4");
        }
        return global+" --wf-raw=\""+CaptureScope.Filter(active,adapter,video)+"\" "+string.Join(" --new ",parts);
    }
    static ProcessStartInfo Info(string args)=>new(Exe,args){WorkingDirectory=Root,UseShellExecute=false,CreateNoWindow=true};
    public static async Task Validate(string args){
        if(args.Length==0)return;
        var i=Info("--dry-run --wf-dup-check=0 "+args);
        i.RedirectStandardOutput=i.RedirectStandardError=true;
        using var p=Process.Start(i)!;
        var a=p.StandardOutput.ReadToEndAsync();var b=p.StandardError.ReadToEndAsync();
        if(!await Task.Run(()=>p.WaitForExit(8000))){p.Kill();throw new TimeoutException(Ui.L("Проверка правил не ответила","Rule validation timed out"));}
        if(p.ExitCode!=0)throw new Exception((Ui.L("Проверка правил: ","Rule check failed — ")+await a+await b).Trim());
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int,long> seen=new();
    public static bool Seen(int port,long since)=>seen.TryGetValue(port,out var last)&&last>=since;
    public static volatile string LastError="",Hot="";
    internal event Action<int>? VoiceDiscovery;
    internal event Action<int,bool>? BrowserMedia;
    public static long VideoAt;
    string previous="";
    public async Task Switch(string args,Func<bool>? permitted=null){
        if(Alive && args==previous)return;
        if(args.Length==0){Stop();previous="";return;}
        await Validate(args);
        if(permitted?.Invoke()==false)return;
        foreach(var p in Process.GetProcessesByName("winws2")){
            using(p)if(p.Id!=Pid && !p.HasExited)throw new Exception(Ui.L("Уже работает другой Zapret2. Остановите его перед запуском.","Another Zapret2 instance is running. Stop it first."));
        }
        string backup=Alive?previous:"";
        Stop();
        try{await Start(args);previous=args;}
        catch{Stop();if(backup!=""&&permitted?.Invoke()!=false)await Start(backup);throw;}
    }
    async Task Start(string a){
        VideoAt=0;LastError=Hot="";
        var i=Info(a);
        i.RedirectStandardOutput=i.RedirectStandardError=true;
        proc=Process.Start(i)!;
        var starting=proc;
        var ready=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.OutputDataReceived+=(_,e)=>{
            if(e.Data==null||!e.Data.StartsWith("PL|"))return;
            var m=e.Data.Split('|');
            if(m.Length<3)return;
            switch(m[1]){
                case "pl.ready":ready.TrySetResult(m[2]);break;
                case "hot":Hot=m[2];break;
                case "pl.error":LastError=m[2];break;
                case "rtc.discovery":
                    if(starting==proc&&int.TryParse(m[2],out int profile)&&profile is >=1 and <=9)
                        VoiceDiscovery?.Invoke(profile);
                    break;
                case "yt.open":
                    if(starting==proc&&int.TryParse(m[2],out int media)&&media is >=1 and <=32 or >=101 and <=132){
                        Interlocked.Exchange(ref VideoAt,Environment.TickCount64);
                        BrowserMedia?.Invoke(media%100,media>100);
                    }
                    break;
                default:if(int.TryParse(m[2],out int port)&&m[1]=="probe"+(port%32+1)+".ack")seen[port]=Environment.TickCount64;break;
            }
        };
        proc.BeginOutputReadLine();
        var errors=proc.StandardError.ReadToEndAsync();
        if(!AssignProcessToJobObject(job,proc.Handle)){Stop();throw new Exception(Ui.L("Не удалось связать Zapret2 с приложением","Could not attach Zapret2 to the application"));}
        await Task.WhenAny(ready.Task,proc.WaitForExitAsync(),Task.Delay(5000));
        if(proc!=starting)return;
        if(!Alive)throw new Exception(Ui.L("Ошибка Zapret2: ","Zapret2 error — ")+(await errors));
        if(!ready.Task.IsCompletedSuccessfully)throw new Exception(Ui.L("Не загружены профили Lua","Lua profiles did not load"));
    }
    public void Stop(){
        if(proc==null)return;
        try{if(!proc.HasExited){proc.Kill();proc.WaitForExit(2500);}}catch(InvalidOperationException){}
        finally{proc.Dispose();proc=null;}
    }
    public void Dispose(){try{Stop();}finally{if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;}}}
}
