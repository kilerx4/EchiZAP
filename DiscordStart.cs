using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using static EchiZAP.Ui;
namespace EchiZAP;

internal static class DiscordStart {
    internal const string Page="https://discord.com/app",Assets="https://discord.com/assets/";
    internal const string Gateway="https://gateway.discord.gg/?v=10&encoding=json";
    static int rotation;
    internal static string? Asset(string html){
        if(!html.Contains("</html>",StringComparison.OrdinalIgnoreCase))return null;
        var match=Regex.Match(html,@"<script\b[^>]*\bsrc=[""']/assets/(web[.][a-zA-Z0-9_-]{1,100}[.]js)[""']",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        return match.Success?Assets+match.Groups[1].Value:null;
    }
    static async Task<IPAddress[]> Addresses(string host,CancellationToken cancel){
        var result=await SecureDns.Lookup(host,cancel);
        if(!result.All(PublicNode.Public))throw new IOException();
        return result.Where(CaptureScope.IsDiscord).Distinct().Take(5).ToArray();
    }
    internal static async Task<Sample> CheckPage(Wire wire){
        try{
            using var timeout=new CancellationTokenSource(6500);
            var ips=await Addresses("discord.com",timeout.Token);
            if(ips.Length==0)return new(-1,"DNS");
            var index=(uint)Interlocked.Increment(ref rotation)%ips.Length;
            return await Probes.Check(wire,Page,ips[index],cancel:timeout.Token);
        }catch{return new(-1,"DNS");}
    }
    internal static string Arguments(IPAddress page,IPAddress gateway){
        if(!CaptureScope.IsDiscord(page)||!CaptureScope.IsDiscord(gateway))throw new InvalidDataException();
        return $"--disable-quic --host-resolver-rules=\"MAP discord.com {page}, MAP gateway.discord.gg {gateway}\"";
    }
    internal static string FindClient(){
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Discord");
        if(!Directory.Exists(root))throw new FileNotFoundException();
        return Directory.EnumerateDirectories(root,"app-*")
            .Select(d=>(version:Version.TryParse(Path.GetFileName(d).AsSpan(4),out var v)?v:null,path:Path.Combine(d,"Discord.exe")))
            .Where(item=>item.version!=null&&File.Exists(item.path))
            .OrderByDescending(item=>item.version).Select(item=>item.path).FirstOrDefault()??throw new FileNotFoundException();
    }
    internal static bool IsOpen=>Process.GetProcessesByName("Discord").AnyAndDispose();
    internal static async Task<IPAddress?> Pick(Wire link,int profile,bool gateway,CancellationToken stop){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(12500);
        var ct=limit.Token;
        var addresses=await Addresses(gateway?"gateway.discord.gg":"discord.com",ct);
        // Race only independent public checks, never authenticated client traffic.
        async Task<IPAddress?> Test(IPAddress ip,int order){
            try{
                if(order>0)await Task.Delay(350*order,ct);
                var w=link with{Candidate=profile,Ports=new(),Progress=new()};
                long before=Environment.TickCount64;
                string? script=null;
                var first=await Probes.Check(w,gateway?Gateway:Page,ip,s=>script=s,ct);
                if(!first.Ok)return null;
                if(!gateway&&(script==null||!(await Probes.Check(w,script,ip,cancel:ct)).Ok))return null;
                await Task.Delay(80,ct);
                if(w.Ports.Distinct().Count(p=>Engine.Seen(p,before))<(gateway?1:2))return null;
                return ip;
            }catch{return null;}
        }
        var pending=addresses.Select((ip,i)=>Test(ip,i)).ToList();
        while(pending.Count>0){
            var done=await Task.WhenAny(pending);
            pending.Remove(done);
            if(await done is {} found){
                limit.Cancel();
                await Task.WhenAll(pending);
                return found;
            }
        }
        return null;
    }
}

public partial class Shell {
    bool dcLaunching;
    DateTime nextDiscordPage;
    CancellationTokenSource? launchLife;
    async void LaunchDiscord(object sender,RoutedEventArgs e){
        if(dcLaunching||preview||shutting||!running||VpnHold||!engine.Alive||wire==null||cards[0].Rule.Effective<0)return;
        if(DiscordStart.IsOpen){
            Event(L("Discord уже открыт. Полностью выйдите из него через трей и нажмите ещё раз.",
                "Discord is open. Quit it from the tray first, then click again."),Card.Amber);return;
        }
        if(busy){Event(L("Дождитесь окончания проверки.","Wait for the current check."));return;}
        using var life=new CancellationTokenSource(28000);
        launchLife=life;dcLaunching=true;Paint();
        try{
            var client=DiscordStart.FindClient();
            var link=wire;
            int gen=generation;
            int initial=cards[0].Rule.Effective;
            var plans=cards[0].Rule.Mode==0?new[]{initial,22,17}.Distinct():new[]{initial};
            foreach(int plan in plans){
                if(VpnHold||life.IsCancellationRequested||!engine.Alive||shutting||!running||gen!=generation)return;
                Event(L($"Discord · проверяем окно, скрипт и шлюз · профиль {plan+1}",
                    $"Discord · testing page, script and gateway · profile {plan+1}"));
                var results=await Task.WhenAll(DiscordStart.Pick(link,plan,false,life.Token),DiscordStart.Pick(link,plan,true,life.Token));
                nextVpn=default;ReadVpn();
                if(VpnHold||life.IsCancellationRequested||shutting||!running||gen!=generation||!engine.Alive||DiscordStart.IsOpen)return;
                Log.Add(ActionKind.DiscordStart,Area.Discord,results.All(x=>x!=null)?Outcome.Connected:Outcome.Failed,
                    plan+1,results[0]==null?0:1,results[1]==null?0:1);
                if(results[0] is not {} page||results[1] is not {} gateway)continue;
                if(initial!=plan){
                    cards[0].Rule.Profile=plan;
                    try{Apply();}catch{cards[0].Rule.Profile=initial;throw;}
                    book.Sets[0].Winner=plan;
                    book.Sets[0].Switched=Ranking.Now;
                    cards[0].Clear();fails[0]=0;
                    Log.Add(ActionKind.Switch,Area.Discord,Outcome.Backup,plan+1,initial+1);
                    Save();Backup();
                }
                using var process=AntigravityLaunch.Discord(client,page,gateway);
                Event(L("Discord запущен через проверенные адреса. Ожидаем вход.",
                    "Discord started with tested addresses. Waiting for sign-in."));
                next=DateTime.Now.AddSeconds(3);
                return;
            }
            Event(L("Discord · нет подтверждённого маршрута для окна и шлюза.","Discord · no confirmed route to both page and gateway."),Card.Red);
        }catch(FileNotFoundException){Event(L("Не найден Discord в %LocalAppData%\\Discord.","Discord missing in %LocalAppData%\\Discord."),Card.Red);}
        catch(Exception){if(!life.IsCancellationRequested)Event(L("Не удалось проверить адреса или запустить Discord.","Could not verify addresses or start Discord."),Card.Red);}
        finally{launchLife=null;dcLaunching=false;if(!shutting)Paint();}
    }
}
