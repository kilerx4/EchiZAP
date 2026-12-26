using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EchiZAP;
internal static class YouTubePlayer {
    internal static string? Id(string value){
        if(value.Length>4096||!Uri.TryCreate(value.Trim(),UriKind.Absolute,out var url)||
            url.Scheme!="https"||!url.IsDefaultPort||url.UserInfo.Length!=0)return null;
        var path=url.AbsolutePath.TrimEnd('/');
        string? id=null;
        if(url.Host=="youtu.be"&&path.StartsWith('/'))id=path[1..];
        else if(url.Host is "www.youtube.com" or "youtube.com" or "m.youtube.com"){
            if(path=="/watch"){
                var fields=url.Query.TrimStart('?').Split('&').Where(x=>x.StartsWith("v=",StringComparison.Ordinal)).ToArray();
                if(fields.Length==1)id=fields[0][2..];
            }else if(path.Split('/') is ["","shorts" or "embed" or "live",var key])id=key;
        }
        return id!=null&&Valid(id)?id:null;
    }
    internal static bool Valid(string id)=>Regex.IsMatch(id,@"\A[A-Za-z0-9_-]{11}\z");
    internal static byte[] Page(string id,bool english){
        if(!Valid(id))throw new ArgumentException();
        string fallback=english?"Open on YouTube":"Открыть на YouTube";
        // Only the validated public video ID goes into the page. No URL parameters or credentials.
        string html=$$$"""
<!doctype html><html><head><meta charset="utf-8"><title>EchiZAP · YouTube</title>
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>body{margin:0;background:#101014;color:white;font:14px 'Segoe UI',sans-serif}iframe,#p{width:100%;height:100vh;display:block;border:0}a{color:#c6bbff}#help{position:fixed;inset:0;display:grid;place-items:center;pointer-events:none}#help a{pointer-events:auto}#help[hidden]{display:none}</style></head>
<body><div id="p"></div><div id="help" hidden><a href="https://www.youtube.com/watch?v={{{id}}}" rel="noreferrer">{{{fallback}}}</a></div>
<script>
let p,quality='',started=false,failed=false,retries=0;
const help=document.getElementById('help');
function title(){
 const t=Math.floor(p?.getCurrentTime?.()||0),clock=Math.floor(t/60)+':'+String(t%60).padStart(2,'0');
 document.title='EchiZAP · YouTube · '+clock+(quality?' · '+quality:'');
}
function recoverStart(){
 if(started||failed||!p||p.getCurrentTime()>0||p.getPlayerState()===2)return;
 if(retries>=2){help.hidden=false;return}
 retries++;
 p.loadVideoById('{{{id}}}');
 setTimeout(recoverStart,15000);
}
function onYouTubeIframeAPIReady(){
 p=new YT.Player('p',{width:1920,height:1080,videoId:'{{{id}}}',playerVars:{origin:location.origin,playsinline:1},events:{
 onReady:()=>{p.mute();p.playVideo();setInterval(title,1000);setTimeout(recoverStart,15000)},
 onStateChange:e=>{if(e.data===1){started=true;help.hidden=true}},
 onError:()=>{failed=true;help.hidden=false},
 onPlaybackQualityChange:e=>{quality=/^hd\d+$/.test(e.data)?e.data.slice(2)+'p':({large:'480p',medium:'360p',small:'240p',tiny:'144p'}[e.data]||'');title()}
 }});
}
setTimeout(()=>{if(!started)help.hidden=false},50000);
</script><script src="https://www.youtube.com/iframe_api"></script></body></html>
""";
        var body=Encoding.UTF8.GetBytes(html);
        var header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n"+
            "Cache-Control: no-store\r\nReferrer-Policy: strict-origin-when-cross-origin\r\nX-Frame-Options: DENY\r\n"+
            "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline' https://www.youtube.com https://s.ytimg.com; style-src 'unsafe-inline'; frame-src https://www.youtube.com; frame-ancestors 'none'; base-uri 'none'\r\n"+
            "Connection: close\r\nContent-Length: "+body.Length+"\r\n\r\n");
        return header.Concat(body).ToArray();
    }
}
