using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

internal sealed record ReleaseAsset(Version Version,string Name,string Hash,long Size){
    internal string Tag=>(Name=="EchiZAP.exe"?"v":"mac-v")+Version;
    internal string Url=>$"{ReleaseFeed.Site}/download/{Tag}/{Name}";
}

// The feed never supplies an executable path or an arbitrary download URL.
internal static class ReleaseFeed {
    internal const string Site="https://github.com/kilerx4/EchiZAP/releases";
    const string Api="https://api.github.com/repos/kilerx4/EchiZAP/releases?per_page=30";
    const int MaxMetadata=2097152,MaxAsset=200*1024*1024,MinAsset=65536;
    internal static readonly Version Current=new(SupportLog.Version);
#if MAC_APP
    internal static string Name=>RuntimeInformation.ProcessArchitecture switch {
        Architecture.Arm64=>"EchiZAP-osx-arm64.dmg",Architecture.X64=>"EchiZAP-osx-x64.dmg",
        _=>throw new PlatformNotSupportedException()
    };
#else
    internal static string Name=>"EchiZAP.exe";
#endif
    static readonly HttpClient Http=new(new SocketsHttpHandler{
#if ECHIZAP_WINDOWS
            ConnectCallback=SecureDns.Connect,UseProxy=false,
#endif
        AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(8),
        PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    }){Timeout=Timeout.InfiniteTimeSpan,DefaultRequestHeaders={{"User-Agent","EchiZAP/"+SupportLog.Version}}};

    internal static Version? Stable(string? tag,string name){
        var prefix=name=="EchiZAP.exe"?"v":"mac-v";
        if(tag==null||tag.Length>24||!tag.StartsWith(prefix,StringComparison.Ordinal))return null;
        if(!Version.TryParse(tag[prefix.Length..],out var v)||v.Build<0||v.Revision>=0||prefix+v!=tag)return null;
        return v;
    }

    static string Digest(string? value){
        if(value==null||!Regex.IsMatch(value,@"\Asha256:[a-fA-F0-9]{64}\z"))throw new InvalidDataException();
        return value[7..].ToUpperInvariant();
    }

    internal static ReleaseAsset Parse(string json,string name){
        using var doc=JsonDocument.Parse(json);
        var releases=doc.RootElement.EnumerateArray().Where(x=>!x.GetProperty("draft").GetBoolean()&&!x.GetProperty("prerelease").GetBoolean())
            .Select(x=>(Version:Stable(x.GetProperty("tag_name").GetString(),name),Data:x))
            .Where(x=>x.Version!=null).OrderByDescending(x=>x.Version).ToArray();
        if(releases.Length==0)throw new InvalidDataException();
        var latest=releases[0];
        var assets=latest.Data.GetProperty("assets").EnumerateArray().Where(a=>a.GetProperty("name").GetString()==name).ToArray();
        if(assets.Length!=1)throw new InvalidDataException();
        var a=assets[0];
        var release=new ReleaseAsset(latest.Version!,name,Digest(a.GetProperty("digest").GetString()),a.GetProperty("size").GetInt64());
        if(release.Size is <MinAsset or >MaxAsset||a.GetProperty("state").GetString()!="uploaded"
            ||a.GetProperty("browser_download_url").GetString()!=release.Url)throw new InvalidDataException();
        return release;
    }

    // Public, unauthenticated API requests can be rate limited on shared networks.
    // Only the release heading and GitHub's own asset row are used, never Markdown links.
    internal static Version PageVersion(string page,string name){
        Version? best=null;
        foreach(var section in page.Split("<section ",StringSplitOptions.None).Skip(1)){
            int end=section.IndexOf("<relative-time",StringComparison.Ordinal);
            if(end<0)continue;
            var header=section[..end];
            var match=Regex.Match(header,"<a href=\"/kilerx4/EchiZAP/releases/tag/([a-z0-9.-]+)\" [^>]*class=\"Link--primary Link\">",RegexOptions.NonBacktracking);
            if(!match.Success||header.Contains("Pre-release",StringComparison.OrdinalIgnoreCase)||header.Contains(">Draft<",StringComparison.OrdinalIgnoreCase))continue;
            var v=Stable(match.Groups[1].Value,name);
            if(v!=null&&(best==null||v>best))best=v;
        }
        return best??throw new InvalidDataException();
    }

    internal static ReleaseAsset AssetRow(string page,Version v,string name){
        var release=new ReleaseAsset(v,name,"",0);
        string href="href=\""+new Uri(release.Url).AbsolutePath+"\"";
        var rows=page.Split("</li>",StringSplitOptions.None).Where(r=>r.Contains(href,StringComparison.Ordinal)).ToArray();
        if(rows.Length!=1)throw new InvalidDataException();
        var hash=Regex.Match(rows[0],@">(sha256:[a-fA-F0-9]{64})</span>");
        return release with {Hash=Digest(hash.Groups[1].Value)};
    }

    static async Task<string> Metadata(string url,CancellationToken ct){
        using var r=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if(r.Content.Headers.ContentLength>MaxMetadata)throw new InvalidDataException();
        await using var input=await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var data=new MemoryStream();
        byte[] buffer=new byte[32768];
        int n;
        while((n=await input.ReadAsync(buffer,ct).ConfigureAwait(false))>0){
            if(data.Length+n>MaxMetadata)throw new InvalidDataException();
            data.Write(buffer,0,n);
        }
        return Encoding.UTF8.GetString(data.GetBuffer(),0,(int)data.Length);
    }

    internal static async Task<ReleaseAsset> Latest(CancellationToken ct){
        using var api=CancellationTokenSource.CreateLinkedTokenSource(ct);
        api.CancelAfter(TimeSpan.FromSeconds(12));
        string json;
        try{json=await Metadata(Api,api.Token).ConfigureAwait(false);}
        catch(Exception e)when(!ct.IsCancellationRequested&&e is HttpRequestException or OperationCanceledException or IOException){
            using var web=CancellationTokenSource.CreateLinkedTokenSource(ct);
            web.CancelAfter(TimeSpan.FromSeconds(18));
            var v=PageVersion(await Metadata(Site,web.Token).ConfigureAwait(false),Name);
            string tag=(Name=="EchiZAP.exe"?"v":"mac-v")+v;
            return AssetRow(await Metadata(Site+"/expanded_assets/"+tag,web.Token).ConfigureAwait(false),v,Name);
        }
        return Parse(json,Name);
    }

    internal static bool TrustedRedirect(Uri uri)=>uri.IsAbsoluteUri&&uri.Scheme=="https"&&uri.IsDefaultPort&&
        uri.UserInfo==""&&uri.Fragment==""&&uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github.com";

    internal static async Task Download(ReleaseAsset release,string path,IProgress<int> progress,CancellationToken ct){
        if(release.Name!=Name||release.Version<=Current)throw new InvalidDataException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));ct=timeout.Token;
        var url=new Uri(release.Url);
        for(int i=0;i<4;i++){
            using var response=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther){
                if(response.Headers.Location is not {} next||!TrustedRedirect(next))throw new InvalidDataException();
                url=next;continue;
            }
            if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException();
            long? len=response.Content.Headers.ContentLength;
            if(len.HasValue&&(len is <MinAsset or >MaxAsset||release.Size!=0&&len!=release.Size))throw new InvalidDataException();
            await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            await CopyVerified(input,output,release.Size==0&&len.HasValue?release with{Size=len.Value}:release,progress,ct).ConfigureAwait(false);
            output.Flush(true);
            return;
        }
        throw new InvalidDataException();
    }

    internal static async Task CopyVerified(Stream input,Stream output,ReleaseAsset release,IProgress<int> progress,CancellationToken ct){
        byte[] bytes=new byte[131072];
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total=0;int last=0,n;
        while((n=await input.ReadAsync(bytes,ct).ConfigureAwait(false))>0){
            total+=n;
            if(total>MaxAsset||release.Size>0&&total>release.Size)throw new InvalidDataException();
            hash.AppendData(bytes,0,n);
            await output.WriteAsync(bytes.AsMemory(0,n),ct).ConfigureAwait(false);
            int pct=release.Size>0?(int)(total*100/release.Size):0;
            if(pct>last){last=pct;progress.Report(pct);}
        }
        if(total<MinAsset||release.Size!=0&&total!=release.Size||Convert.ToHexString(hash.GetHashAndReset())!=release.Hash)
            throw new InvalidDataException();
    }

    internal static async Task Probe(){
        string result;
        try{
            var latest=await Latest(CancellationToken.None);
            result=$"EchiZAP {Current} · {latest.Tag} · {latest.Name} · {(latest.Version>Current?"available":"current")}\nDONE\n";
        }catch(Exception e){result=e.GetType().Name;Environment.ExitCode=1;}
#if MAC_APP
        Console.WriteLine(result);
#else
        Directory.CreateDirectory(Options.Home);
        File.WriteAllText(Path.Combine(Options.Home,"update-check.log"),result);
#endif
    }
}
