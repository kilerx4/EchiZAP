using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal static class DnsTests {
    internal static async Task Run(Action<bool,string> check){
        const string host="example.org";
        byte[] Frame(string hex,int type=1,int count=1){
            var bytes=DnsMessage.Question(host,type).Concat(Convert.FromHexString(hex)).ToArray();
            bytes[2]=0x81;bytes[3]=0x80;bytes[7]=(byte)count;
            return bytes;
        }
        const string a="C00C000100010000001E000408080808";
        var sample=Frame(a);
        var parsed=DnsMessage.Parse(sample,host,1);
        check(parsed.Seconds==30&&parsed.Ips.Single().Equals(IPAddress.Parse("8.8.8.8")),"DoH compressed A and TTL");
        var alias=Frame("C00C000500010000000A00040178C00C"+"C029000100010000001E000408080808",1,2);
        check(DnsMessage.Parse(alias,host,1).Seconds==10,"DoH follows only the matching alias and honors its TTL");
        var v6=Frame("C00C001C00010000001E001026064700470000000000000000001111",28);
        check(DnsMessage.Parse(v6,host,28).Ips.Single().Equals(IPAddress.Parse("2606:4700:4700::1111")),"DoH IPv6");
        check(DnsMessage.Parse(Frame("",28,0),host,28).Ips.Length==0,"DoH missing AAAA is optional");
        void Reject(byte[] data,string label){
            try{DnsMessage.Parse(data,host,1);throw new Exception(label);}
            catch(InvalidDataException){check(true,"DoH rejects "+label);}
        }
        foreach(var (index,value,label) in new[]{(0,1,"ID"),(2,131,"truncated flag"),(3,130,"SERVFAIL"),(13,122,"wrong question"),(26,28,"wrong type")}){
            var copy=sample.ToArray();copy[index]=(byte)value;Reject(copy,label);
        }
        Reject(sample[..^1],"short record");
        Reject(Frame("C01D"+a[4..]),"pointer cycle");
        Reject(Frame("0178C00C"+a[4..]),"unrelated address");
        Reject(Frame(a[..^8]+"7F000001"),"local address");
        Reject(Frame(a[..^8]+"C0A80001"),"private address");
        int primary=0,secondary=0;
        var fast=new DnsPool.Server("fast",(name,_,_)=>{
            if(name!="example.com"){
                Interlocked.Increment(ref primary);
                if(name=="fail.org")throw new IOException();
            }
            return Task.FromResult(parsed);
        });
        var slow=new DnsPool.Server("slow",async(name,_,ct)=>{
            if(name!="example.com")Interlocked.Increment(ref secondary);
            await Task.Delay(20,ct);return parsed;
        });
        using var pool=new DnsPool(slow,fast);
        await pool.Benchmark();
        await pool.Lookup(host,1,default);
        await pool.Lookup(host,1,default);
        check(primary==1&&secondary==0,"DoH fastest healthy resolver and cache");
        await Task.WhenAll(Enumerable.Range(0,10).Select(_=>pool.Lookup("fail.org",1,default)));
        check(primary==2&&secondary==1,"DoH coalesces requests and switches on failure");
        await pool.Lookup("next.org",1,default);
        check(primary==2&&secondary==2,"DoH failed resolver cooldown");
        using var dead=new DnsPool(new DnsPool.Server("offline",(_,_,_)=>throw new IOException()));
        try{await dead.Lookup(host,1,default);throw new Exception("insecure fallback");}
        catch(IOException){check(true,"DoH all unavailable fails closed");}
        const string video="rr2---sn-1234-ab.googlevideo.com";
        var edge=IPAddress.Parse("93.184.216.34");
        var other=IPAddress.Parse("93.184.216.35");
        var google=IPAddress.Parse("142.251.155.17");
        DnsPool.Server Mock(string provider,IPAddress[] ip,int ttl)=>new(provider,(_,_,_)=>
            Task.FromResult(new DnsMessage.Answer(ip,ttl)));
        using var v=new DnsPool(Mock("Cloudflare",[edge,google],90),Mock("Quad9",[edge,other],11));
        var accepted=await v.VideoAnswer(video,default);
        check(accepted.Ips.SequenceEqual(new[]{edge,google})&&accepted.Seconds==11,
            "video DNS accepts only current common provider addresses and honors shortest TTL");
        using var duplicate=new DnsPool(Mock("Cloudflare",[edge],120),Mock("Cloudflare",[edge],120));
        using var expired=new DnsPool(Mock("Quad9",[edge],0),Mock("Cloudflare",[edge],100));
        check((await duplicate.VideoAnswer(video,default)).Ips.Length==0&&(await expired.VideoAnswer(video,default)).Ips.Length==0,
            "one resolver twice or an expired reply cannot confirm an ISP media server");
        check((await v.VideoAnswer(video+".example.org",default)).Ips.Length==0,
            "video DNS refuses names outside media domains");
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        try{await pool.Lookup(host,1,stop.Token);throw new Exception("cancelled");}
        catch(OperationCanceledException){check(true,"DoH respects cancellation");}
    }
}
