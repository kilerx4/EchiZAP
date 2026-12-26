using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;

namespace EchiZAP;

// First gate, in the Windows network driver. The engine's process, host and
// protocol filters still apply separately, including on shared CDN addresses.
// Never fall back to intercepting every web connection when a rule is invalid.
internal static class CaptureScope {
    // Front-end networks seen for Discord's API, gateway, attachments and media.
    static readonly string[] Discord={"162.159.128.0/21","162.159.136.0/22"};
    // Subset of https://www.gstatic.com/ipranges/goog.json serving YouTube and
    // Googlevideo. Do not blanket-match Cloudflare, Google Cloud or local ISPs.
    static readonly string[] Google={
        "64.233.160.0/19","66.102.0.0/20","66.249.64.0/19","72.14.192.0/18",
        "74.125.0.0/16","108.177.0.0/17","142.250.0.0/15","172.217.0.0/16",
        "172.253.0.0/16","173.194.0.0/16","192.178.0.0/15","209.85.128.0/17",
        "216.58.192.0/19","216.239.32.0/19","2404:6800::/32",
        "2607:f8b0::/32","2800:3f0::/32","2a00:1450::/32","2c0f:fb50::/32"
    };
    static IEnumerable<string> Telegram(){
        using var r=new StreamReader(typeof(CaptureScope).Assembly.GetManifestResourceStream("Bin/telegram.txt")!);
        while(r.ReadLine() is {} line)if(line.Trim().Length>0)yield return line.Trim();
    }
    static string Addresses(IEnumerable<string> prefixes){
        static string Match(string value){
            var net=IPNetwork.Parse(value);
            var bytes=net.BaseAddress.GetAddressBytes();
            if(net.PrefixLength<(bytes.Length==4?12:24))throw new InvalidDataException("Unexpected network size");
            for(int j=net.PrefixLength;j<8*bytes.Length;j++)bytes[j/8]|=(byte)(128>>(j%8));
            return $"(remoteAddr>={net.BaseAddress} and remoteAddr<={new IPAddress(bytes)})";
        }
        var groups=prefixes.Select(Match).ToArray();
        if(groups.Length==0)throw new InvalidDataException("Missing service addresses");
        return "("+string.Join(" or ",groups)+")";
    }
    internal static bool IsDiscord(IPAddress ip)=>ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&
        Discord.Any(prefix=>IPNetwork.Parse(prefix).Contains(ip));
    static readonly string dc=Addresses(Discord),tg=Addresses(Telegram());
    // Never use the entire range in an active rule. The broader expression
    // below is for read-only flow metadata from verified Yandex PIDs only.
    internal static readonly string GoogleObservation=Addresses(Google.Where(x=>!x.Contains(':')));
    static readonly IPNetwork[] guard=Google.Select(x=>IPNetwork.Parse(x)).ToArray();
    internal static bool IsGoogle(IPAddress ip)=>!ip.IsIPv4MappedToIPv6 &&
        (ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetworkV6||ip.ScopeId==0) &&
        guard.Any(net=>net.Contains(ip));
    internal const int Limit=640;
    internal static string Video(IEnumerable<IPAddress> ips,IEnumerable<VideoNode>? media=null){
        // Only validated Googlevideo pairs may contribute an ISP cache address.
        var terms=(media??[]).Select(x=>x.Address).Concat(ips.Where(IsGoogle)).Distinct().Take(Limit)
            .Select(ip=>"remoteAddr=="+ip).Order(StringComparer.Ordinal).ToArray();
        return terms.Length==0?"false":"("+string.Join(" or ",terms)+")";
    }
    internal static readonly string Samples=Video(new[]{"142.251.155.17","2a00:1450:4001::1"}.Select(IPAddress.Parse));

    // A ClientHello can span several TCP segments (including Chromium by default).
    // Diverting only its first segment strands the engine's reassembly buffer.
    // Continuations have no TLS header, so the stateless gate cannot classify them
    // on its own. Exclude complete app-data, change-cipher and alert record starts.
    // Only the engine's process + parsed host/protocol gates can select a strategy.
    const string Hello="(tcp and (tcp.Syn or (tcp.PayloadLength>0 and (tcp.PayloadLength<3 or "+
        "(tcp.Payload16[0]!=0x1703 and tcp.Payload16[0]!=0x1403 and tcp.Payload16[0]!=0x1503) or tcp.Payload[2]>4))))";
    const string Initial="(udp and udp.PayloadLength>=1200 and ((udp.Payload[0]>=0xc0 and udp.Payload[0]<=0xcf and udp.Payload32[1b]==1)"+
        " or (udp.Payload[0]>=0xd0 and udp.Payload[0]<=0xdf and udp.Payload32[1b]==0x6b3343cf)))";
    // Discord IP Discovery leaves the 64-byte address at offsets 8..71 empty.
    // The SSRC and the final two port bytes can be nonzero in a valid request.
    static readonly string Voice="(udp and ((remotePort>=19294 and remotePort<=19344) or (remotePort>=50000 and remotePort<=50100))"+
        " and udp.PayloadLength==74 and udp.Payload32[0]==0x00010046 and "+
        string.Join(" and ",Enumerable.Range(2,16).Select(i=>$"udp.Payload32[{i}]==0"))+")";
    static string ExtraTargets(IPAddress[] ips){
        if(ips.Length is 0 or >24||ips.Any(ip=>ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?
            !PublicNode.Public(ip):ip.IsIPv4MappedToIPv6||ip.ScopeId!=0||(ip.GetAddressBytes()[0]&0xe0)!=0x20))throw new ArgumentException();
        return "("+string.Join(" or ",ips.Distinct().Select(ip=>"remoteAddr=="+ip))+")";
    }
    internal static string ExtraDiscord(int adapter,IPAddress[] ips)=>adapter<=0?"false":
        $"(outbound and !loopback and ifIdx=={adapter} and remotePort==443 and {ExtraTargets(ips)} and ({Hello} or {Initial}))";
    internal static string Filter(int[] selected,int adapter,string video="false",IPAddress[]? discovered=null,IPAddress[]? discordExtra=null){
        if(adapter<=0)return "false";
        var clauses=new List<string>();
        var https=new List<string>();
        if(selected[0]>=0){
            https.Add(dc);
            if(discordExtra is {Length:>0}){
                https.Add(ExtraTargets(discordExtra));
            }
            clauses.Add($"({dc} and {Hello} and (remotePort==2053 or remotePort==2083 or remotePort==2087 or remotePort==2096 or remotePort==8443))");
            clauses.Add(Voice);
        }
        if(selected[1]>=0&&video!="false"){
            if(discovered is {Length:>0}){
                var only=discovered.Where(IsGoogle).Select(ip=>"remoteAddr=="+ip).ToHashSet();
                var terms=video.Trim('(',')').Split(" or ");
                var live=terms.Where(only.Contains).ToArray();
                var shared=terms.Where(t=>!only.Contains(t)).ToArray();
                if(live.Length>0)clauses.Add($"(remotePort==443 and ({string.Join(" or ",live)}) and {Hello})");
                if(shared.Length>0)https.Add("("+string.Join(" or ",shared)+")");
            }else https.Add(video);
        }
        if(selected[2]>=0){
            https.Add(tg);
            clauses.Add($"({tg} and {Hello} and (remotePort==80 or remotePort==8888))");
        }
        if(https.Count>0)clauses.Add($"(remotePort==443 and ({string.Join(" or ",https)}) and ({Hello} or {Initial}))");
        return clauses.Count==0?"false":$"(outbound and !loopback and ifIdx=={adapter} and ("+string.Join(" or ",clauses)+"))";
    }
}
