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
    static readonly string[] YouTube={
        "64.233.160.0/19","66.102.0.0/20","66.249.64.0/19","72.14.192.0/18",
        "74.125.0.0/16","108.177.0.0/17","142.250.0.0/15","172.217.0.0/16",
        "172.253.0.0/16","173.194.0.0/16","192.178.0.0/15","209.85.128.0/17",
        "216.58.192.0/19","216.239.32.0/19","2001:4860::/32","2404:6800::/32",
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
    static readonly string dc=Addresses(Discord),yt=Addresses(YouTube),tg=Addresses(Telegram());

    // Discord voice hosts vary by call. Match discovery or STUN on the dedicated
    // UDP ports only. Audio, video and unrelated UDP payloads pass the driver.
    const string Voice="(outbound and udp and ((remotePort>=19294 and remotePort<=19344) or (remotePort>=50000 and remotePort<=50100))"+
        " and ((udp.PayloadLength==74 and udp.Payload32[0]==0x00010046) or (udp.PayloadLength>=20 and udp.Payload32[1]==0x2112A442)))";
    internal static string Filter(int[] selected){
        var clauses=new List<string>();
        if(selected[0]>=0){
            clauses.Add($"({dc} and (remotePort==443 or (tcp and (remotePort==2053 or remotePort==2083 or remotePort==2087 or remotePort==2096 or remotePort==8443))))");
            clauses.Add(Voice);
        }
        if(selected[1]>=0)clauses.Add($"(remotePort==443 and {yt})");
        if(selected[2]>=0)clauses.Add($"({tg} and (remotePort==443 or (tcp and (remotePort==80 or remotePort==8888))))");
        return clauses.Count==0?"false":"("+string.Join(" or ",clauses)+")";
    }
}
