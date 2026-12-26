using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Net.NetworkInformation;
using System.Collections.Generic;
using System.Text.Json;
namespace EchiZAP;

internal static class Catalog{
    static string[] Load(string name){
        using var r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Bin/"+name+".txt")!);
        return r.ReadToEnd().Split('\n',StringSplitOptions.RemoveEmptyEntries).Where(x=>x.Contains('|')).Select(x=>x.Split('|')[0]).ToArray();
    }
    static readonly string[] ruPlans=Load("plans"),ruVoices=Load("voice");
    static readonly string[] enPlans={"Fake + SNI","Overlap 681","Fake + overlap","Split SNI 568","Reverse SNI 2","Domain label 620","First byte","Reverse byte","TLS header 681","TLS + reverse SLD","Repeated fake","Fake with ACK","TLS with ACK 620","Reverse SNI overlap","Double split","Overlap 620","Fake split 568","Fake disorder","Host split","Double TLS","GD · two bytes","GD · reverse 2","GD · seq + reverse","GD · checksum + reverse","GD · two fakes","GD · seq + split","One fake + SNI","Domain end 681","Flow · seq","Reverse with ACK","Reverse SLD split","Direct TLS"};
    public static string[] Names=>Ui.En?enPlans:ruPlans;
    public static string[] Voices=>Ui.En?ruVoices.Take(8).Append("Direct UDP").ToArray():ruVoices;
    public static string[] Routes=>new[]{"WS · Telegram",Ui.L("WS · основной узел","WS · main host"),"WS · DNS",Ui.L("TCP · напрямую","TCP · direct")};
    [DllImport("iphlpapi.dll")]static extern int GetIpNetTable(IntPtr list,ref int length,bool sort);
    static string GatewayId(int index,byte[] address){
        int length=0;GetIpNetTable(IntPtr.Zero,ref length,false);
        if(length<=0||length>16777216)return "";
        var mem=Marshal.AllocHGlobal(length);
        try{
            if(GetIpNetTable(mem,ref length,false)!=0)return "";
            int num=Math.Min((length-4)/24,Marshal.ReadInt32(mem));
            for(int i=0;i<num;i++){
                var row=mem+4+24*i;
                if(Marshal.ReadInt32(row)==index&&Marshal.ReadInt32(row,16)==BitConverter.ToInt32(address,0)){
                    int size=Marshal.ReadInt32(row,4);
                    if(size<=0||size>8)return "";
                    byte[] b=new byte[size];Marshal.Copy(row+8,b,0,size);return Convert.ToHexString(b);
                }
            }
        }finally{Marshal.FreeHGlobal(mem);}
        return "";
    }
    public static string Network(Wire w){
        var ni=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.Name==w.Name);
        var gw=ni?.GetIPProperties().GatewayAddresses.Select(g=>g.Address).FirstOrDefault(a=>a.GetAddressBytes().Length==4);
        string tag=ni?.Id+"|"+gw+"|"+(gw==null?"":GatewayId(w.Index,gw.GetAddressBytes()));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tag)))[..16];
    }
}
internal record Tick(long Time,int Id,int Ms,bool Active);
internal record Result(int Id,int Count,int Wins,int Last,int Median,int Score,long Age,int Streak);
internal partial class Ranking {
    public List<Tick> Samples {get;set;}=new();
    public int Winner {get;set;}
    public long Switched {get;set;}
    public long Pause {get;set;}
    public static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public void Add(int id,int ms,bool active){
        long now=Now;
        Samples.Add(new(now,id,ms,active));
        if(Samples.Count%32==0)Trim(now);
    }
    public void Trim(long now)=>Samples.RemoveAll(x=>x.Time<now-86400||x.Time>now+90||x.Id<0||x.Id>=32);
    public Result Stats(int id,long now){
        var recent=Samples.AsEnumerable().Reverse().Where(x=>x.Id==id&&x.Time>=now-86400&&x.Ms!=-2).Take(12).ToArray();
        int n=recent.Length;
        var latency=recent.Where(x=>x.Ms>=0).Select(x=>x.Ms).Order().ToArray();
        int success=latency.Length,med=success==0?-1:latency[success/2];
        int jitter=success<2?0:latency[(success-1)*9/10]-latency[(success-1)/5];
        int bad=recent.TakeWhile(x=>x.Ms<0||x.Ms>2500).Count();
        int score=success==0?999999:med+Math.Clamp(jitter/3,0,500)+(n-success)*3500/n+bad*600+240/success;
        return new(id,n,success,n==0?-1:recent[0].Ms,med,score,n==0?long.MaxValue:now-recent[0].Time,bad);
    }
    public IEnumerable<Result> Table(int count)=>Enumerable.Range(0,count).Select(i=>Stats(i,Now)).OrderBy(x=>x.Score);
    public int ConfirmedCount=>Samples.Where(x=>x.Ms!=-2&&x.Time>=Now-86400).Select(x=>x.Id).Distinct().Count();
    public int Candidate(int current){
        var list=Table(32).Where(x=>x.Id!=current).ToArray();
        int[] priority={13,0,27,5,4,30,15,14,1,11,10,17,18,28,21,24,29};
        var pending=list.Where(x=>(x.Count==0||x.Age>7200)&&!Samples.Any(s=>s.Id==x.Id&&s.Ms==-2&&s.Time>=Now-1200)).OrderByDescending(x=>x.Age).ThenBy(x=>Array.IndexOf(priority,x.Id) is int p && p>=0?p:99).ToArray();
        var more=list.Where(x=>x.Wins==1&&x.Count==1&&x.Age>=18).OrderBy(x=>x.Score).FirstOrDefault();
        if(more!=null && (Samples.Count%3!=0||pending.Length==0))return more.Id;
        if(pending.Length!=0)return pending[0].Id;
        var standby=list.Where(x=>x.Wins>0&&x.Age>150).OrderBy(x=>x.Score).FirstOrDefault();
        if(standby!=null&&Samples.Count%3!=0)return standby.Id;
        return list.OrderBy(x=>Samples.LastOrDefault(s=>s.Id==x.Id)?.Time??0).First().Id;
    }
    public int Select(int current,bool emergency=false){
        long now=Now;
        if(now<Pause||now-Switched<45)return current;
        var cur=Stats(current,now);
        bool fail=emergency||cur.Streak>=3;
        var best=Table(32).FirstOrDefault(x=>x.Id!=current&&x.Wins>0&&x.Last>=0&&x.Last<=2500&&x.Age<=1800&&
            (fail||x.Wins>=2&&x.Wins*5>=x.Count*4));
        if(best==null)return current;
        if(!fail&&(cur.Wins<2||cur.Streak>0||now-Switched<120||cur.Score-best.Score<Math.Max(90,cur.Score*.22)))return current;
        Winner=best.Id;Switched=now;return Winner;
    }
}
internal class Journal {
    public int DiscordProbeVersion {get;set;}
    public int YouTubeProbeVersion {get;set;}
    public int? YouTubePageWinner {get;set;}
    public Ranking[] Sets {get;set;}=Enumerable.Range(0,7).Select(_=>new Ranking()).ToArray();
    public int VoiceIndex{get;set;}
    public int LockedVoice{get;set;}=-1;
    public List<Tick> History{get;set;}=new();
    public List<string> Switches{get;set;}=new();
    public void Record(string text){
        Switches.Insert(0,DateTime.Now.ToString("dd.MM HH:mm")+"   "+text);
        if(Switches.Count>55)Switches.RemoveAt(55);
    }
    public static Journal Read(string path){
        try{
            if(new FileInfo(path).Length>12_000_000)throw new IOException();
            var j=JsonSerializer.Deserialize<Journal>(File.ReadAllText(path))!;
            if(j.Sets.Length!=7||j.Sets.Any(s=>s.Winner is <0 or >31)||j.VoiceIndex is <0 or >8||j.LockedVoice is <-1 or >8 ||j.Switches==null||j.History==null)throw new IOException();
            // Older YouTube results used the redirector, not a media node. Re-check that
            // service only. Preserve manual choices and the other six groups.
            if(j.YouTubeProbeVersion<2){
                j.Sets[1]=new Ranking{Winner=5};
                j.History.RemoveAll(x=>x.Id==1);
                j.YouTubeProbeVersion=2;
            }
            // v2 counts only complete page, script, API and Gateway ACK checks.
            if(j.DiscordProbeVersion<2){
                j.Sets[0]=new Ranking{Winner=22};
                j.History.RemoveAll(x=>x.Id==0);
                j.DiscordProbeVersion=2;
            }
            foreach(var s in j.Sets)s.Trim(Ranking.Now);
            return j;
        }catch{var j=new Journal{YouTubeProbeVersion=2,DiscordProbeVersion=2};j.Sets[0].Winner=22;j.Sets[1].Winner=5;return j;}
    }
    public void Save(string path){
        if(path=="")return;
        DiscordProbeVersion=2;YouTubeProbeVersion=2;
        History.RemoveAll(x=>x.Time<Ranking.Now-86400);foreach(var s in Sets)s.Trim(Ranking.Now);
        var tmp=path+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(this));File.Move(tmp,path,true);
    }
}
