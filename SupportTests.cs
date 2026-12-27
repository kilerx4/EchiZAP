using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Net;
using System.Linq;
using System.Threading;
namespace EchiZAP;

internal static class SupportTests {
    internal static void Run(Action<bool,string> check){
        var key=new string('a',32);
        var url="https://t.me/proxy?server=example.org&port=443&secret="+key;
        var link="<a href='"+url.Replace("&","&amp;")+"'>test</a>";
        check(PublicNode.Extract(link+link).Count==1,"feed deduplication and HTML decoding");
        check(PublicNode.Parse(url.Replace("https://t.me/","tg://"))!=null,"tg link");
        check(PublicNode.Parse(url.Replace(key,"ee"+key+"6578616d706c652e6f7267"))!=null,"domain secret");
        check(PublicNode.Parse(url.Replace(key,Convert.ToBase64String(new byte[16]).TrimEnd('=')))!=null,"base64 secret");
        check(new[]{"127.0.0.1","127.1","169.254.169.254","10.0.0.2","::1","192.168.1.1","100.64.0.1","172.20.1.1","224.0.0.1","x.local","h%0D%0A.org","example.org."}
            .All(h=>PublicNode.Parse(url.Replace("example.org",h))==null),"reject private and ambiguous addresses");
        check(PublicNode.Parse(url+"&port=443")==null&&PublicNode.Parse(url.Replace("443","22"))==null&&
              PublicNode.Parse(url.Replace("t.me","t.me.other"))==null&&PublicNode.Parse(url.Replace(key,"abcd"))==null,"strict links");
        var node=new NodeState{Node=PublicNode.Parse(url)!};
        long t=100;
        node.Update(t,50,6,true);node.Update(t,-1,0,true);
        for(int i=1;i<=240;i++)if(node.Update(t+=3600,-1,0,true))throw new Exception("early retirement");
        check(node.FailedSeconds==864000&&node.Update(++t,-1,0,true),"strictly more than ten days");
        node.Update(t,50,6,true);node.Update(t,-1,0,true);node.Update(t+=3600,-1,0,false);node.Update(t+=864000,-1,0,true);
        check(node.FailedSeconds==0,"recovery and offline time");
        SupportLogTests.Run(check);
        var dir=Directory.CreateTempSubdirectory("EchiZAP-tests-");
        try{
            var wire=new Wire("test",1,IPAddress.Loopback);
            using var bridge=new TelegramBridge(wire,null);
            bridge.ConfigureCommunity(false,dir.FullName);
            check(bridge.Pool==null&&bridge.Port>0,"local bridge without public proxies");
        }finally{dir.Delete(true);}
    }
}

internal static class SupportLogTests {
    const long Hour=3600000;
    static (string Csv,string Summary,int Count) ReadZip(SupportLog log,DirectoryInfo dir){
        using var zip=ZipFile.OpenRead(log.Export(dir.FullName));
        if(zip.Entries.Count!=2)throw new InvalidDataException("Unexpected support ZIP entry");
        string Read(string path){using var reader=new StreamReader(zip.GetEntry(path)!.Open());return reader.ReadToEnd();}
        var csv=Read("events.csv");
        return (csv,Read("summary.txt"),csv.Count(c=>c=='\n')-1);
    }
    internal static void Run(Action<bool,string> check){
        var dir=Directory.CreateTempSubdirectory("EchiZAP-support-");
        try{
            long now=1700000000000;
            var log=new SupportLog(dir.FullName,4096,()=>now);
            log.Add(ActionKind.Start);
            check(!dir.EnumerateFiles().Any(),"disabled log");
            log.On(true);Parallel.For(0,200,i=>log.Add(ActionKind.Probe,Area.Discord,a:i));
            log.Probe(0,2,new(new(-1,"timeout"),new(-1,"timeout"),"API","Gateway",false){Stages=new(2,2,2,0,0)});
            log.Stop();
            var file=dir.EnumerateFiles().Single();
            check(file.Length is >0 and <=4096,"bounded concurrent writes");
            File.AppendAllText(file.FullName,"broken\n{\"Utc\":"+now+",\"text\":\"secret=untrusted\"}\n");
            var export=ReadZip(log,dir);
            check(export.Csv.Contains("ProbeStages,Discord,Unverified,2,2,2,2,0,0,")&&export.Summary.Contains("TCP=2 engine=0 TLS=0"),"distinguish DNS, TCP, engine confirmation and TLS in exported diagnostics");
            check(export.Csv.Contains("Probe,Discord")&&!export.Csv.Contains("secret")&&!export.Csv.Contains("Start,App")&&
                !export.Summary.Contains("untrusted")&&export.Summary.Contains("invalid=2 "),"ZIP only exports typed events");
            now+=25*Hour;
            check(ReadZip(log,dir).Count==0&&!File.Exists(file.FullName),"24 hour cutoff");
            Burst(check,dir.CreateSubdirectory("burst"));
            Rotation(check,dir.CreateSubdirectory("rotation"));
            Legacy(check,dir.CreateSubdirectory("legacy"));
            Retention(check,dir.CreateSubdirectory("retention"));
            Measurements(check,dir.CreateSubdirectory("measures"));
            var blocked=Path.Combine(dir.FullName,"blocked");
            File.WriteAllText(blocked,"");
            log=new SupportLog(blocked);log.On(true);log.Add(ActionKind.Start);log.Stop(false);
            File.Delete(blocked);
            check(log.WriteFailed&&ReadZip(log,dir).Summary.Contains("storage=1 "),"failed writes counted separately");
        }finally{dir.Delete(true);}
    }
    static void Burst(Action<bool,string> check,DirectoryInfo dir){
        long now=1700000000000;
        var log=new SupportLog(dir.FullName,now:()=>now);
        log.On(true);
        log.Add(ActionKind.Start);
        for(int i=0;i<5;i++)log.Add(ActionKind.VoiceAttempt,Area.Voice,Outcome.NoReply,i+1);
        for(int i=0;i<1296;i++){now+=1000;log.Add(ActionKind.Candidate,Area.YouTube,a:i);}
        log.Stop(false);
        var result=ReadZip(log,dir);
        var size=dir.EnumerateFiles("*.jsonl").Single().Length;
        check(!log.WriteFailed&&size is >131072 and <=1048576&&result.Count==1302&&result.Csv.Contains("Start,App")&&
            result.Summary.Contains("VoiceAttempt  attempts=5  connected=0  no_route=5")&&result.Summary.Contains("Dropped this session 0")&&
            result.Summary.Contains("first=2023-11-14 22:13:20.000  last=2023-11-14 22:34:56.000"),
            "1302 events keep the hour start, five early RTC failures and exact UTC bounds");
    }
    static void Rotation(Action<bool,string> check,DirectoryInfo dir){
        const long now=1700000000000;
        // Hold the async writer after it takes its first batch, forcing queue pressure.
        using var release=new ManualResetEventSlim();
        int owner=Environment.CurrentManagedThreadId;
        long Clock(){if(Environment.CurrentManagedThreadId!=owner)release.Wait(TimeSpan.FromSeconds(10));return now;}
        var log=new SupportLog(dir.FullName,4096,Clock);
        log.On(true);
        try{
            log.Add(ActionKind.Start);log.Add(ActionKind.Vpn);log.Add(ActionKind.Switch,Area.YouTube);
            log.Add(ActionKind.VoiceStats,Area.Voice,Outcome.Stalled);
            log.Add(ActionKind.VoiceAttempt,Area.Voice,Outcome.NoReply);
            // More than two full queues even if the worker has detached a full batch.
            for(int i=0;i<9200;i++)log.Add(ActionKind.Candidate,Area.Discord,a:i);
            log.Add(ActionKind.MediaRecovery,Area.YouTube,Outcome.Backup);
        }finally{release.Set();}
        log.Stop(false);
        log.On(true);
        for(int i=0;i<100;i++)log.Add(ActionKind.Probe,Area.YouTube,a:i);
        log.Stop(false);
        var r=ReadZip(log,dir);
        int missing=9306-r.Count;
        check(!log.WriteFailed&&dir.EnumerateFiles("*.jsonl").Single().Length<=4096&&!dir.EnumerateFiles("*.tmp").Any()&&
            missing>9000&&r.Summary.Contains("Dropped this session "+missing)&&!r.Summary.Contains("queue=0 ")&&
            new[]{"Start,App","Vpn,App","Switch,YouTube","VoiceStats,Voice","VoiceAttempt,Voice","MediaRecovery,YouTube"}.All(x=>r.Csv.Contains(x)),
            "bounded writer and hourly rotation protect RTC, routing and recovery events and count all losses");
        string count=r.Summary.Split("rotation=")[1].Split('\r','\n')[0];
        var reopened=new SupportLog(dir.FullName,4096,()=>now);
        var again=ReadZip(reopened,dir);
        check(count!="0"&&again.Count==r.Count&&again.Summary.Contains("evicted="+count+" ")&&again.Summary.Contains("Dropped this session 0"),
            "hourly eviction counts survive restart without inflating the next session");
        reopened.On(true);
        for(int i=0;i<200;i++)reopened.Add(ActionKind.Probe,Area.YouTube);
        reopened.Stop(false);
        var final=ReadZip(reopened,dir);
        check(final.Summary.Contains("evicted="+(long.Parse(count)+r.Count+200-final.Count)+" "),"multiple rotations preserve cumulative hourly loss");
    }
    static void Legacy(Action<bool,string> check,DirectoryInfo dir){
        const long now=1700000000000;
        string PathAt(long time)=>Path.Combine(dir.FullName,"events-"+(time/Hour)+".jsonl");
        string Row(long time)=>"{\"Utc\":"+time+",\"Event\":32,\"Service\":2,\"Status\":19,\"Profile\":3,\"A\":0,\"B\":32,\"C\":0,\"D\":0,\"E\":0,\"First\":0,\"Second\":0}";
        long cutoff=now-24*Hour;
        File.WriteAllText(PathAt(cutoff),Row(cutoff-1)+"\n"+Row(cutoff)+"\n");
        File.WriteAllText(PathAt(now),Row(now+1)+"\n"+Row(now-1)+"\n"+Row(now)[..^1]+",\"url\":\"secret\"}\n{\"Utc\":");
        File.WriteAllText(PathAt(now-Hour),new string('x',6144));
        var log=new SupportLog(dir.FullName,4096,()=>now);
        log.On(true);log.Add(ActionKind.Start);log.Stop(false);
        var r=ReadZip(log,dir);
        check(r.Count==3&&r.Csv.Contains("BrowserPackets,YouTube,Receiving,3,0,32")&&r.Csv.Contains("Start,App")&&
            r.Summary.Contains("invalid=2  oversized=1")&&r.Summary.Contains("first=2023-11-13 22:13:20.000"),
            "legacy numeric rows, exact UTC cutoff, future rows, torn append recovery and oversized file reporting");
    }
    static void Retention(Action<bool,string> check,DirectoryInfo dir){
        long now=1700000000000;
        var log=new SupportLog(dir.FullName,4096,()=>now);
        for(int i=0;i<28;i++){
            now+=Hour;log.On(true);log.Add(ActionKind.Start);log.Stop(false);
        }
        bool bounded=dir.EnumerateFiles("*.jsonl").Count()==25&&ReadZip(log,dir).Count==25;
        now++;
        check(bounded&&ReadZip(log,dir).Count==24,"at most 25 UTC hour files and a precise rolling 24-hour export");
    }
    static void Measurements(Action<bool,string> check,DirectoryInfo dir){
        const string privateText="https://example.org/secret?ip=192.0.2.1";
        var log=new SupportLog(dir.FullName);
        log.On(true);
        log.Probe(1,2,new(new(30),new(60),privateText,privateText){MediaChecked=true,MediaProfile=4});
        log.Probe(1,3,new(new(30),new(-1,privateText),privateText,privateText){MediaChecked=true},true);
        log.Probe(0,4,new(new(20),new(25),privateText,privateText));
        log.Add(ActionKind.VoiceAttempt,Area.Voice,Outcome.Connected,4,550,2,1,4,8,Outcome.Auto,Outcome.Connected);
        log.Add(ActionKind.VoiceAttempt,Area.Voice,Outcome.Cancelled);
        log.Add(ActionKind.VoiceResult,Area.Voice,Outcome.NoReply);
        log.Add(ActionKind.BrowserMedia,Area.YouTube,Outcome.Unverified,2,1,1);
        foreach(int b in new[]{-1,0,1,32})log.Add(ActionKind.BrowserPackets,Area.YouTube,b==32?Outcome.Receiving:Outcome.Unverified,4,0,b,e:5);
        log.Add(ActionKind.BrowserPackets,Area.YouTube,Outcome.Unverified,4,1,0);
        log.Add(ActionKind.MediaProbe,Area.YouTube,Outcome.Timeout,2,-1,1,0,1,5,Outcome.Timeout);
        log.Add(ActionKind.MediaProbe,Area.YouTube,Outcome.Ok,4,126,1,1,0,5,Outcome.Ok);
        log.Add(ActionKind.MediaProbe,Area.YouTube,Outcome.Unverified,2,-1,1,0,1,0,Outcome.Timeout);
        log.Add(ActionKind.MediaRecovery,Area.YouTube,Outcome.Waiting,2,2,1,2,e:5);
        log.Add(ActionKind.MediaRecovery,Area.YouTube,Outcome.Backup,4,2,1,2,880,5,Outcome.Http);
        log.Stop(false);
        var r=ReadZip(log,dir);
        var text=r.Summary+r.Csv+File.ReadAllText(dir.EnumerateFiles("*.jsonl").Single().FullName);
        check(!text.Contains("example.org")&&!text.Contains("192.0.2.1")&&!text.Contains(privateText)&&
            r.Csv.Contains("Media,YouTube,Ok,5,60")&&r.Csv.Contains("MediaRecovery,YouTube,Backup,4,2,1,2,880,5,Http"),
            "closed diagnostic schema preserves actual media profile and numeric comparison ID only");
        check(new[]{"VoiceAttempt  attempts=2  connected=1  no_route=0  cancelled=1","VoiceResult  traces=1  connected=0  no_reply=1",
            "BrowserMedia  observations=1  QUIC_suppressed=1","BrowserPackets TCP  samples=4  burst=1  partial=1  zero=1  unavailable=1",
            "BrowserPackets QUIC  samples=1  burst=0  partial=0  zero=1","Temporary TCP subset  samples=4  burst=1  short=2  unavailable=1","MediaRecovery  started=1  backup=1",
            "MediaProbe  warmup=1  recovery=2  unverified=1","Recovery probe profile=4  samples=1  verified_ok=1  tls=1",
            "YouTube media HTTPS Probe  checks=1  failures=0","YouTube media HTTPS Candidate  checks=1  failures=1",
            "Discord Probe  checks=1"}.All(x=>r.Summary.Contains(x)),
            "RTC attempts, discovery traces, TCP, QUIC, recovery, HTTPS and candidate counts stay separate");
    }
}
