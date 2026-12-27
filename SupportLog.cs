using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EchiZAP;

// Closed schema. No URLs, adapter names, IPs, user identifiers, free text or exception messages.
internal enum Area { App, Discord, YouTube, Telegram, Voice, Engine }
internal enum ActionKind { Start, Exit, Pause, Resume, Network, Mode, Probe, Candidate, Switch, VoiceStats,
    ProxyState, Connection, Route, Timing, Fault, Restart, Settings, Vpn, Media, Crash, Pool, Update, ProbeStages, CandidateStages, DiscordStart, FullCheck, FullCandidate, VoiceDiscovery, VideoWindow, VoicePackets, VoiceResult, BrowserMedia, BrowserPackets,
    VoiceAttempt, MediaRecovery, MediaProbe }
internal enum Outcome { Ok, Failed, Slow, Unverified, Timeout, Dns, Tls, Tcp, Http, WebSocket, NoReply, NoNetwork,
    Auto, Manual, Off, Backup, Faster, Waiting, Connected, Receiving, Stalled, Split, Direct, Tunnel, Unknown,
    Access, Storage, Busy, Cancelled, Partial }

// All released versions wrote every field. A partial record must never look
// like a successful Start (the zero values for Event, Service and Status).
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal readonly record struct LogItem([property:JsonRequired] long Utc,[property:JsonRequired] ActionKind Event,
    [property:JsonRequired] Area Service,[property:JsonRequired] Outcome Status,[property:JsonRequired] int Profile,
    [property:JsonRequired] int A,[property:JsonRequired] int B,[property:JsonRequired] int C,
    [property:JsonRequired] int D,[property:JsonRequired] int E,[property:JsonRequired] Outcome First,
    [property:JsonRequired] Outcome Second) {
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
    const int QueueLimit=4096;
    readonly Queue<(long Order,LogItem Item)>[] pending=[new(),new(),new(),new()];
    int queued;
    long sequence;
    readonly int limit;
    readonly Func<long> clock;
    bool enabled,writing;
    long queueDrops,writeDrops,evictions;
    long cleaned=-1;
    const long Hour=3600000;
    internal volatile bool WriteFailed;
    internal SupportLog(string path,int maxBytes=1024*1024,Func<long>? now=null){
        folder=path;limit=maxBytes;clock=now??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }
    // The writer queue and disk rotation share a policy.
    // Preserve call results and transitions ahead of repeated background checks.
    static int Priority(LogItem row)=>row.Event switch{
        ActionKind.Start or ActionKind.Exit or ActionKind.Vpn or ActionKind.Network or ActionKind.Switch or
        ActionKind.Pause or ActionKind.Resume or ActionKind.Crash or ActionKind.VoiceResult or ActionKind.VoiceAttempt=>3,
        ActionKind.Fault or ActionKind.Restart or ActionKind.DiscordStart or ActionKind.MediaRecovery=>2,
        ActionKind.BrowserPackets or ActionKind.BrowserMedia or ActionKind.MediaProbe when row.E>0=>2,
        _ when row.Service==Area.Voice=>2,
        ActionKind.BrowserPackets or ActionKind.ProbeStages or ActionKind.Media=>1,
        _=>0
    };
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
        if(r.MediaChecked)Add(ActionKind.Media,Area.YouTube,!r.Verified?Outcome.Unverified:r.Data.Ok?Outcome.Ok:Outcome.Failed,
            r.MediaProfile is >=0 and <32?r.MediaProfile.Value+1:profile,r.Data.Ms,candidate?1:0,second:Code(r.Data));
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
            int priority=Priority(item);
            if(queued==QueueLimit){
                int oldest=Array.FindIndex(pending,q=>q.Count>0);
                queueDrops++;
                if(oldest>priority)return;
                pending[oldest].Dequeue();queued--;
            }
            pending[priority].Enqueue((++sequence,item));queued++;
            if(writing)return;
            writing=true;_=Task.Run(Flush);
        }
    }
    void Flush(){
        lock(disk){
            while(true){
                LogItem[] batch;
                lock(gate){
                    if(queued==0){writing=false;return;}
                    batch=pending.SelectMany(q=>q).OrderBy(x=>x.Order).Select(x=>x.Item).ToArray();
                    foreach(var q in pending)q.Clear();
                    queued=0;
                }
                try{
                    Prepare(clock()/Hour);
                }catch{WriteFailed=true;writeDrops+=batch.Length;continue;}
                bool failed=false;
                foreach(var group in batch.GroupBy(x=>x.Utc/Hour)){
                    try{Append(group.Key,group);}
                    catch{failed=true;writeDrops+=group.Count();}
                }
                WriteFailed=failed;
            }
        }
    }
    // A compacted hour carries its own loss counter. It is replaced atomically
    // with the rows it describes and survives restarts without a second file.
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    readonly record struct Loss([property:JsonRequired] long Evicted,[property:JsonRequired] long Invalid);
    void Append(long hour,IEnumerable<LogItem> incoming){
        var path=FileName(hour);
        EnsureRegular(path);
        string text=string.Concat(incoming.Select(row=>JsonSerializer.Serialize(row)+"\n"));
        using(var file=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read)){
            // Separate a torn final record from the next successful append.
            if(file.Length>0){file.Seek(-1,SeekOrigin.End);if(file.ReadByte()!='\n')text="\n"+text;}
            if(file.Length+text.Length<=limit){file.Write(Encoding.ASCII.GetBytes(text));return;}
        }
        var rows=new List<LogItem>();
        var loss=ReadHour(hour,rows);
        rows.AddRange(incoming);
        var lines=rows.Select(x=>JsonSerializer.Serialize(x)).ToArray();
        // Reserve room for the largest possible numeric header and a short run of appends.
        int remaining=limit-limit/8-JsonSerializer.Serialize(new Loss(long.MaxValue,long.MaxValue)).Length-1;
        var keep=new bool[rows.Count];
        int removed=rows.Count;
        for(int p=pending.Length-1;p>=0;p--)
            for(int i=rows.Count-1;i>=0;i--){
                if(Priority(rows[i])!=p||lines[i].Length+1>remaining)continue;
                keep[i]=true;remaining-=lines[i].Length+1;removed--;
            }
        string header=JsonSerializer.Serialize(new Loss(loss.Evicted+removed,loss.Invalid));
        if(header.Length+1>limit)throw new IOException();
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var target=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(target,Encoding.ASCII){NewLine="\n"}){
                writer.WriteLine(header);
                for(int i=0;i<lines.Length;i++)if(keep[i])writer.WriteLine(lines[i]);
            }
            File.Move(temp,path,true);
            evictions+=removed;
        }finally{if(File.Exists(temp))File.Delete(temp);}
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
            if(stem.Length>7 && long.TryParse(stem.AsSpan(7),out long n) && file==FileName(n) && (n<hour-24||n>hour)){
                EnsureRegular(file);File.Delete(file);
            }
        }
        cleaned=hour;
    }
    Loss ReadHour(long hour,List<LogItem> rows){
        string path=FileName(hour);
        if(!File.Exists(path))return default;
        EnsureRegular(path);
        // Tolerate a small torn tail without importing an unbounded file.
        if(new FileInfo(path).Length>limit+1024L)throw new InvalidDataException();
        long removed=0,invalid=0;
        bool first=true;
        foreach(var line in File.ReadLines(path)){
            bool header=first&&line.StartsWith("{\"Evicted\":",StringComparison.Ordinal);
            first=false;
            if(line.Length is <2 or >512){invalid++;continue;}
            try{
                if(header){
                    var loss=JsonSerializer.Deserialize<Loss>(line);
                    if(loss.Evicted is >=0 and <=int.MaxValue&&loss.Invalid is >=0 and <=int.MaxValue){
                        removed=loss.Evicted;invalid=loss.Invalid;continue;
                    }
                }else{
                    var row=JsonSerializer.Deserialize<LogItem>(line);
                    if(row.Valid&&row.Utc>0&&row.Utc/Hour==hour){rows.Add(row);continue;}
                }
            }catch(JsonException){}
            invalid++;
        }
        return new(removed,invalid);
    }
    internal void Stop(bool recordExit=true){
        if(recordExit)Add(ActionKind.Exit);
        On(false);
    }
    static void WriteMeasurements(TextWriter info,List<LogItem> items){
        LogItem[] Rows(Area service,ActionKind kind)=>items.Where(x=>x.Service==service&&x.Event==kind).ToArray();
        var calls=Rows(Area.Voice,ActionKind.VoiceAttempt);
        var quality=Rows(Area.Voice,ActionKind.VoiceStats);
        var packets=Rows(Area.Voice,ActionKind.VoicePackets);
        var results=Rows(Area.Voice,ActionKind.VoiceResult);
        info.WriteLine("\nDiscord RTC  |  Client observations");
        info.WriteLine($"VoiceAttempt  attempts={calls.Length}  connected={calls.Count(x=>x.Status==Outcome.Connected)}  no_route={calls.Count(x=>x.Status==Outcome.NoReply)}  cancelled={calls.Count(x=>x.Status==Outcome.Cancelled)}");
        foreach(var g in calls.GroupBy(x=>x.Profile).OrderBy(g=>g.Key))
            info.WriteLine($"UDP base={g.Key}  attempts={g.Count()}  connected={g.Count(x=>x.Status==Outcome.Connected)}  no_route={g.Count(x=>x.Status==Outcome.NoReply)}  backup={g.Count(x=>x.Second==Outcome.Backup)}  unverified={g.Count(x=>x.Second==Outcome.Unverified)}");
        info.WriteLine($"VoiceStats  samples={quality.Length}  receiving={quality.Count(x=>x.Status==Outcome.Receiving)}  stalled={quality.Count(x=>x.Status==Outcome.Stalled)}  waiting={quality.Count(x=>x.Status==Outcome.Waiting)}");
        info.WriteLine($"VoicePackets  samples={packets.Length}  receiving={packets.Count(x=>x.Status==Outcome.Receiving)}  no_reply={packets.Count(x=>x.Status==Outcome.NoReply)}  unavailable={packets.Count(x=>x.Status is Outcome.Unverified or Outcome.Failed)}");
        info.WriteLine($"VoiceResult  traces={results.Length}  connected={results.Count(x=>x.Status==Outcome.Connected)}  no_reply={results.Count(x=>x.Status==Outcome.NoReply)}");
        info.WriteLine("Only VoiceAttempt counts RTC attempts. Older logs can have traces only. A connection does not confirm audible sound.");
        var starts=Rows(Area.YouTube,ActionKind.BrowserMedia);
        var browser=Rows(Area.YouTube,ActionKind.BrowserPackets);
        var recovery=Rows(Area.YouTube,ActionKind.MediaRecovery);
        info.WriteLine("\nYouTube browser  |  Packet samples do not establish playback");
        info.WriteLine($"BrowserMedia  observations={starts.Length}  QUIC_suppressed={starts.Count(x=>x.A==1&&x.B==1)}");
        foreach(int transport in new[]{0,1}){
            var g=browser.Where(x=>x.A==transport).ToArray();
            info.WriteLine($"BrowserPackets {(transport==0?"TCP":"QUIC")}  samples={g.Length}  burst={g.Count(x=>x.B>=32)}  partial={g.Count(x=>x.B is >0 and <32)}  zero={g.Count(x=>x.B==0)}  unavailable={g.Count(x=>x.B<0)}");
        }
        var checks=Rows(Area.YouTube,ActionKind.MediaProbe);
        info.WriteLine($"MediaProbe  warmup={checks.Count(x=>x.E==0)}  recovery={checks.Count(x=>x.E>0)}  unverified={checks.Count(x=>x.Status==Outcome.Unverified)}");
        foreach(var g in checks.Where(x=>x.E>0).GroupBy(x=>x.Profile).OrderBy(g=>g.Key))
            info.WriteLine($"Recovery probe profile={g.Key}  samples={g.Count()}  verified_ok={g.Count(x=>x.Status==Outcome.Ok)}  tls={g.Count(x=>x.C==1)}");
        var trials=browser.Where(x=>x.A==0&&x.E>0).ToArray();
        info.WriteLine($"Temporary TCP subset  samples={trials.Length}  burst={trials.Count(x=>x.B>=32)}  short={trials.Count(x=>x.B is >=0 and <=3)}  unavailable={trials.Count(x=>x.B<0)}");
        info.WriteLine($"MediaRecovery  started={recovery.Count(x=>x.Status==Outcome.Waiting)}  backup={recovery.Count(x=>x.Status==Outcome.Backup)}  kept={recovery.Count(x=>x.Status==Outcome.Ok)}  failed={recovery.Count(x=>x.Status==Outcome.Failed)}  unverified={recovery.Count(x=>x.Status==Outcome.Unverified)}  cancelled={recovery.Count(x=>x.Status==Outcome.Cancelled)}  busy={recovery.Count(x=>x.Status==Outcome.Busy)}");
        foreach(var g in Rows(Area.YouTube,ActionKind.Media).GroupBy(x=>x.B==1))
            info.WriteLine($"YouTube media HTTPS {(g.Key?"Candidate":"Probe")}  checks={g.Count()}  failures={g.Count(x=>x.Status==Outcome.Failed)}  unverified={g.Count(x=>x.Status==Outcome.Unverified)}");
    }
    internal string Export(string destination){
        Flush();
        long now,queue,storage,rotation,evicted=0,invalid=0;
        int oversized=0,unreadable=0;
        List<string> gaps=new();
        List<LogItem> items=new();
        lock(disk){
            now=clock();
            Prepare(now/Hour);
            for(long h=now/Hour-24;h<=now/Hour;h++){
                string hour=DateTimeOffset.FromUnixTimeMilliseconds(h*Hour).UtcDateTime.ToString("yyyy-MM-dd HH:00",CultureInfo.InvariantCulture);
                try{
                    var loss=ReadHour(h,items);
                    evicted+=loss.Evicted;invalid+=loss.Invalid;
                    if(loss!=default)gaps.Add($"{hour} UTC  evicted={loss.Evicted}  invalid={loss.Invalid}");
                }catch(InvalidDataException){oversized++;gaps.Add($"{hour} UTC  oversized file, event count unknown");}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){unreadable++;gaps.Add($"{hour} UTC  unreadable file, event count unknown");}
            }
            storage=writeDrops;rotation=evictions;
            lock(gate)queue=queueDrops;
        }
        items=items.Where(x=>x.Utc>=now-24*Hour&&x.Utc<=now).OrderBy(x=>x.Utc).ToList();
        string stamp=DateTimeOffset.FromUnixTimeMilliseconds(now).UtcDateTime.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture);
        string file=Path.Combine(destination,$"EchiZAP-logs-{stamp}-{Guid.NewGuid().ToString("N")[..5]}.zip");
        using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            using var zip=new ZipArchive(output,ZipArchiveMode.Create,true);
            using(var info=new StreamWriter(zip.CreateEntry("summary.txt").Open(),new UTF8Encoding(true))){
                info.WriteLine($"EchiZAP {Version}  |  avgrain  |  {(OperatingSystem.IsMacOS()?"macOS":"Windows")} {Environment.OSVersion.Version}");
                info.WriteLine($"Last 24 hours, UTC  |  Events {items.Count}  |  Logging {(Enabled?"on":"off")}  |  Dropped this session {queue+storage+rotation}");
                info.WriteLine($"Session losses  queue={queue}  storage={storage}  rotation={rotation}");
                info.WriteLine($"Hourly files overlapping this window  evicted={evicted}  invalid={invalid}  oversized={oversized}  unreadable={unreadable}");
                info.WriteLine("Hourly counts include earlier sessions and may overlap session losses or precede the cutoff. Older versions did not count evictions.");
                if(items.Count!=0)info.WriteLine($"Retained events UTC  first={items[0].Stamp}  last={items[^1].Stamp}  (gaps possible)");
                foreach(string gap in gaps)info.WriteLine(gap);
                info.WriteLine("Only EchiZAP events. Connection times in ms. No account data or message contents.");
                if(items.Count==0)info.WriteLine("No events available. Enable logging and reproduce the issue.");
                WriteMeasurements(info,items);
                info.WriteLine("\nService checks  |  Separate from calls and browser traffic");
                foreach(var g in items.Where(x=>x.Event is ActionKind.Probe or ActionKind.Candidate).GroupBy(x=>(x.Service,x.Event))){
                    var ms=g.Where(x=>x.C==1&&x.A>=0&&x.B>=0).Select(x=>Math.Max(x.A,x.B)).Order().ToArray();
                    string p95=ms.Length==0?"n/a":ms[(int)Math.Ceiling(.95*ms.Length)-1].ToString();
                    info.WriteLine($"{g.Key.Service} {g.Key.Event}  checks={g.Count()}  failures={g.Count(x=>x.C==1&&x.Status==Outcome.Failed)}  unverified={g.Count(x=>x.C==0)}  p95={p95} ms");
                }
                var latestStart=items.LastOrDefault(x=>x.Event==ActionKind.Start).Utc;
                foreach(var group in items.Where(x=>x.Utc>=latestStart&&x.Event==ActionKind.ProbeStages).GroupBy(x=>x.Service)){
                    var s=group.Last();
                    info.WriteLine($"{s.Service} latest failed or unverified check: expected={s.A} resolved={s.B} TCP={s.C} engine={s.D} TLS={s.E}");
                }
                info.WriteLine($"Profile changes {items.Count(x=>x.Event==ActionKind.Switch)}");
                info.WriteLine("\nLatest RTC attempts and media decisions");
                foreach(var row in items.Where(x=>x.Event==ActionKind.VoiceAttempt||
                    x.Event==ActionKind.MediaRecovery&&x.Status is not (Outcome.Waiting or Outcome.Busy)).TakeLast(16).Reverse())info.WriteLine(row.Csv);
                info.WriteLine("\nLatest issues and switches outside candidate tests");
                foreach(var row in items.Where(x=>x.Event is not (ActionKind.Candidate or ActionKind.CandidateStages or ActionKind.FullCandidate)&&
                    !(x.Event==ActionKind.Media&&x.B==1)&&
                    (x.Event is ActionKind.Switch or ActionKind.Fault or ActionKind.Crash||
                    x.Status is Outcome.Stalled or Outcome.Slow or Outcome.Failed or Outcome.Timeout or Outcome.NoNetwork))
                    .TakeLast(25).Reverse())info.WriteLine(row.Csv);
                info.WriteLine("\nCSV fields\nProfile is one-based, 0 means no profile. Negative timing means no response.");
                info.WriteLine("Probe / Candidate: A,B = endpoint times, C = engine confirmed, First/Second = endpoint results.");
                info.WriteLine("Discord: API or app page (slower or failed), gateway. YouTube: site, CDN. Telegram: DC2, DC4.");
                info.WriteLine("DiscordStart: A = verified page and script, B = verified gateway. Connected here means probes only. Stalled = client startup delayed.");
                info.WriteLine("Switch: Profile = new, A = previous, B = optional Telegram DC. Negative DC = media.");
                info.WriteLine("BrowserMedia records a new media connection. A = QUIC (1) or TCP (0), B = intentional QUIC suppression (1).");
                info.WriteLine("BrowserPackets: A = QUIC (1) or TCP (0), B = packets of at least 1 KiB in up to 5.2s, capped at 32 (-1 if unavailable). No payloads. Does not prove playback.");
                info.WriteLine("Media records a YouTube media HTTPS check. Profile = media profile, A = elapsed ms, B = candidate (1) or active check (0).");
                info.WriteLine("MediaProbe is one HTTPS probe. A = ms or -1, B = TCP opened, C = TLS completed, D = initial profile, E = comparison number (0 for warm-up). First = raw probe result.");
                info.WriteLine("MediaRecovery records a comparison. Profile = current or selected, A = previous, B = packets in last short sample (0-3), C = short samples, D = comparison ms. First = initial probe result. Waiting starts a check. Backup is temporary for a new connection. Ok keeps the profile. Cancelled means stale. Busy means duplicate or at capacity.");
                info.WriteLine("MediaRecovery E is the comparison number in this app session. BrowserMedia and BrowserPackets E refer to that number for a temporary TCP profile, otherwise 0.");
                info.WriteLine("VoiceAttempt records RTC setup. Connected = RTC established, NoReply = NO_ROUTE, Cancelled = attempt ended early. Profile = base UDP (1-9, 0 unknown), A = elapsed ms, B = distinct UDP echoes, C = engine confirmations, D = last applied profile (0 unknown), E = tried profile bit mask.");
                info.WriteLine("VoiceAttempt First = Auto or Manual. Second = Backup selected, Unverified excluded from scoring, Connected with transport RTT, or Waiting for more than profile evidence.");
                info.WriteLine("VoicePackets counts outgoing, marked and incoming packets. VoiceResult records discovery outcome, echoes, outgoing, marked, incoming and elapsed ms. These can refer to the same attempt.");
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
