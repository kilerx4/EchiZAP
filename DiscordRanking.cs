using System;
using System.Linq;
using System.Collections.Generic;

namespace EchiZAP;

// Only the Discord HTTPS ranking uses this policy. Voice, video and Telegram
// retain their own samples. A light probe never replaces a download result.
internal partial class Ranking {
    internal void RecordDiscord(int id,Report report,bool active){
        if(!report.Full||report.RateLimited)return;
        Add(id,report.Verified?report.Ms:-2,active);
    }
    internal int Round(int id)=>Samples.Count(x=>x.Id==id);
    Tick[] Recent(int id,long now)=>Samples.AsEnumerable().Reverse()
        .Where(x=>x.Id==id&&x.Time>=now-86400&&x.Ms!=-2).Take(12).ToArray();
    internal Result DiscordStats(int id,long now){
        var recent=Recent(id,now);
        int n=recent.Length;
        var times=recent.Where(t=>t.Ms>=0).Select(t=>t.Ms).Order().ToArray();
        int wins=times.Length,median=wins==0?-1:(times[(wins-1)/2]+times[wins/2])/2;
        int p90=wins==0?0:times[(wins*9-1)/10];
        int streak=recent.TakeWhile(t=>t.Ms<0).Count();
        int cost=wins==0?999999:median+(p90-median)/3;
        return new(id,n,wins,n==0?-1:recent[0].Ms,median,cost,n==0?long.MaxValue:now-recent[0].Time,streak);
    }
    internal bool Stable(Result r,long now)=>r.Age<=1800 && r.Last>=0 && r.Wins>=2 && r.Wins*5>=r.Count*4
        && Recent(r.Id,now).Take(2).All(t=>t.Ms>=0&&now-t.Time<=7200);
    internal IEnumerable<Result> DiscordTable(long now)=>Enumerable.Range(0,32).Select(id=>DiscordStats(id,now))
        .OrderByDescending(x=>Stable(x,now)).ThenByDescending(x=>x.Last>=0)
        .ThenByDescending(x=>x.Count==0?-1:(double)x.Wins/x.Count).ThenBy(x=>x.Score);
    internal int NextDiscord(int current,long now){
        var rows=DiscordTable(now).Where(x=>x.Id!=current).ToArray();
        // Confirm a promising route twice, then explore the rest of the catalog.
        var repeat=rows.FirstOrDefault(x=>x.Last>=0&&x.Age>=30&&x.Age<=1800&&x.Wins*5>=x.Count*4&&!Stable(x,now));
        if(repeat!=null)return repeat.Id;
        int[] priority={22,2,9,19,24};
        var fresh=rows.Where(x=>x.Count==0&&!Samples.Any(t=>t.Id==x.Id&&now-t.Time<1200))
            .OrderBy(x=>Array.IndexOf(priority,x.Id) is int p&&p>=0?p:99).FirstOrDefault();
        var refresh=rows.FirstOrDefault(x=>x.Last>=0&&x.Age>=1200&&x.Age<7200);
        if(refresh!=null&&!rows.Any(x=>Stable(x,now)&&x.Age<1200))return refresh.Id;
        return fresh?.Id??rows.OrderBy(x=>Samples.LastOrDefault(t=>t.Id==x.Id)?.Time??0).First().Id;
    }
    internal int SelectDiscord(int current,bool emergency,long now){
        if(now<Pause||now-Switched<45)return current;
        var cur=DiscordStats(current,now);
        var alternatives=DiscordTable(now).Where(r=>r.Id!=current&&r.Last>=0&&r.Age<=1800).ToArray();
        var best=alternatives.FirstOrDefault(x=>Stable(x,now));
        if(emergency||cur.Streak>=2){
            // A single recent, complete success can rescue a broken route.
            best??=alternatives.FirstOrDefault(x=>x.Age<=600);
        }else{
            if(best==null||cur.Count<2||now-Switched<120)return current;
            int reliability=best.Wins*cur.Count-cur.Wins*best.Count;
            if(reliability<0||reliability==0&&(cur.Last<0||cur.Score-best.Score<Math.Max(250,cur.Score*.22)))return current;
        }
        if(best==null)return current;
        Winner=best.Id;Switched=now;return Winner;
    }
}
