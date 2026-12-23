using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Net;
using System.Linq;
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
        var dir=Directory.CreateTempSubdirectory("EchiZAP-tests-");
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
            using(var zip=ZipFile.OpenRead(log.Export(dir.FullName))){
                string Read(string path){using var r=new StreamReader(zip.GetEntry(path)!.Open());return r.ReadToEnd();}
                var csv=Read("events.csv");
                check(csv.Contains("ProbeStages,Discord,Unverified,2,2,2,2,0,0,")&&Read("summary.txt").Contains("TCP=2 engine=0 TLS=0"),"distinguish DNS, TCP, engine confirmation and TLS in exported diagnostics");
                check(zip.Entries.Count==2&&csv.Contains("Probe,Discord")&&!csv.Contains("secret")&&!Read("summary.txt").Contains("untrusted"),"ZIP only exports typed events");
            }
            now+=25*3600000;
            using(var zip=ZipFile.OpenRead(log.Export(dir.FullName))){
                using var rows=new StreamReader(zip.GetEntry("events.csv")!.Open());
                rows.ReadLine();check(rows.ReadLine()==null&&!File.Exists(file.FullName),"24 hour cutoff");
            }
            var wire=new Wire("test",1,IPAddress.Loopback);
            using var bridge=new TelegramBridge(wire,null);
            bridge.ConfigureCommunity(false,dir.FullName);
            check(bridge.Pool==null&&bridge.Port>0,"local bridge without public proxies");
        }finally{dir.Delete(true);}
    }
}
