using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
namespace EchiZAP;

internal static class YandexTests {
    static byte[] Hello(string host,bool duplicate=false){
        using var buffer=new MemoryStream();
        void Word(int v){buffer.WriteByte((byte)(v>>8));buffer.WriteByte((byte)v);}
        void Name(){
            Word(0);Word(host.Length+5);Word(host.Length+3);buffer.WriteByte(0);Word(host.Length);
            buffer.Write(Encoding.ASCII.GetBytes(host));
        }
        buffer.Write([22,3,1,0,0,1,0,0,0,3,3]);
        buffer.Write(new byte[32]);buffer.WriteByte(0);
        Word(2);Word(0x1301);buffer.Write([1,0]);
        Word((host.Length+9)*(duplicate?2:1));
        Name();if(duplicate)Name();
        int n=(int)buffer.Length;
        buffer.Position=3;Word(n-5);buffer.Position=7;Word(n-9);
        return buffer.ToArray();
    }
    internal static void Run(Action<bool,string> check){
        const string host="rr5---sn-1234-ab.googlevideo.com";
        var first=Hello(host);
        check(TlsHello.MatchesHost(first,host)&&!TlsHello.MatchesHost(first,"www.google.com")&&
            !TlsHello.MatchesHost(Hello(host,true),host),"one complete TLS name is mandatory");
        string[] others=["www.google.com","youtube.com","redirector.googlevideo.com","accounts.google.com",
            "x.googlevideo.com",host+".invalid","rr1---sn-abc.googlevideo.com","r---sn-abcd.googlevideo.com",
            "rr1---sn-abcd.googlevideo.com\0","127.0.0.1"];
        check(others.All(h=>YandexHello.MediaName(Hello(h))==null)&&YandexHello.MediaName(Hello(host,true))==null,
            "discard non-media names, impostors, NUL and duplicate SNI");
        check(YandexHello.MediaName(Hello(host.ToUpperInvariant()))==host&&
            YandexHello.MediaName(Hello("r1---sn-abcd.c.youtube.com"))=="r1---sn-abcd.c.youtube.com",
            "recognize exact Googlevideo and legacy media TLS names");
        bool split=true;
        for(int i=1;i<first.Length;i++){
            using var read=new YandexHello();
            uint start=uint.MaxValue-7;
            split&=!read.Add(first.AsSpan(0,i),start,out _)&&
                !read.Add(first.AsSpan(0,i),start,out _)&&
                read.Add(first.AsSpan(i),unchecked(start+(uint)i),out var result)&&result==host&&
                read.Add(first,start,out var second)&&second==null;
        }
        check(split,"TLS reassembly at every TCP boundary, duplicate retransmit and sequence wrap");
        using var overlap=new YandexHello();
        check(!overlap.Add(first.AsSpan(0,20),100,out _)&&overlap.Add(first.AsSpan(14),114,out var merged)&&merged==host,
            "TLS overlap with matching bytes");
        using var gap=new YandexHello();
        using var conflict=new YandexHello();
        using var oversized=new YandexHello();
        check(!gap.Add(first.AsSpan(0,6),4,out _)&&gap.Add(first.AsSpan(8),12,out var g)&&g==null&&
            !conflict.Add(first.AsSpan(0,14),500,out _)&&conflict.Add([254,2],513,out var c)&&c==null&&
            oversized.Add([22,3,1,255,255],1,out var o)&&o==null,
            "reject TCP gaps, conflicting retransmits and oversize TLS");
        var local=IPAddress.Parse("192.168.3.5");var google=IPAddress.Parse("142.251.155.17");
        var other=IPAddress.Parse("93.184.216.34");
        var packet=new byte[40+first.Length];
        packet[0]=0x45;packet[9]=6;packet[32]=0x50;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),(ushort)packet.Length);
        local.GetAddressBytes().CopyTo(packet,12);google.GetAddressBytes().CopyTo(packet,16);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(20),51123);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(22),443);
        first.CopyTo(packet,40);
        check(YandexHello.Payload(packet,local,google,51123,out int startAt,out _)&&startAt==40&&
            !YandexHello.Payload(packet,local,google,51124,out _,out _)&&
            !YandexHello.Payload(packet,local,other,51123,out _,out _)&&
            !YandexHello.Payload(packet,other,google,51123,out _,out _)&&
            !YandexHello.Payload(packet.AsSpan(0,39),local,google,51123,out _,out _),
            "only a complete packet on the verified IPv4 tuple");
        packet[6]=0x20;
        check(!YandexHello.Payload(packet,local,google,51123,out _,out _),"ignore fragmented IP");
        var wire=new Wire("fixture",7,local);
        check(YandexMediaTap.Events([],true)=="false"&&YandexMediaTap.Events([-1],false)=="false"&&
            YandexMediaTap.First(wire,other,51123)=="false"&&YandexMediaTap.First(wire,google,0)=="false"&&
            !YandexMediaTap.Installed(@"C:\Temp\browser.exe")&&!YandexMediaTap.Installed(null)&&
            YandexMediaTap.Installed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Yandex","YandexBrowser","Application","browser.exe")),
            "passive detection requires installed Yandex, valid PIDs and Google IPv4");
        check(!new Options().YandexDiscovery&&!CaptureScope.Filter([-1,1,-1],7,CaptureScope.Samples)
            .Contains(CaptureScope.GoogleObservation),"explicit opt-in and no Google range added to active rules");
        var pair=VideoNode.Verify(host,google,[])!;
        var isp=VideoNode.Verify(host,other,[other])!;
        var cache=new VideoEndpoints();
        var now=DateTime.UtcNow;
        cache.Publish([], [isp],[],isp,now);
        check(!cache.Learn(isp,now)&&cache.Learn(pair,now)&&!cache.Learn(pair,now)&&cache.Live(now).Single()==pair,
            "passive hints cannot introduce an ISP address and repeated observations coalesce");
        var snapshot=cache.Quick(now.AddMilliseconds(120));
        check(snapshot?.Target==pair&&snapshot.YandexOnly.SequenceEqual([google])&&snapshot.Scope==CaptureScope.Video([],[isp,pair])&&snapshot.Due==now.AddSeconds(4)&&
            cache.Verified(host,google)==pair&&cache.Quick(now.AddSeconds(1))==null,
            "immediate handoff keeps the original DNS refresh deadline and previous IP");
        var shared=new VideoEndpoints();
        shared.Publish([google],[],[],null,now);
        check(shared.Learn(pair,now)&&shared.NeedsGate(google),"new Yandex SNI on a known shared Google address");
        var common=shared.Quick(now.AddMilliseconds(10))!;
        check(common.YandexOnly.Length==0&&common.BrowserPairs.SequenceEqual([pair])&&
            common.Scope==CaptureScope.Video([google]),"shared IP needs a browser-specific pair without new IP coverage");
        var choice=new MediaChoice();
        choice.Restrict(common.BrowserPairs);
        choice.TcpWorks(pair,27,17);
        check(choice.Rules(18).Contains(" 128 ")&&!choice.Rules(18).Contains(host),"shared-IP learned profile requires proof of a Yandex connection");
        var independent=shared.Publish([],[pair],shared.Live(now),pair,now);
        check(independent.YandexOnly.Length==0&&independent.BrowserPairs.Length==0&&!shared.NeedsGate(google)&&!shared.Learn(pair,now),
            "a newly confirmed DNS entry retires duplicate passive routes");
        var queue=new MediaWarmup();
        for(int i=1;i<=6;i++)queue.Add(VideoNode.Verify($"rr{i}---sn-abcd.googlevideo.com",google,[])!,0);
        check(!queue.Take(cache,1,2).Any(),"no early probes before admitting a learned server");
        VideoNode[] approved=Enumerable.Range(1,6).Select(i=>VideoNode.Verify($"rr{i}---sn-abcd.googlevideo.com",google,[])!).ToArray();
        var recent=new VideoEndpoints();
        recent.Publish([],[],approved,null,now);
        check(queue.Take(recent,10,2).Length==2&&queue.Take(recent,11,2).Length==2&&
            !queue.Take(recent,12,2).Any()&&!queue.Take(recent,30011,2).Any(),
            "at most two warmups at once, four per 30 s, and stale candidates dropped");
        var once=new MediaWarmup();
        once.Add(approved[0],0);
        check(once.Take(recent,1,1).Length==1,"verified Yandex tuple schedules one small TLS probe");
        once.Defer(approved[0],105);
        check(once.Take(recent,106,1).Length==1,"a warmup interrupted before opening a socket gets its quota back");
        once.Add(approved[0],5000);
        check(!once.Take(recent,5001,1).Any(),"multiple Yandex sockets never repeat the same warmup within 30 seconds");
        once.Add(approved[0],30112);
        check(once.Take(recent,30113,1).Length==1,"a warmup may be retried after cooldown");
        queue.Add(approved[0],30015);queue.Clear();
        check(!queue.Take(recent,30016,2).Any(),"no old handoff probes after a stop or VPN pause");
        var alt=VideoNode.Verify("rr6---sn-abcd.c.youtube.com",google,[])!;
        cache.Received(pair,now);
        check(cache.Learn(alt,now.AddSeconds(1))&&cache.Quick(now.AddSeconds(2))?.Target==pair&&
            cache.Verified(alt.Host,google)==alt,"new aliases never hide a recently receiving stream");
        check(cache.Live(now.AddSeconds(92)).Length==0,"passive media entries expire without DNS renewal");
        for(int i=1;i<=30;i++)cache.Learn(VideoNode.Verify($"rr{i}---sn-abcd.googlevideo.com",google,[])!,now.AddMilliseconds(i));
        check(cache.Live(now.AddSeconds(1)).Length==VideoEndpoints.LiveLimit&&cache.Quick(now.AddSeconds(5))==null,
            "bounded passive entries and no stale fast path");
    }
}
