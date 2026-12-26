using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Buffers.Binary;

namespace EchiZAP;

// Offline packets only. Ask the same WinDivert build that ships with EchiZAP
// to evaluate winws2's complete, generated rule. Never send these packets.
internal static class DriverScopeTests {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    delegate bool Evaluate(string filter,byte[] packet,uint length,byte[] address);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    delegate bool Compile(string filter,int layer,IntPtr obj,uint length,IntPtr error,IntPtr position);

    static bool Match(Evaluate eval,string filter,string ip,int remotePort,bool outgoing,bool udp,byte[]? payload=null,bool syn=false,int adapter=7){
        var remote=IPAddress.Parse(ip).GetAddressBytes();
        bool v6=remote.Length==16;
        var local=IPAddress.Parse(v6?"2001:db8::1":"192.168.3.5").GetAddressBytes();
        int header=v6?40:20,transport=udp?8:20;
        if(payload==null){
            payload=udp?new byte[1200]:new byte[]{22,3,1,0,1,1};
            if(udp){payload[0]=0xc4;payload[4]=1;}
        }
        var bytes=new byte[header+transport+payload.Length];
        void Put(int pos,int value)=>BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(pos),(ushort)value);
        bytes[0]=(byte)(v6?0x60:0x45);
        Put(v6?4:2,v6?bytes.Length-40:bytes.Length);
        bytes[v6?6:9]=(byte)(udp?17:6);
        bytes[v6?7:8]=64;
        (outgoing?local:remote).CopyTo(bytes,v6?8:12);
        (outgoing?remote:local).CopyTo(bytes,v6?24:16);
        Put(header,outgoing?51826:remotePort);
        Put(header+2,outgoing?remotePort:51826);
        if(udp)Put(header+4,transport+payload.Length);
        else{bytes[header+12]=0x50;bytes[header+13]=(byte)(syn?2:0x18);}
        payload.CopyTo(bytes,header+transport);
        var address=new byte[80]; // WINDIVERT_ADDRESS, NETWORK layer
        BinaryPrimitives.WriteInt32LittleEndian(address.AsSpan(16),adapter);
        address[10]=(byte)((outgoing?2:0)|(v6?16:0));
        return eval(filter,bytes,(uint)bytes.Length,address);
    }

    static async Task<string> Generated(int[] modes,string? video=null){
        video??=CaptureScope.Samples;
        string name="scope-"+Guid.NewGuid().ToString("N")+".txt";
        string file=Path.Combine(Engine.Root,name);
        try{
            await Engine.Validate("--wf-save="+name+" "+Engine.Build(modes,7,video));
            var filter=File.ReadAllText(file);
            if(!filter.Contains(CaptureScope.Filter(modes,7,video)))throw new IOException("Missing Windows address filter");
            return filter;
        }finally{if(File.Exists(file))File.Delete(file);}
    }

    // Explicit diagnostic only. Never read the user's DNS cache or browser history.
    // Ask the OS resolver for a fixed set of public names, then simulate traffic
    // locally through the actual generated filter. No requests are sent to the sites.
    internal static async Task AuditSites(TextWriter output){
        var lib=NativeLibrary.Load(Path.Combine(Engine.Root,"WinDivert.dll"));
        try{
            var test=Marshal.GetDelegateForFunctionPointer<Evaluate>(NativeLibrary.GetExport(lib,"WinDivertHelperEvalFilter"));
            var video=await VideoEndpoints.Resolve(false);
            string filter=await Generated(new[]{0,0,0},video);
            using var timeout=new CancellationTokenSource(35000);
            using var slots=new SemaphoreSlim(6);
            async Task<(string host,IPAddress[] ips)> Resolve(string host){
                try{
                    await slots.WaitAsync(timeout.Token);
                    try{return (host,await SecureDns.Lookup(host,timeout.Token,true));}
                    finally{slots.Release();}
                }catch{return(host,Array.Empty<IPAddress>());}
            }
            var groups=new[]{
                ("controls","avito.ru www.avito.ru m.avito.ru api.avito.ru www.avito.st 00.img.avito.st 01.img.avito.st 30.img.avito.st 90.img.avito.st "+
                    "ozon.ru www.ozon.ru cdn1.ozone.ru wildberries.ru www.wildberries.ru ya.ru yandex.ru yastatic.net mc.yandex.ru mail.ru vk.com vk.ru gosuslugi.ru "+
                    "www.gosuslugi.ru www.sberbank.ru www.tbank.ru www.vtb.ru www.rbc.ru kinopoisk.ru rutube.ru dzen.ru ok.ru habr.com"),
                ("DNS and releases","dns.google cloudflare-dns.com dns.quad9.net dns.yandex.ru dns.adguard-dns.com github.com api.github.com release-assets.githubusercontent.com"),
                ("shared","www.google.com accounts.google.com drive.google.com mail.google.com docs.google.com www.gstatic.com fonts.gstatic.com www.google-analytics.com www.googleapis.com"),
                ("services","discord.com gateway.discord.gg cdn.discordapp.com media.discordapp.net discord.gg discordapp.com www.youtube.com youtube.com youtubei.googleapis.com i.ytimg.com yt3.ggpht.com redirector.googlevideo.com web.telegram.org telegram.org t.me kws2.web.telegram.org")
            };
            output.WriteLine("DNS + driver candidates only. A candidate still requires a matching app and hostname or protocol.");
            foreach(var (group,names) in groups){
                int total=0,candidates=0,unresolved=0;
                foreach(var (host,ips) in await Task.WhenAll(names.Split(' ').Select(Resolve))){
                    int hits=0;
                    foreach(var ip in ips.Distinct()){
                        string addr=ip.ToString();
                        total++;
                        if(Match(test,filter,addr,443,true,false)||Match(test,filter,addr,443,true,true)||
                            Match(test,filter,addr,443,true,false,Array.Empty<byte>(),true))hits++;
                        foreach(int port in new[]{53,853,5353,5355})foreach(bool udp in new[]{true,false})
                            if(Match(test,filter,addr,port,true,udp))throw new IOException("DNS filter overlap");
                    }
                    if(ips.Length==0)unresolved++;
                    candidates+=hits;
                    output.WriteLine(host+(ips.Length==0?" unresolved":$" {hits}/{ips.Distinct().Count()} candidate addresses"));
                }
                output.WriteLine($"TOTAL {group} | candidates {candidates}/{total} | unresolved {unresolved}");
            }
        }finally{NativeLibrary.Free(lib);}
    }

    internal static async Task Run(Action<bool,string> check){
        var lib=NativeLibrary.Load(Path.Combine(Engine.Root,"WinDivert.dll"));
        try{
            var eval=Marshal.GetDelegateForFunctionPointer<Evaluate>(NativeLibrary.GetExport(lib,"WinDivertHelperEvalFilter"));
            var compile=Marshal.GetDelegateForFunctionPointer<Compile>(NativeLibrary.GetExport(lib,"WinDivertHelperCompileFilter"));
            var passive=Engine.BuildFor([1,1,1],7,CaptureScope.Samples,"EchiZAP.exe",[IPAddress.Parse("142.251.155.17")]);
            await Engine.Validate(passive);
            check(passive.Contains("--applist=yd:browser.exe")&&passive.Split("--ipset-exclude-ip=142.251.155.17").Length==3&&
                  passive.Split("--filter-applist=yd --ipset-ip=142.251.155.17").Length==2&&
                  passive.Split("key=2:onlymedia=1").Length==2,"passive-only IPs excluded from the general browser profile");
            var isolated=CaptureScope.Filter([-1,1,-1],7,CaptureScope.Samples,[IPAddress.Parse("142.251.155.17")]);
            check(Match(eval,isolated,"142.251.155.17",443,true,false)&&
                !Match(eval,isolated,"142.251.155.17",443,true,true)&&
                Match(eval,isolated,"2a00:1450:4001::1",443,true,true),
                "3 passive IPv4 admissions do not add UDP and retain existing IPv6");
            var pids=Enumerable.Range(12000,64).ToArray();
            check(compile(YandexMediaTap.Events(pids,true),3,IntPtr.Zero,0,IntPtr.Zero,IntPtr.Zero)&&
                  compile(YandexMediaTap.Events(pids,false),2,IntPtr.Zero,0,IntPtr.Zero,IntPtr.Zero),
                  "Yandex PID-bound SOCKET and FLOW filters compile");
            var watch=YandexMediaTap.First(new Wire("fixture",7,IPAddress.Parse("192.168.3.5")),IPAddress.Parse("142.251.155.17"),51826);
            check(Match(eval,watch,"142.251.155.17",443,true,false)&&
                !Match(eval,watch,"142.251.155.17",443,false,false)&&!Match(eval,watch,"142.251.155.17",443,true,true)&&
                !Match(eval,watch,"142.251.155.17",443,true,false,adapter:8)&&
                !Match(eval,watch,"142.251.155.18",443,true,false)&&!Match(eval,watch,"142.251.155.17",8443,true,false)&&
                !Match(eval,watch,"142.251.155.17",443,true,false,[],true)&&
                !Match(eval,watch.Replace("51826","51827"),"142.251.155.17",443,true,false),
                "8 Yandex passive tuple decisions including wrong port, neighbour and SYN");
            foreach(string name in new[]{"EchiZAP.exe","EchiZAP (1).exe","EchiZAP (2).exe","EchiZAP-2.4.1 (10).exe"}){
                await Engine.Validate(Engine.BuildFor(new[]{0,0,-1},7,CaptureScope.Samples,name));
                check(true,"native process rule "+name);
            }
            int samples=0,expanded=0,split=0,otherAdapter=0;
            for(int mask=1;mask<=7;mask++){
                bool dc=(mask&1)!=0,yt=(mask&2)!=0,tg=(mask&4)!=0;
                int[] modes={dc?0:-1,yt?0:-1,tg?0:-1};
                string filter=await Generated(modes);
                void Expect(string ip,int port,bool outgoing,bool udp,bool expected,byte[]? data=null,bool syn=false){
                    if(Match(eval,filter,ip,port,outgoing,udp,data,syn)!=expected)
                        throw new IOException($"Filter mismatch #{mask}: {ip} port {port} outgoing={outgoing} udp={udp} expected={expected}");
                    samples++;
                }
                foreach(bool outgoing in new[]{true,false}){
                    foreach(bool udp in new[]{true,false}){
                        // Public example endpoints only, never included in the live filter.
                        foreach(string ip in new[]{"176.114.124.24","95.181.182.185","185.73.193.68","77.88.44.242","185.62.202.2",
                            "176.114.120.24","130.117.76.67","185.73.194.82","77.88.55.242",
                            "93.184.216.34","104.16.0.1","192.168.1.1","2a02:6b8::2:242","2001:db8::7"})
                            Expect(ip,443,outgoing,udp,false);
                        Expect("162.159.135.232",443,outgoing,udp,outgoing&&dc);
                        Expect("142.251.155.17",443,outgoing,udp,outgoing&&yt);
                        Expect("2a00:1450:4001::1",443,outgoing,udp,outgoing&&yt);
                        Expect("149.154.167.99",443,outgoing,udp,outgoing&&tg);
                        Expect("2001:b28:f23d::123",443,outgoing,udp,outgoing&&tg);
                    }
                }
                foreach(int port in new[]{80,8888,8443,2053,2083,2087,2096}){
                    Expect("176.114.124.24",port,true,false,false);
                    Expect("149.154.167.99",port,true,false,tg&&port is 80 or 8888);
                    Expect("162.159.135.232",port,true,false,dc&&port is not (80 or 8888));
                }
                byte[] discovery=new byte[74],stun=new byte[20];
                discovery[1]=1;discovery[3]=70;
                BinaryPrimitives.WriteUInt32BigEndian(stun.AsSpan(4),0x2112a442);
                foreach(int port in new[]{19294,19344,50000,50100}){
                    Expect("203.0.113.8",port,true,true,dc,discovery);
                    Expect("203.0.113.8",port,true,true,false,stun);
                    Expect("203.0.113.8",port,true,true,false,new byte[74]);
                    Expect("203.0.113.8",port,false,true,false,discovery);
                }
                Expect("203.0.113.8",443,true,true,false,stun);
                int before=samples;
                byte[] quic2=new byte[1200];
                quic2[0]=0xdf;BinaryPrimitives.WriteUInt32BigEndian(quic2.AsSpan(1),0x6b3343cf);
                foreach(var (ip,enabled) in new[]{("162.159.135.232",dc),("142.251.155.17",yt),("2a00:1450:4001::1",yt),
                    ("149.154.167.99",tg),("2001:b28:f23d::123",tg)}){
                    Expect(ip,443,true,false,enabled,Array.Empty<byte>(),true);
                    Expect(ip,443,false,false,false,Array.Empty<byte>(),true);
                    Expect(ip,443,true,false,false,Array.Empty<byte>());
                    Expect(ip,443,true,false,false,new byte[]{23,3,3,0,2,1,2});
                    Expect(ip,443,true,true,false,new byte[1200]);
                    Expect(ip,443,true,true,enabled,quic2);
                    Expect(ip,443,false,true,false,quic2);
                    Expect(ip,443,true,true,false,quic2[..100]);
                    Expect(ip,443,true,false,enabled,new byte[64]);
                    foreach(bool udp in new[]{true,false}){
                        if(Match(eval,filter,ip,443,true,udp,adapter:8))throw new IOException("Unexpected capture on another adapter");
                        otherAdapter++;
                    }
                    int start=samples;
                    foreach(byte type in new byte[]{20,21,23}){
                        var encrypted=new byte[64];encrypted[0]=type;encrypted[1]=3;encrypted[2]=3;
                        Expect(ip,443,true,false,false,encrypted);
                    }
                    var first=new byte[1320];first[0]=22;first[1]=3;first[2]=1;first[3]=7;first[4]=12;first[5]=1;
                    var tail=new byte[489];tail[0]=48;tail[1]=167;
                    Expect(ip,443,true,false,enabled,first);
                    Expect(ip,443,true,false,enabled,tail);
                    Expect(ip,443,false,false,false,tail);
                    split+=samples-start;samples=start;
                    foreach(int port in new[]{53,853,5353,5355,784,8853}){
                        Expect(ip,port,true,true,false);
                        Expect(ip,port,true,false,false);
                        Expect(ip,port,false,true,false);
                        Expect(ip,port,false,false,false);
                    }
                }
                foreach(string ip in new[]{"1.1.1.1","8.8.8.8","8.8.4.4","9.9.9.9","77.88.8.8","77.88.8.1",
                    "2001:4860:4860::8888","2001:4860:4860::8844","2606:4700:4700::1111","127.0.0.1","::1",
                    "176.114.122.24","87.240.137.164","185.73.193.68","192.168.3.1","172.19.0.2"}){
                    Expect(ip,443,true,false,false);
                    Expect(ip,443,true,true,false);
                    Expect(ip,443,true,false,false,Array.Empty<byte>(),true);
                }
                if(Match(eval,filter,"203.0.113.8",50000,true,true,discovery,adapter:8))throw new IOException("Voice captured on wrong interface");
                otherAdapter++;
                byte[] withPort=(byte[])discovery.Clone();
                BinaryPrimitives.WriteUInt32BigEndian(withPort.AsSpan(4),0x12345678);
                Expect("203.0.113.8",50000,true,true,dc,withPort);
                BinaryPrimitives.WriteUInt16BigEndian(withPort.AsSpan(72),50001);
                foreach(int port in new[]{19294,19344,50000,50100})
                    Expect("203.0.113.8",port,true,true,dc,withPort);
                Expect("203.0.113.8",50000,false,true,false,withPort);
                Expect("203.0.113.8",50101,true,true,false,withPort);
                for(int offset=8;offset<72;offset++){
                    withPort[offset]=1;
                    Expect("203.0.113.8",50000,true,true,false,withPort);
                    withPort[offset]=0;
                }
                expanded+=samples-before;
                samples=before;
                check(true,$"driver scope mask {mask} and disabled services");
            }
            int exact=0;
            var endpoints=Enumerable.Range(1,96).Select(i=>IPAddress.Parse(i%2==0?"142.251.155."+i:"2a00:1450::"+i)).ToArray();
            string strict=await Generated(new[]{0,0,0},CaptureScope.Video(endpoints));
            foreach(var ip in endpoints.Select(a=>a.ToString()).Concat(new[]{"142.251.155.119","142.251.155.120","142.250.27.84","142.250.102.102","2a00:1450::110","172.217.113.4"})){
                bool included=endpoints.Contains(IPAddress.Parse(ip));
                foreach(bool udp in new[]{true,false}){
                    if(Match(eval,strict,ip,443,true,udp)!=included)throw new IOException("Wrong exact YouTube filter "+ip);
                    exact++;
                }
                if(Match(eval,strict,ip,443,true,false,Array.Empty<byte>(),true)!=included)throw new IOException("Wrong initial SYN "+ip);
                exact++;
            }
            // Run real compiled filters. A full table must not be collapsed
            // into a subnet. Verify every member and excluded neighbours.
            var full=Enumerable.Range(1,CaptureScope.Limit).Select(i=>IPAddress.Parse($"142.251.{110+i/240}.{i%240+1}")).ToArray();
            var isolatedIps=full.TakeLast(VideoEndpoints.LiveLimit).ToArray();
            var additional=Enumerable.Range(1,DiscordAddresses.Limit).Select(i=>IPAddress.Parse("93.184.215."+i)).ToArray();
            var splitPlans=EngineGroup.Plans([0,0,0],7,CaptureScope.Video(full),isolatedIps,additional);
            var priorPlans=EngineGroup.Plans([0,0,0],7,CaptureScope.Video(full.Except(isolatedIps)),[],additional);
            check(priorPlans.SequenceEqual(splitPlans.SkipLast(1))&&splitPlans.Select(p=>p.Slot).Distinct().Count()==splitPlans.Length,
                "passive handoff leaves confirmed media, voice and Telegram workers running");
            var changedDiscord=EngineGroup.Plans([0,0,0],7,CaptureScope.Video(full),isolatedIps,additional[..2]);
            check(splitPlans.Where(p=>p.Slot!=EngineGroup.ExtraSlot).SequenceEqual(changedDiscord.Where(p=>p.Slot!=EngineGroup.ExtraSlot)),
                "Discord DNS changes do not restart voice, Telegram or YouTube");
            int members=0;
            foreach(var plan in splitPlans){
                await Engine.Validate(plan.Args);
                var rule=plan.Args.Split("--wf-raw=\"")[1].Split('"')[0];
                if(!compile(rule,0,IntPtr.Zero,0,IntPtr.Zero,IntPtr.Zero))throw new IOException("Filter too large");
                if(plan.Slot==0){
                    if(Match(eval,rule,additional[0].ToString(),443,true,false))throw new IOException("Unexpected core address");
                    continue;
                }
                if(plan.Slot==EngineGroup.ExtraSlot){
                    if(plan.Args.Contains("discord_ip_discovery")||Match(eval,rule,"162.159.135.232",443,true,false))
                        throw new IOException("Extra slot includes unrelated Discord rules");
                    foreach(var extraIp in additional.Select(x=>x.ToString())){
                        if(!Match(eval,rule,extraIp,443,true,false)||Match(eval,rule,extraIp,8443,true,false)||
                           Match(eval,rule,extraIp,53,true,true))throw new IOException("Discord supplemental endpoint");
                    }
                    if(Match(eval,rule,"93.184.215.25",443,true,false))throw new IOException("Discord neighbour");
                }else{
                    var inPlan=System.Text.RegularExpressions.Regex.Matches(rule,@"remoteAddr==([0-9.]+)")
                        .Select(m=>m.Groups[1].Value).ToHashSet();
                    foreach(var address in full.Where(x=>inPlan.Contains(x.ToString()))){
                        if(!Match(eval,rule,address.ToString(),443,true,false)||
                           Match(eval,rule,address.ToString(),443,true,true)==isolatedIps.Contains(address))
                            throw new IOException("YouTube supplemental endpoint");
                        members++;
                    }
                }
                if(Match(eval,rule,"142.251.110.251",443,true,false)||Match(eval,rule,"142.251.112.250",443,true,true))
                    throw new IOException("Unexpected YouTube neighbour");
            }
            check(members==full.Length,"640 exact YouTube addresses and 24 Discord additions, no adjacent IPs");
            var publicIp=IPAddress.Parse("93.184.216.34");
            var node=VideoNode.Verify("rr2---sn-1234-ab.googlevideo.com",publicIp,[publicIp])!;
            string edge=await Generated(new[]{-1,0,-1},CaptureScope.Video([],[node]));
            foreach(bool udp in new[]{true,false}){
                if(!Match(eval,edge,publicIp.ToString(),443,true,udp)||Match(eval,edge,"93.184.216.35",443,true,udp)||
                   Match(eval,edge,publicIp.ToString(),53,true,udp)||Match(eval,edge,publicIp.ToString(),443,false,udp))
                    throw new IOException("Wrong ISP video cache scope");
            }
            check(true,"8 ISP cache decisions: exact address, neighbor, port and direction");
            string empty=await Generated(new[]{0,0,0},"false");
            if(Match(eval,empty,"142.251.155.4",443,true,false)||!Match(eval,empty,"162.159.135.232",443,true,false)||
               !Match(eval,empty,"149.154.167.99",443,true,false))throw new IOException("DNS failure changed another service");
            check(true,$"{exact+3} exact YouTube IP, adjacent Google, DNS failure decisions");
            check(true,$"{samples} synthetic IPv4/IPv6 packet decisions");
            check(true,$"{expanded} extra DNS, DoH, TLS, QUIC, UDP and direction decisions");
            check(true,$"{split} split handshake and encrypted record decisions");
            check(true,$"{otherAdapter} exclusions on other adapters");
        }finally{NativeLibrary.Free(lib);}
    }
}
