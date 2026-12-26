using System;
using System.IO;
using System.Linq;
using System.Net;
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
    // A diagnostic build must never replace a running installation's Lua or rules.
    internal static bool DiagnosticMode(string[] args)=>args.Contains("--verify-ui")||args.Length==1&&args[0] is
        "--check-scope" or "--check-sites" or "--check-voice-local" or "--check-coverage" or "--check-links" or "--check-links-all" or "--test" or "--recheck" or "--bench";
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"EchiZAP",
        DiagnosticMode(Environment.GetCommandLineArgs().Skip(1).ToArray())?"engine-diagnostics":"engine-231");
    static readonly string Exe=Path.Combine(Root,"winws2.exe");
    readonly object lifecycle=new(),delivery=new();
    Process? proc;
    TaskCompletionSource<bool>? startup;
    bool disposed;
    IntPtr job;
    public bool Alive=>Pid!=0;
    public int Pid{get{lock(delivery)return proc is {HasExited:false} current?current.Id:0;}}
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attr,string? name);
    [DllImport("kernel32",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr h,int cls,IntPtr data,uint size);
    [DllImport("kernel32",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr h,IntPtr p);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    public Engine(){job=OpenJob();}
    static IntPtr OpenJob(){
        var data=Marshal.AllocHGlobal(144);
        var handle=CreateJobObject(IntPtr.Zero,null);
        try{
            Marshal.Copy(new byte[144],0,data,144); Marshal.WriteInt32(data,16,0x2000);
            if(handle==IntPtr.Zero || !SetInformationJobObject(handle,9,data,144))throw new Exception(Ui.L("Windows не создала группу процессов","Windows could not create a process group"));
            return handle;
        }catch{
            if(handle!=IntPtr.Zero)CloseHandle(handle);
            throw;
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
    internal static string RuleData(int[] a,int voice,bool autoMedia,MediaChoice? routes,bool autoVoice){
        bool media=a[1]>=0&&autoMedia;
        var data=FormattableString.Invariant($"{a[0]+1} {a[1]+1} {(a[0]<0?0:voice+1)} {a[2]+1} {(media?MediaChoice.Bootstrap+1:0)} {(autoVoice&&a[0]>=0?1:0)}");
        return media&&routes!=null?data+routes.Rules(Ranking.Now):data;
    }
    public static void SetRules(int[] a,int voice=0,bool autoMedia=false,MediaChoice? routes=null,bool autoVoice=false){
        string path=Path.Combine(Root,"active.cfg");
        string data=RuleData(a,voice,autoMedia,routes,autoVoice);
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
    public static string Build(int[] active,int adapter,string video="false",IPAddress[]? discovered=null,IPAddress[]? discordExtra=null)=>
        BuildFor(active,adapter,video,CurrentName,discovered,discordExtra);
    internal static string BuildFor(int[] active,int adapter,string video,string? name,IPAddress[]? discovered=null,IPAddress[]? discordExtra=null){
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
        if(active[1]>=0){
            string exclusion="";
            if(discovered is {Length:>0}){
                var scope=video.Trim('(',')').Split(" or ").ToHashSet();
                if(discovered.Length>VideoEndpoints.LiveLimit||discovered.Any(ip=>ip.GetAddressBytes().Length!=4||
                    !CaptureScope.IsGoogle(ip)||!scope.Contains("remoteAddr=="+ip)))throw new ArgumentException();
                string ips=string.Join(",",discovered.Select(x=>x.ToString()));
                global+=" --applist=yd:browser.exe";
                exclusion=" --ipset-exclude-ip="+ips;
                string only="--filter-applist=yd --ipset-ip="+ips+" --hostlist-domains=googlevideo.com,c.youtube.com";
                parts.Add(only+" --filter-tcp=443 --payload=tls_client_hello --lua-desync=pl_select:key=2:onlymedia=1");
            }
            Web("web","--hostlist=youtube.txt"+exclusion,2);
        }
        if(active[2]>=0){
            Web("web","--hostlist=tgweb.txt",4);
            Web("tg","--hostlist=tgweb.txt",4);
            parts.Add("--filter-applist=tg --filter-tcp=80,443,8888 --ipset=telegram.txt --filter-l7=mtproto,unknown --out-range=-d1 --payload=mtproto_initial,unknown --lua-desync=pl_select:key=4");
        }
        return global+" --wf-raw=\""+CaptureScope.Filter(active,adapter,video,discovered,discordExtra)+"\" "+string.Join(" --new ",parts);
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
    internal event Action<int,int>? VoiceDiscovery;
    internal event Action<int,bool,string,System.Net.IPAddress?,int>? BrowserMedia;
    public static long VideoAt;
    internal static void ResetDiagnostics(){
        Interlocked.Exchange(ref VideoAt,0);
        LastError=Hot="";
        seen.Clear();
    }
    string previous="";
    public async Task Switch(string args,Func<bool>? permitted=null,Func<int,bool>? sibling=null){
        if(Alive && args==previous)return;
        if(args.Length==0){Stop();previous="";return;}
        await Validate(args);
        if(permitted?.Invoke()==false)return;
        foreach(var p in Process.GetProcessesByName("winws2")){
            using(p)if(p.Id!=Pid && !p.HasExited&&sibling?.Invoke(p.Id)!=true)throw new Exception(Ui.L("Уже работает другой Zapret2. Остановите его перед запуском.","Another Zapret2 instance is running. Stop it first."));
        }
        string backup=Alive?previous:"";
        Stop();
        try{await Start(args);previous=args;}
        catch{Stop();if(backup!=""&&permitted?.Invoke()!=false)await Start(backup);throw;}
    }
    void ReceiveOutput(Process starting,TaskCompletionSource<bool> ready,string? line){
        if(line==null||!line.StartsWith("PL|",StringComparison.Ordinal))return;
        var m=line.Split('|');
        if(m.Length<3)return;
        lock(delivery){
            // Stop detaches this instance before killing it, including for
            // probe acknowledgements and errors still buffered in stdout.
            if(starting!=proc)return;
            switch(m[1]){
                case "pl.ready":ready.TrySetResult(true);break;
                case "hot":Hot=m[2];break;
                case "pl.error":LastError=m[2];break;
                case "rtc.discovery":
                    if(m.Length==4&&int.TryParse(m[2],out int profile)&&profile is >=1 and <=9&&
                       int.TryParse(m[3],out int applied)&&applied is >=1 and <=9)
                        VoiceDiscovery?.Invoke(profile,applied);
                    break;
                case "yt.open":
                    if(int.TryParse(m[2],out int media)&&media is >=1 and <=32 or >=101 and <=132){
                        Interlocked.Exchange(ref VideoAt,Environment.TickCount64);
                        BrowserMedia?.Invoke(media%100,media>100,m.Length>=4?m[3]:"",
                            m.Length>=5&&System.Net.IPAddress.TryParse(m[4],out var ip)?ip:null,
                            m.Length==6&&int.TryParse(m[5],out var source)?source:0);
                    }
                    break;
                default:if(int.TryParse(m[2],out int port)&&m[1]=="probe"+(port%32+1)+".ack")seen[port]=Environment.TickCount64;break;
            }
        }
    }
    async Task Start(string a){
        var i=Info(a);
        if(a.Contains(":onlymedia=1",StringComparison.Ordinal)||a.Contains("--hostlist=youtube.txt",StringComparison.Ordinal))
            i.Environment[YandexGate.Variable]=YandexGate.Session;
        i.RedirectStandardOutput=i.RedirectStandardError=true;
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors=new System.Text.StringBuilder();
        Process starting;
        lock(lifecycle){
            ObjectDisposedException.ThrowIf(disposed,this);
            if(job==IntPtr.Zero)job=OpenJob();
            starting=Process.Start(i)!;
            lock(delivery){proc=starting;startup=ready;}
            if(!AssignProcessToJobObject(job,starting.Handle)){
                Stop();
                throw new Exception(Ui.L("Не удалось связать Zapret2 с приложением","Could not attach Zapret2 to the application"));
            }
            starting.OutputDataReceived+=(_,e)=>ReceiveOutput(starting,ready,e.Data);
            starting.ErrorDataReceived+=(_,e)=>{
                lock(delivery)if(starting==proc&&e.Data is {} line&&errors.Length<4096)
                    errors.AppendLine(line[..Math.Min(line.Length,4096-errors.Length)]);
            };
            // Wait on a signal, never on a Process that Stop can dispose
            // during an asynchronous startup or VPN transition.
            starting.Exited+=(_,_)=>ready.TrySetResult(false);
            starting.EnableRaisingEvents=true;
            starting.BeginOutputReadLine();
            starting.BeginErrorReadLine();
        }
        await Task.WhenAny(ready.Task,Task.Delay(5000));
        lock(delivery){
            if(starting!=proc)return;
            startup=null;
            if(starting.HasExited||ready.Task.IsCompletedSuccessfully&&!ready.Task.Result)
                throw new Exception(Ui.L("Ошибка Zapret2: ","Zapret2 error — ")+errors);
            if(!ready.Task.IsCompletedSuccessfully)throw new Exception(Ui.L("Не загружены профили Lua","Lua profiles did not load"));
        }
    }
    void CloseJob(){
        var handle=Interlocked.Exchange(ref job,IntPtr.Zero);
        if(handle!=IntPtr.Zero)CloseHandle(handle);
    }
    public void Stop(){
        lock(lifecycle){
            Process? stopping;
            lock(delivery){
                stopping=Interlocked.Exchange(ref proc,null);
                startup?.TrySetResult(false);startup=null;
            }
            if(stopping==null)return;
            // Do not hold the output lock while the process drains its pipes.
            // Closing the owned kill-on-close job is the fallback if Kill fails.
            using(stopping){
                try{
                    if(!stopping.HasExited)stopping.Kill();
                    if(!stopping.WaitForExit(2500))CloseJob();
                }catch(InvalidOperationException){CloseJob();}
                catch(System.ComponentModel.Win32Exception){CloseJob();}
            }
        }
    }
    public void Dispose(){
        lock(lifecycle){
            if(disposed)return;
            disposed=true;
            try{Stop();}finally{CloseJob();}
        }
    }
}
