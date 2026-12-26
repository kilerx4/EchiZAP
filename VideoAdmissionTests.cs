using System;
using System.Linq;
using System.Net;

namespace EchiZAP;

internal static class VideoAdmissionTests {
    internal static void Run(Action<bool,string> check){
        var start=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        var pin=IPAddress.Parse("142.251.155.17");
        var page=IPAddress.Parse("142.251.155.18");
        var media=IPAddress.Parse("142.251.155.19");
        var provider=IPAddress.Parse("93.184.216.34");
        const string host="rr1---sn-abcd.googlevideo.com";
        var pages=VideoEndpoints.Pages([pin,provider],[],[
            new("unrelated.googlevideo.com",media,60),
            new("bad.c.youtube.com",media,60),
            new(host,media,60),
            new("youtube.com.example.org",media,60),
            new("www.youtube.com",media,2),
            new("youtube.com",provider,60),
            new("www.youtube.com",page,3),
            new("youtube.com",page,60)
        ],start,start.AddSeconds(2));
        check(pages.SequenceEqual([pin,page]),
            "WMI page scope accepts only fresh exact page names and Google page pins");
        var pair=VideoNode.Verify(host,media,[])!;
        var cache=new VideoEndpoints();
        var snapshot=cache.Publish(pages,[],[pair],pair,start);
        check(snapshot.YandexOnly.SequenceEqual([media])&&cache.Verified(host,media)==pair,
            "an unconfirmed media row cannot remove the Yandex restriction through the page list");

        var events=new YandexMediaTap.Arrivals();
        const int id=17,port=51000;
        check(events.TryStart(id,port,true,999)&&!events.TryStart(id,port,false,1000)&&
            !events.TryStart(id,port,false,1001)&&events.Workers==1&&
            events.RetryOrFinish(id,port,false,false)&&events.Workers==1&&
            !events.TryStart(id,port,false,1002)&&!events.RetryOrFinish(id,port,false,false)&&events.Workers==0,
            "a FLOW arriving during BIND survives the rate window and retries a missed socket exactly once");
        check(events.TryStart(id,port,true,1010)&&!events.TryStart(id,port,false,1011)&&
            !events.RetryOrFinish(id,port,true,false)&&!events.TryStart(id,port,false,1012)&&events.Workers==0,
            "a successful BIND consumes the waiting FLOW without a second inspection");
        check(events.TryStart(id,port,true,2100)&&!events.TryStart(id,port,false,2101)&&
            !events.RetryOrFinish(id,port,false,true)&&events.Workers==0&&
            events.TryStart(id,port,false,2102)&&!events.RetryOrFinish(id,port,true,false),
            "cancellation releases a waiting FLOW so a new session can use the same tuple");
        var full=new YandexMediaTap.Arrivals();
        check(Enumerable.Range(0,8).All(i=>full.TryStart(id,port+i,true,10))&&
            !full.TryStart(id,port+8,false,11)&&!full.TryStart(id,port,false,11)&&
            full.RetryOrFinish(id,port,false,false)&&full.Workers==8,
            "a full worker pool can reuse a BIND slot for the matching FLOW");
        for(int i=0;i<8;i++)full.RetryOrFinish(id,port+i,false,true);
        check(full.Workers==0,"all passive workers drain before unloading the driver library");
    }
}
