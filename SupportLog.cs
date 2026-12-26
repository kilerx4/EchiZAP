using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using System.Text.Json;

namespace EchiZAP;

// Closed schema. No URLs, adapter names, IPs, user identifiers, free text or exception messages.
internal enum Area { App, Discord, YouTube, Telegram, Voice, Engine }
internal enum ActionKind { Start, Exit, Pause, Resume, Network, Mode, Probe, Candidate, Switch, VoiceStats,
    ProxyState, Connection, Route, Timing, Fault, Restart, Settings, Vpn, Media, Crash, Pool, Update, ProbeStages, CandidateStages, DiscordStart, FullCheck, FullCandidate, VoiceDiscovery, VideoWindow, VoicePackets, VoiceResult, BrowserMedia, BrowserPackets }
internal enum Outcome { Ok, Failed, Slow, Unverified, Timeout, Dns, Tls, Tcp, Http, WebSocket, NoReply, NoNetwork,
    Auto, Manual, Off, Backup, Faster, Waiting, Connected, Receiving, Stalled, Split, Direct, Tunnel, Unknown,
    Access, Storage, Busy, Cancelled, Partial }

internal readonly record struct LogItem(long Utc,ActionKind Event,Area Service,Outcome Status,
    int Profile,int A,int B,int C,int D,int E,Outcome First,Outcome Second) {
    internal bool Valid=>Enum.IsDefined(Event)&&Enum.IsDefined(Service)&&Enum.IsDefined(Status)&&
        Enum.IsDefined(First)&&Enum.IsDefined(Second)&&Profile is >=0 and <=32;
    internal string Stamp=>DateTimeOffset.FromUnixTimeMilliseconds(Utc).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture);
    internal string Csv=>FormattableString.Invariant($"{Stamp},{Event},{Service},{Status},{Profile},{A},{B},{C},{D},{E},{First},{Second}");
}

internal sealed class SupportLog {
    internal static readonly SupportLog Current=new(Path.Combine(Options.Home,"Diagnostics"));
    internal static string Version=>typeof(SupportLog).Assembly.GetName().Version!.ToString(3);
    readonly string folder;
    readonly object disk=new(),gate=new();
    readonly Queue<LogItem> pending=new();
    readonly int limit;
    readonly Func<long> clock;
    bool enabled,writing;
    int dropped;
    long cleaned=-1;
    const long Hour=3600000;
    internal volatile bool WriteFailed;
    internal SupportLog(string path,int maxBytes=131072,Func<long>? now=null){
        folder=path;limit=maxBytes;clock=now??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }
    internal bool Enabled{get{lock(gate)return enabled;}}
    internal void On(bool value){
        lock(gate)enabled=value;
        if(!value)Flush();
    }
    internal static Outcome Error(Exception e)=>e switch{
        UnauthorizedAccessException=>Outcome.Access,OperationCanceledException=>Outcome.Cancelled,
        TimeoutException=>Outcome.Timeout,System.Net.Sockets.SocketException=>Outcome.Tcp,
        System.Net.WebSockets.WebSocketException=>Outcome.WebSocket,System.Security.Authentication.AuthenticationException=>Outcome.Tls,
        System.Net.Http.HttpRequestException=>Outcome.Http,IOException=>Outcome.Storage,_=>Outcome.Failed};
    internal static Outcome Code(Sample s)=>s.Ok?(s.Ms>2500?Outcome.Slow:Outcome.Ok):s.Error switch {
        "JS" or "HTML" or "JS timeout" or "HTML timeout"=>Outcome.Partial,
        "WS timeout"=>Outcome.WebSocket,"API timeout"=>Outcome.Timeout,
        "DNS"=>Outcome.Dns,"TLS"=>Outcome.Tls,"no TCP" or "нет TCP"=>Outcome.Tcp,
        "timeout" or "таймаут"=>Outcome.Timeout,
        "incomplete page" or "неполная страница" or "interrupted download" or "обрыв загрузки"=>Outcome.Partial,
        _ when s.Error.StartsWith("HTTP ",StringComparison.Ordinal)=>Outcome.Http,
        _ when s.Error.StartsWith("WS ",StringComparison.Ordinal)=>Outcome.WebSocket,_=>Outcome.NoReply};
    internal void Probe(int id,int profile,Report r,bool candidate=false){
        Add(candidate?ActionKind.Candidate:ActionKind.Probe,(Area)(id+1),
            !r.Ok?Outcome.Failed:!r.Verified?Outcome.Unverified:r.Ms>2500?Outcome.Slow:Outcome.Ok,
            profile,r.Front.Ms,r.Data.Ms,r.Verified?1:0,first:Code(r.Front),second:Code(r.Data));
        if(r.MediaChecked)Add(ActionKind.Media,Area.YouTube,!r.Verified?Outcome.Unverified:r.Data.Ok?Outcome.Ok:Outcome.Failed,profile,r.Data.Ms,candidate?1:0,second:Code(r.Data));
        if(r.Full)Add(candidate?ActionKind.FullCandidate:ActionKind.FullCheck,Area.Discord,
            !r.Verified?Outcome.Unverified:r.Ok?Outcome.Ok:Outcome.Failed,profile,r.Front.Ms,r.Data.Ms,
            first:Code(r.Front),second:Code(r.Data));
        if(r.Stages is {} s&&(!r.Verified||!r.Ok))
            Add(candidate?ActionKind.CandidateStages:ActionKind.ProbeStages,(Area)(id+1),
                r.Verified?Outcome.Failed:Outcome.Unverified,profile,s.Expected,s.Resolved,s.Tcp,s.Confirmed,s.Tls);
    }
    internal void Add(ActionKind kind,Area area=Area.App,Outcome state=Outcome.Ok,int profile=0,
        int a=0,int b=0,int c=0,int d=0,int e=0,Outcome first=Outcome.Ok,Outcome second=Outcome.Ok){
        lock(gate){
            if(!enabled)return;
            var item=new LogItem(clock(),kind,area,state,profile,a,b,c,d,e,first,second);
            if(!item.Valid)return;
            if(pending.Count>=1024){pending.Dequeue();dropped++;}
            pending.Enqueue(item);
            if(writing)return;
            writing=true;_=Task.Run(Flush);
        }
    }
    void Flush(){
        lock(disk){
            while(true){
                LogItem[] batch;
                lock(gate){
                    if(pending.Count==0){writing=false;return;}
                    batch=pending.ToArray();pending.Clear();
                }
                try{
                    long hour=clock()/Hour;
                    Prepare(hour);
                    foreach(var group in batch.GroupBy(x=>x.Utc/Hour)){
                        var file=FileName(group.Key);
                        EnsureRegular(file);
                        var lines=group.Select(x=>JsonSerializer.Serialize(x)).ToArray();
                        var text=string.Join('\n',lines)+"\n";
                        if((File.Exists(file)?new FileInfo(file).Length:0)+text.Length<=limit)
                            File.AppendAllText(file,text,Encoding.ASCII);
                        else{
                            var keep=ReadFile(file).Concat(group).Reverse().Select(x=>JsonSerializer.Serialize(x)).ToArray();
                            int size=0,count=0;
                            foreach(var s in keep){size+=s.Length+1;if(size>limit*3/4)break;count++;}
                            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                            try{
                                File.WriteAllText(temp,string.Join('\n',keep.Take(count).Reverse())+"\n",Encoding.ASCII);
                                File.Move(temp,file,true);
                            }finally{if(File.Exists(temp))File.Delete(temp);}
                        }
                    }
                    WriteFailed=false;
                }catch{WriteFailed=true;Interlocked.Add(ref dropped,batch.Length);}
            }
        }
    }
    string FileName(long hour)=>Path.Combine(folder,"events-"+hour.ToString(CultureInfo.InvariantCulture)+".jsonl");
    static void EnsureRegular(string path){
        if(File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
    }
    void Prepare(long hour){
        Directory.CreateDirectory(folder);
        if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        if(cleaned==hour)return;
        foreach(string file in Directory.EnumerateFiles(folder,"events-*.jsonl")){
            string stem=Path.GetFileNameWithoutExtension(file);
            if(stem.Length>7 && long.TryParse(stem.AsSpan(7),out long n) && file==FileName(n) && (n<hour-24||n>hour+1)){
                EnsureRegular(file);File.Delete(file);
            }
        }
        cleaned=hour;
    }
    IEnumerable<LogItem> ReadFile(string path){
        if(!File.Exists(path))yield break;
        EnsureRegular(path);
        if(new FileInfo(path).Length>limit)yield break;
        foreach(var line in File.ReadLines(path)){
            LogItem row;
            try{row=JsonSerializer.Deserialize<LogItem>(line);}catch(JsonException){continue;}
            if(row.Valid&&row.Utc>0)yield return row;
        }
    }
    internal void Stop(bool recordExit=true){
        if(recordExit)Add(ActionKind.Exit);
        On(false);
    }
    internal string Export(string destination){
        Flush();
        long now=clock();
        List<LogItem> items=new();
        lock(disk){
            Prepare(now/Hour);
            for(long h=now/Hour-24;h<=now/Hour;h++)
                items.AddRange(ReadFile(FileName(h)).Where(x=>x.Utc>=now-24*Hour&&x.Utc<=now&&x.Utc/Hour==h));
        }
        items=items.OrderBy(x=>x.Utc).ToList();
        string stamp=DateTimeOffset.FromUnixTimeMilliseconds(now).UtcDateTime.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture);
        string file=Path.Combine(destination,$"EchiZAP-logs-{stamp}-{Guid.NewGuid().ToString("N")[..5]}.zip");
        using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            using var zip=new ZipArchive(output,ZipArchiveMode.Create,true);
            using(var info=new StreamWriter(zip.CreateEntry("summary.txt").Open(),new UTF8Encoding(true))){
                info.WriteLine($"EchiZAP {Version}  |  avgrain  |  {(OperatingSystem.IsMacOS()?"macOS":"Windows")} {Environment.OSVersion.Version}");
                info.WriteLine($"Last 24 hours, UTC  |  Events {items.Count}  |  Logging {(Enabled?"on":"off")}  |  Dropped this session {Volatile.Read(ref dropped)}");
                info.WriteLine("Only EchiZAP events. Connection times in ms. No account data or message contents.");
                if(items.Count==0)info.WriteLine("No events available. Enable logging and reproduce the issue.");
                foreach(var g in items.Where(x=>x.Event==ActionKind.Probe).GroupBy(x=>x.Service)){
                    var ms=g.Where(x=>x.A>=0&&x.B>=0).Select(x=>Math.Max(x.A,x.B)).Order().ToArray();
                    string p95=ms.Length==0?"n/a":ms[(int)Math.Ceiling(.95*ms.Length)-1].ToString();
                    info.WriteLine($"{g.Key}  checks={g.Count()}  failures={g.Count(x=>x.Status==Outcome.Failed)}  unverified={g.Count(x=>x.C==0)}  p95={p95} ms");
                }
                var latestStart=items.LastOrDefault(x=>x.Event==ActionKind.Start).Utc;
                foreach(var group in items.Where(x=>x.Utc>=latestStart&&x.Event==ActionKind.ProbeStages).GroupBy(x=>x.Service)){
                    var s=group.Last();
                    info.WriteLine($"{s.Service} latest failed or unverified check: expected={s.A} resolved={s.B} TCP={s.C} engine={s.D} TLS={s.E}");
                }
                info.WriteLine($"Profile changes {items.Count(x=>x.Event==ActionKind.Switch)}");
                info.WriteLine("\nLatest issues and switches");
                foreach(var row in items.Where(x=>x.Event is ActionKind.Switch or ActionKind.Fault or ActionKind.Crash||
                    x.Status is Outcome.Stalled or Outcome.Slow or Outcome.Failed or Outcome.Timeout or Outcome.NoNetwork)
                    .OrderByDescending(x=>x.Utc).Take(25))info.WriteLine(row.Csv);
                info.WriteLine("\nCSV fields\nProfile is one-based, 0 means no profile. Negative timing means no response.");
                info.WriteLine("Probe / Candidate: A,B = endpoint times, C = engine confirmed, First/Second = endpoint results.");
                info.WriteLine("Discord: API or app page (slower or failed), gateway. YouTube: site, CDN. Telegram: DC2, DC4.");
                info.WriteLine("DiscordStart: A = verified page and script, B = verified gateway. Connected here means probes only. Stalled = client startup delayed.");
                info.WriteLine("Switch: Profile = new, A = previous, B = optional Telegram DC. Negative DC = media.");
                info.WriteLine("BrowserPackets: A = QUIC (1) or TCP (0), B = packets of at least 1 KiB in up to 5.2s, capped at 32 (-1 if unavailable). No payloads. Does not prove playback.");
                info.WriteLine("VoiceStats: RTT, loss in tenths of a percent, RTT variation, jitter buffer. No audio.");
                info.WriteLine("ProxyState: sessions, first connection setup time of latest route, reused sockets, incoming data seen.");
                info.WriteLine("Connection / Route: A = DC, B = elapsed ms. Telegram profile 1 = WS, 2 = main WS, 3 = WS DNS, 4 = TCP, 5 = public MTProxy.");
                info.WriteLine("Connection: B = open time, C = first reply after first packet (ms), D = warm socket (1).");
                info.WriteLine("VoiceDiscovery: Profile = actual UDP profile, A = initial profile when observed.");
                info.WriteLine("Pool: discovered, tested in batch, available, retired. No proxy credentials.");
                info.WriteLine("Timing: A = DC, B = TCP, C = TLS, D = WS, E = reply. Failure B = total elapsed.");
                info.WriteLine("Settings: A = low traffic, B = notifications, C = tray on startup. Since Windows 2.4.1 D = executable (1 standard, 2 copy, 0 unsupported), E = secure DNS. Mode: 0 = off or auto, see Status.");
                info.WriteLine("ProbeStages / CandidateStages on failure or missing confirmation: A = expected endpoints, B = DNS successes, C = connected TCP ports, D = confirmed ports, E = TLS handshakes.");
            }
            using(var csv=new StreamWriter(zip.CreateEntry("events.csv").Open(),new UTF8Encoding(true))){
                csv.WriteLine("UTC,Event,Service,Status,Profile,A,B,C,D,E,First,Second");
                foreach(var row in items)csv.WriteLine(row.Csv);
            }
        }catch{output.Dispose();File.Delete(file);throw;}
        return file;
    }
}
