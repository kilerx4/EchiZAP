using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal static class UpdateTests {
    internal static async Task Run(Action<bool,string> check){
        const string exe="EchiZAP.exe",intel="EchiZAP-osx-x64.dmg",arm="EchiZAP-osx-arm64.dmg";
        var data=new byte[98304];Random.Shared.NextBytes(data);
        var hash=Convert.ToHexString(SHA256.HashData(data));
        object Item(string tag,bool draft=false,bool pre=false,params string[] files)=>new {
            tag_name=tag,draft,prerelease=pre,assets=files.Select(name=>new{
                name,state="uploaded",digest="sha256:"+hash,size=data.Length,browser_download_url=$"{ReleaseFeed.Site}/download/{tag}/{name}"
            })
        };
        var json=JsonSerializer.Serialize(new[]{Item("v4.0.0",true,false,exe),Item("v9.1.1",false,true,exe),
            Item("mac-v3.0.0",false,false,intel,arm),Item("v2.10.0",false,false,exe),Item("v2.9.9",false,false,exe)});
        check(ReleaseFeed.Parse(json,exe).Tag=="v2.10.0","update numeric version order, ignore drafts and previews");
        check(ReleaseFeed.Parse(json,intel).Name==intel&&ReleaseFeed.Parse(json,arm).Name==arm&&ReleaseFeed.Parse(json,arm).Tag=="mac-v3.0.0","update platform and CPU isolation");
        check(new[]{"v01.0.0","v2.1","v1.2.3.4","v1.2.3-beta","v1.2.3/evil","mac-v1.2.3","v1.2.-1","v1.2.3\n","v1.2.3+meta"}.All(x=>ReleaseFeed.Stable(x,exe)==null),"update reject malformed and wrong platform tags");
        bool Reject(string body){
            try{ReleaseFeed.Parse(body,exe);return false;}catch(InvalidDataException){return true;}
        }
        check(Reject(json.Replace("kilerx4","elsewhere"))&&Reject(json.Replace(hash,""))&&Reject(json.Replace("uploaded","open"))&&
            Reject(json.Replace("98304","500000000"))&&Reject(JsonSerializer.Serialize(new[]{Item("v3.0.1",false,false,exe,exe)}))&&
            Reject(JsonSerializer.Serialize(new[]{Item("v3.0.1",false,false,arm),Item("v2.0.0",false,false,exe)})),"update reject wrong origin, digest, state, size, duplicate and absent assets");
        check(ReleaseFeed.TrustedRedirect(new Uri("https://release-assets.githubusercontent.com/a?b=1"))&&
            new[]{"http://github.com/x","https://github.com.example.org","https://localhost:9000","https://github.com:123","https://user@github.com","https://127.0.0.1"}.All(s=>!ReleaseFeed.TrustedRedirect(new Uri(s))),"update restrict HTTPS redirects");
        string Section(string tag,string flag="")=>$"<section id=\"release-{tag}\"><a href=\"/kilerx4/EchiZAP/releases/tag/{tag}\" class=\"Link--primary Link\">Example</a>{flag}<relative-time></section>";
        var newest=ReleaseFeed.PageVersion(Section("v4.0.0","Pre-release")+Section("mac-v7.1.2")+Section("v3.4.0"),exe);
        string Row(string name,string digest)=>$"<li><a href=\"/kilerx4/EchiZAP/releases/download/v3.4.0/{name}\"></a><span>sha256:{digest}</span></li>";
        check(newest==new Version(3,4,0)&&ReleaseFeed.AssetRow(Row(intel,new string('0',64))+Row(exe,hash),newest,exe).Hash==hash,"update fallback uses this asset's digest only");
        var offer=new ReleaseAsset(new Version(ReleaseFeed.Current.Major+1,0,0),ReleaseFeed.Name,hash,data.Length);
        using var copied=new MemoryStream();
        var progress=new Progress<int>();
        await ReleaseFeed.CopyVerified(new MemoryStream(data),copied,offer,progress,default);
        check(copied.ToArray().SequenceEqual(data),"update verified streamed download");
        foreach(var invalid in new[]{offer with{Hash=new string('0',64)},offer with{Size=data.Length-1},offer with{Size=data.Length+1}}){
            try{await ReleaseFeed.CopyVerified(new MemoryStream(data),Stream.Null,invalid,progress,default);throw new Exception("Invalid download accepted");}
            catch(InvalidDataException){}
        }
        check(true,"update corrupt, truncated or oversized body rejected");
        try{await ReleaseFeed.CopyVerified(new MemoryStream(data),Stream.Null,offer,progress,new CancellationToken(true));throw new Exception("Ignored cancellation");}
        catch(OperationCanceledException){check(true,"update cancellation");}
        long now=0;
        int checkedCount=0,installed=0,restarts=0;
        var current=offer with{Version=ReleaseFeed.Current};
        var feed=current;
        Task<ReleaseAsset> Fetch(CancellationToken ct){checkedCount++;return Task.FromResult(feed);}
        Task Install(ReleaseAsset asset,IProgress<int> p,CancellationToken ct){installed++;return Task.CompletedTask;}
        using var session=new UpdateSession(Fetch,Install,()=>now);
        session.Restart+=()=>restarts++;
        session.Configure(false);now+=60000;session.Tick();
        check(checkedCount==0,"update disabled scheduler");
        await session.Click();
        check(session.State==UpdateState.Current&&checkedCount==1&&installed==0,"update manual check with automatic checks off");
        session.Configure(true);
        now+=9999;session.Tick();check(checkedCount==1,"update delayed until after startup");
        now++;session.Tick();
        feed=offer;now+=21600000-1;session.Tick();
        check(checkedCount==2&&!session.Available,"update no polling within six hours");
        now++;session.Tick();
        check(session.Available&&installed==0&&checkedCount==3,"update available, no silent download");
        feed=offer with{Hash=new string('0',64)};await session.Click();
        check(session.State==UpdateState.Error&&installed==0&&restarts==0,"update changed release requires another review");
        feed=offer;await session.Click();await session.Click();
        check(installed==1&&restarts==1&&session.State==UpdateState.Restarting,"update click installs once then restarts");
        using var offline=new UpdateSession(_=>throw new IOException(),Install,()=>now);
        offline.Configure(true);now+=10000;offline.Tick();
        check(offline.State==UpdateState.Error&&installed==1,"update feed unavailable leaves installation intact");
        using var cancel=new UpdateSession(Fetch,(_,_,ct)=>Task.Delay(Timeout.Infinite,ct));
        await cancel.Click();var inFlight=cancel.Click();cancel.Cancel();await inFlight;
        check(cancel.Available&&!cancel.Busy,"cancel download keeps the installed app and offer");
        var wait=new TaskCompletionSource<ReleaseAsset>();
        int started=0;
        using var concurrent=new UpdateSession(_=>{started++;return wait.Task;},Install);
        var work=concurrent.Click();await concurrent.Click();
        wait.SetResult(current);await work;
        check(started==1&&!concurrent.Busy,"update concurrent checks coalesce");
    }
}
