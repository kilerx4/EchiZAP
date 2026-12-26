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

// A recent complete check can put an address first on explicit launch. It
// never adds an IP, skips a fresh DNS lookup or substitutes for a new check.
internal sealed class DiscordAddressHints {
    readonly System.Collections.Generic.Dictionary<(int,bool),(int Adapter,IPAddress Source,IPAddress Target,long Until)> known=new();
    internal void Remember(Wire wire,int profile,bool gateway,IPAddress ip,bool success,long now){
        if(profile is <0 or >31||!CaptureScope.IsDiscord(ip))return;
        var key=(profile,gateway);
        lock(known){
            if(success)known[key]=(wire.Index,wire.Address,ip,now+600000);
            else if(known.TryGetValue(key,out var prior)&&prior.Adapter==wire.Index&&
                    prior.Source.Equals(wire.Address)&&prior.Target.Equals(ip))known.Remove(key);
        }
    }
    internal IPAddress[] Order(Wire wire,int profile,bool gateway,IPAddress[] dns,long now){
        lock(known){
            if(!known.TryGetValue((profile,gateway),out var prior)||prior.Until<=now||
               prior.Adapter!=wire.Index||!prior.Source.Equals(wire.Address))return dns;
            return dns.OrderByDescending(ip=>ip.Equals(prior.Target)).ToArray();
        }
    }
}

internal static class DiscordStart {
    internal static readonly DiscordAddressHints Recent=new();
    internal const string Page="https://discord.com/app",Assets="https://discord.com/assets/";
    // A media address refresh can replace the engine while a verified
    // Discord download is still receiving its body. Trust only successful
    // complete handshakes from the same session, never failures across PIDs.
    internal static bool AcceptCheck(int before,int after,Report result)=>
        before>0&&after>0&&(before==after||result is {Full:true,Verified:true,Ok:true});
    static int rotation;
    internal static string? Asset(string html){
        if(!html.Contains("</html>",StringComparison.OrdinalIgnoreCase))return null;
        var match=Regex.Match(html,@"<script\b[^>]*\bsrc=[""']/assets/(web[.][a-zA-Z0-9_-]{1,100}[.]js)[""']",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        return match.Success?Assets+match.Groups[1].Value:null;
    }
    internal static async Task<IPAddress[]> Addresses(string host,CancellationToken cancel){
        var result=await SecureDns.Lookup(host,cancel);
        if(!result.All(PublicNode.Public))throw new IOException();
        return result.Where(CaptureScope.IsDiscord).Distinct().OrderBy(ip=>ip.ToString(),StringComparer.Ordinal).Take(5).ToArray();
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
        limit.CancelAfter(18000);
        var ct=limit.Token;
        var addresses=await Addresses(gateway?"gateway.discord.gg":"discord.com",ct);
        // Try one download at a time. Never start five large transfers in parallel.
        foreach(var ip in Recent.Order(link,profile,gateway,addresses,Environment.TickCount64)){
            if(ct.IsCancellationRequested)break;
            var leg=await DiscordProbe.Leg(link,profile,ip,gateway,ct,launch:true);
            if(leg.Verified&&leg.Sample.Ok&&!ct.IsCancellationRequested)return ip;
            if(leg.Sample.Error=="HTTP 429")throw new System.Net.Http.HttpRequestException("HTTP 429",null,HttpStatusCode.TooManyRequests);
        }
        return null;
    }
}

public partial class Shell {
    bool dcLaunching;
    DateTime nextDiscordPage,nextDiscordSpare,discordBackoff,lastDiscordPage;
    CancellationTokenSource? activeDownload,spareDownload;
    void CancelDownloads(){
        addressLife?.Cancel();activeDownload?.Cancel();spareDownload?.Cancel();launchLife?.Cancel();
        nextDiscordPage=nextDiscordSpare=lastDiscordPage=default;
    }
    async Task<Report?> FullDownload(Wire link,int id,bool spare){
        if(spare&&(activeDownload!=null||dcLaunching))return null;
        using var life=new CancellationTokenSource();
        if(spare)spareDownload=life;
        else{spareDownload?.Cancel();activeDownload=life;}
        try{
            int gen=generation,pid=engine.Pid;
            var result=await DiscordProbe.Run(link,id,book.Sets[0].Round(id),life.Token);
            if(life.IsCancellationRequested||gen!=generation||!running||shutting||VpnHold||pending||!link.SameLink(wire))return null;
            var now=DateTime.UtcNow;
            if(result.RateLimited)discordBackoff=now.AddMinutes(3);
            if(!DiscordStart.AcceptCheck(pid,engine.Pid,result))return null;
            if(!spare){
                lastDiscordPage=now;
                if(result.RateLimited)nextDiscordSpare=discordBackoff;
                nextDiscordPage=result.Ok&&result.Verified?now.AddMinutes(prefs.Quiet?45:15):now.AddSeconds(45);
                if(!result.Ok&&!result.RateLimited)nextDiscordSpare=default;
            }else{
                bool backup=book.Sets[0].DiscordTable(Ranking.Now).Any(x=>x.Id!=cards[0].Rule.Effective&&x.Last>=0&&x.Age<1800);
                int delay=!cards[0].Healthy?45:backup?300:60;
                nextDiscordSpare=now.AddSeconds(delay*(prefs.Quiet?3:1));
            }
            return result;
        }finally{if(spare)spareDownload=null;else activeDownload=null;}
    }
    CancellationTokenSource? launchLife;
    async void LaunchDiscord(object sender,RoutedEventArgs e){
        if(dcLaunching||preview||shutting||!running||VpnHold||!engine.Alive||wire==null||cards[0].Rule.Effective<0)return;
        if(DiscordStart.IsOpen){
            Event(L("Discord уже открыт. Полностью выйдите из него через трей и нажмите ещё раз.",
                "Discord is open. Quit it from the tray first, then click again."),Card.Amber);return;
        }
        if(busy){Event(L("Дождитесь окончания проверки.","Wait for the current check."));return;}
        if(DateTime.UtcNow<discordBackoff){Event(L("Discord ограничил частоту запросов. Повторите позже.","Discord rate limit. Try again later."));return;}
        spareDownload?.Cancel();
        using var life=new CancellationTokenSource(45000);
        launchLife=life;dcLaunching=true;Paint();
        try{
            var client=DiscordStart.FindClient();
            var link=wire;
            int gen=generation;
            int initial=cards[0].Rule.Effective;
            var plans=cards[0].Rule.Mode==0?book.Sets[0].DiscordTable(Ranking.Now)
                .Where(x=>x.Last>=0&&x.Age<=1800).Select(x=>x.Id).Prepend(initial)
                .Concat(new[]{22,2,9}).Distinct().Take(3).ToArray():new[]{initial};
            foreach(int plan in plans){
                if(VpnHold||life.IsCancellationRequested||!engine.Alive||shutting||!running||gen!=generation)return;
                Event(L($"Discord · проверяем окно, скрипт и шлюз · профиль {plan+1}",
                    $"Discord · testing page, script and gateway · profile {plan+1}"));
                var results=await Task.WhenAll(DiscordStart.Pick(link,plan,false,life.Token),DiscordStart.Pick(link,plan,true,life.Token));
                nextVpn=default;ReadVpn();
                if(life.IsCancellationRequested&&!VpnHold&&running&&gen==generation)Event(L("Discord · время проверки истекло.","Discord · launch checks timed out."),Card.Amber);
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
        }catch(System.Net.Http.HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.TooManyRequests){
            discordBackoff=DateTime.UtcNow.AddMinutes(3);
            Event(L("Discord ограничил частоту запросов. Пауза 3 минуты.","Discord rate limit. Paused for 3 minutes."),Card.Amber);
        }catch(FileNotFoundException){Event(L("Не найден Discord в %LocalAppData%\\Discord.","Discord missing in %LocalAppData%\\Discord."),Card.Red);}
        catch(Exception){if(!life.IsCancellationRequested)Event(L("Не удалось проверить адреса или запустить Discord.","Could not verify addresses or start Discord."),Card.Red);}
        finally{launchLife=null;dcLaunching=false;if(!shutting)Paint();}
    }
}
