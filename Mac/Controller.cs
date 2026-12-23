using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
namespace EchiZAP;

internal sealed class Settings {
    public bool English{get;set;}=System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName!="ru";
    public bool Logging{get;set;}=true;
    public bool Community{get;set;}
    public bool AutoCheck{get;set;}=true;
    public int[] Modes{get;set;}=new[]{-1,-1};
    static string FileName=>Path.Combine(Options.Home,"settings.json");
    internal static Settings Read(){
        try{
            var s=JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName))!;
            if(s.Modes.Length==2&&s.Modes.All(m=>m>=-1&&m<Relay.Count))return s;
        }catch{}
        return new();
    }
    internal void Save()=>LocalStore.Write(FileName,JsonSerializer.SerializeToUtf8Bytes(this),Array.Empty<byte>(),true);
}
internal sealed class Selector {
    public int Plan,Failures;
    int next,wins;
    long changed=-120000;
    internal int Candidate(){
        if(next==Plan)next=(next+1)%Relay.Count;
        int value=next;next=(next+1)%Relay.Count;return value;
    }
    internal bool Update(int current,int other,int candidate){
        Failures=current<0||current>2500?Failures+1:0;
        if(other<0||other>2500){wins=0;return false;}
        if(Failures<2){
            if(current<0||other>current*.75||other+90>current||Environment.TickCount64-changed<120000){wins=0;return false;}
            if(++wins<2){next=candidate;return false;}
        }
        Plan=candidate;Failures=wins=0;changed=Environment.TickCount64;return true;
    }
}

internal sealed class Controller(Settings settings) : IDisposable {
    static SupportLog Log=>SupportLog.Current;
    internal Relay? Web;
    internal TelegramBridge? Tg;
    internal Report?[] Reports=new Report?[3];
    Wire? current;
    Selector[] ranks={new(),new()};
    int epoch,round;
    internal bool Running=true,Busy,TelegramError;
    public void Reset(){
        epoch++;Web?.Dispose();Tg?.Dispose();Web=null;Tg=null;
        current=null;Array.Clear(Reports);ranks=new Selector[]{new(),new()};round=0;TelegramError=false;
    }
    internal void Configure(){
        Tg?.ConfigureCommunity(settings.Community,Options.Home);
        if(Web==null)return;
        for(int i=0;i<2;i++){
            int mode=settings.Modes[i];
            if(mode>=0)ranks[i].Plan=mode;
            Volatile.Write(ref Web.Plans[i],ranks[i].Plan);
        }
    }
    internal async Task Check(){
        if(!Running||Busy)return;
        Busy=true;
        try{
            int gen=epoch;
            var w=await Task.Run(Wire.Detect);
            if(gen!=epoch)return;
            if(w==null){Reset();Log.Add(ActionKind.Network,state:Outcome.NoNetwork);return;}
            if(!w.SameLink(current)){
                Reset();current=w;
                Log.Add(ActionKind.Network,state:Outcome.Direct);
            }
            gen=epoch;
            if(Tg==null)try{Tg=new TelegramBridge(w,Options.Home);TelegramError=false;}
                catch{TelegramError=true;Log.Add(ActionKind.Fault,Area.Telegram,Outcome.Failed);}
            Web??=new Relay(w,17843);
            Configure();
            var relay=Web;
            async Task Test(int i){
                int active=relay.Plans[i];
                var report=await Probes.Measure(i,w with{ProxyPort=relay.Port});
                if(gen!=epoch||relay.Plans[i]!=active)return;
                Reports[i]=report;
                Log.Probe(i,active+1,report);
                if(settings.Modes[i]>=0||report.Detail.Contains("429")||
                    (report.Ok&&report.Ms<=2500&&round%3!=0))return;
                var selector=ranks[i];
                int candidate=selector.Candidate();
                using var alternate=new Relay(w);
                alternate.Plans[i]=candidate;
                var check=await Probes.Measure(i,w with{ProxyPort=alternate.Port});
                if(gen!=epoch||settings.Modes[i]>=0||relay.Plans[i]!=active)return;
                Log.Probe(i,candidate+1,check,true);
                if(selector.Update(report.Ms,check.Ms,candidate)){
                    Volatile.Write(ref relay.Plans[i],candidate);
                    Reports[i]=check;
                    Log.Add(ActionKind.Switch,(Area)(i+1),Outcome.Auto,candidate+1,active+1);
                }
            }
            async Task Telegram(){
                if(Tg==null)return;
                var report=await Tg.Measure();
                if(gen!=epoch)return;
                Reports[2]=report;
                Log.Probe(2,0,report);
            }
            await Task.WhenAll(Test(0),Test(1),Telegram());
            if(gen==epoch)round++;
        }catch{
            Reset();
            throw;
        }finally{Busy=false;}
    }
    public void Dispose(){Running=false;Reset();}
}
