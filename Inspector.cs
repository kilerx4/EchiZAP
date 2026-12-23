using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;
namespace EchiZAP;
internal sealed class Inspector:Window {
    readonly Shell app;
    readonly StackPanel rows=new(),bars=new(){Orientation=Orientation.Horizontal};
    readonly TextBlock top=Line("",14), summary=Line("",13),description=Line("",13),foot=Line("",13),events=Line("",12);
    readonly ComboBox group=new(){Width=230,Height=36},voice=new(){Width=230,Height=36};
    readonly string[] titles={"Discord · HTTPS","YouTube · HTTPS",Ui.L("Discord · голос","Discord · voice"),"Telegram · DC2","Telegram · DC4",Ui.L("Telegram · медиа DC2","Telegram · media DC2"),Ui.L("Telegram · медиа DC4","Telegram · media DC4")};
    string signature="";
    static TextBlock Line(string s,double n,string c="#B5C4D8")=>new(){Text=s,FontSize=n,Foreground=Card.B(c),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    public Inspector(Shell owner){
        app=owner;Title=Ui.L("EchiZAP   /   Рейтинг и история","EchiZAP   /   Rankings and history");Width=875;Height=Math.Min(784,SystemParameters.WorkArea.Height-20);MinWidth=780;MinHeight=570;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Card.B("#111016");Foreground=Card.B("#EDF5FA");FontFamily=new FontFamily("Segoe UI");
        foreach(var k in new[]{typeof(Button),typeof(ComboBox),typeof(ComboBoxItem)})Resources[k]=owner.Resources[k];
        var area=new DockPanel{Margin=new(24,18,24,16)};Content=area;
        var panel=new StackPanel();DockPanel.SetDock(panel,Dock.Top);area.Children.Add(panel);
        var hdr=new DockPanel();var check=new Button{Content=Ui.L("Проверить сейчас","Check now"),FontSize=14};check.Click+=(_,_)=>app.Boost();
        DockPanel.SetDock(check,Dock.Right);hdr.Children.Add(check);
        var title=Line(Ui.L("Рейтинг и история","Rankings and history"),23,"#F1F6FF");title.FontWeight=FontWeights.SemiBold;hdr.Children.Add(title);panel.Children.Add(hdr);
        top.Margin=new(0,8,0,14);panel.Children.Add(top);
        var box=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,0,8)};
        group.ItemsSource=titles;group.SelectedIndex=0;group.SelectionChanged+=(_,_)=>Sync();
        box.Children.Add(group);box.Children.Add(new TextBlock{Text=Ui.L("Голосовой профиль","Voice profile"),Foreground=Card.B(Card.Gray),VerticalAlignment=VerticalAlignment.Center,Margin=new(32,0,14,0),FontSize=13});
        voice.ItemsSource=new[]{Ui.L("Авто по звонкам","Auto by call")}.Concat(Catalog.Voices.Select((s,i)=>$"{i+1}  {s}")).ToArray();
        voice.SelectedIndex=owner.book.LockedVoice+1;voice.SelectionChanged+=(_,_)=>{app.SetVoice(voice.SelectedIndex-1);Sync();};
        box.Children.Add(voice);panel.Children.Add(box);
        summary.Margin=new(0,5,0,9);panel.Children.Add(summary);panel.Children.Add(bars);
        var legend=Line(Ui.L("24 часа назад                                     Доступность по часам  ·  серый — нет данных                                        Сейчас","24 hours ago                                     Availability by hour  ·  gray means no data                                          Now"),12);
        legend.Margin=new(0,4,0,9);panel.Children.Add(legend);
        description.Margin=new(0,1,0,12);panel.Children.Add(description);
        panel.Children.Add(Row(new[]{"№",Ui.L("Стратегия","Strategy"),Ui.L("Успехи","Success"),Ui.L("Медиана","Median"),Ui.L("Последний","Latest"),Ui.L("Статус","Status")},false,true));
        var footer=new StackPanel{Margin=new(0,12,0,0)};DockPanel.SetDock(footer,Dock.Bottom);area.Children.Add(footer);
        footer.Children.Add(foot);events.Margin=new(0,8,0,0);footer.Children.Add(events);
        area.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Sync();
    }
    static Border Row(string[] cols,bool active,bool header=false){
        var g=new Grid();double[] widths={44,0,86,103,112,117};
        for(int i=0;i<cols.Length;i++){
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=widths[i]==0?new(1,GridUnitType.Star):new(widths[i])});
            var label=Line(cols[i],header?12:13,header?Card.Gray:active?Card.Green:i==5&&cols[i]==Ui.L("Сбой","Failed")?Card.Red:"#E1E9F7");
            Grid.SetColumn(label,i);g.Children.Add(label);
        }
        return new Border{Child=g,Background=Card.B(header?"#352E43":active?"#274038":"#24212C"),Padding=new(12,7,10,7),Margin=new(0,0,0,2),CornerRadius=new(5)};
    }
    internal void Sync(){
        int g=group.SelectedIndex;if(g<0)return;
        var book=app.book;var r=book.Sets[g];int active=g<2?app.Selected(g):g==2?book.VoiceIndex:app.TelegramPriority(g);
        top.Text=app.WireLabel+"   ·   "+app.raceText+"   ·   Zapret2 #"+app.Module;
        string[] names=g<2?Catalog.Names:g==2?Catalog.Voices:Catalog.Routes;
        var order=(g==0?r.DiscordTable(Ranking.Now):r.Table(names.Length)).Where(x=>g is not (3 or 4)||x.Id!=1).ToArray();
        var time=Ranking.Now;
        var points=(g<2?book.History.Where(x=>x.Id==g):r.Samples.Where(x=>x.Ms!=-2)).Where(x=>time-x.Time<86400).ToArray();
        int n=points.Length,k=points.Count(x=>x.Ms>=0);
        string rate=n==0?"—":(100d*k/n).ToString("F1")+"%";
        summary.Text=Ui.En?$"Last 24 hours   ·   {k} of {n} successful   ·   {rate}     /     Profiles with a successful sample   {order.Count(x=>x.Wins>0)} of {order.Length}":$"{(g<2?"Активный сервис":"Замеры группы")} за сутки   ·   {k} из {n} успешно   ·   {rate}     /     Вариантов с успешным замером   {order.Count(x=>x.Wins>0)} из {order.Length}";
        description.Text=g switch{0=>Ui.L("Полная загрузка страницы, JS, API и подтверждение шлюза.  ","Full page, JS, API and gateway ACK.  ")+app.Quality,1=>app.YtLabel+Ui.L("   ·   Входящие данные проходят напрямую.","   ·   Incoming data stays direct."),2=>app.Quality+Ui.L("  Вызовы автоматически не создаются.","  No calls are initiated automatically."),_=>app.TgMedia+Ui.L("   ·   В таблице — время до служебного ответа Telegram.","   ·   Time to a valid Telegram response.")};
        foot.Text=g==1?Ui.L("В рейтинг идут проверки сайта, API и видеосервера. Они не подтверждают воспроизведение ролика.","Only site, API and media server checks together count. They do not confirm playback."):g==0?Ui.L("В рейтинге только полные проверки. Сначала стабильность, затем скорость. Для плановой смены нужны два успеха подряд.","Only full checks count. Reliability comes first. Routine switches require two consecutive passes."):Ui.L("Рейтинг учитывает последние 12 замеров за сутки, задержку, разброс и ошибки. Профиль меняется для новых соединений.","Rankings use the last 12 daily samples, latency, variation and errors. Only new connections switch profiles.");
        events.Text=book.Switches.Count>0?string.Join("\n",book.Switches.Take(3).Select(Ui.TranslateLog)):Ui.L("Пока нет автоматических переключений.","No automatic switches yet.");
        var key=$"{app.network}:{g}:{n}:{active}:{time/30}:{r.Samples.Count}:{r.Samples.LastOrDefault()?.Time}";
        if(key==signature)return;signature=key;
        bars.Children.Clear();
        for(int h=23;h>=0;h--){
            long end=time-h*3600;var bin=points.Where(t=>t.Time<=end&&t.Time>end-3600).ToArray();
            int ok=bin.Count(t=>t.Ms>=0);int count=bin.Length;
            string fill=count==0?"#364254":ok==count?Card.Green:ok==0?Card.Red:Card.Amber;
            bars.Children.Add(new Border{Width=26,Height=18,Margin=new(0,0,4,0),CornerRadius=new(3),Background=Card.B(fill),ToolTip=DateTimeOffset.FromUnixTimeSeconds(end-3600).LocalDateTime.ToString("HH:mm")+"–"+DateTimeOffset.FromUnixTimeSeconds(end).LocalDateTime.ToString("HH:mm")+"   "+ok+" / "+count});
        }
        rows.Children.Clear();
        foreach(var a in order){
            string state=a.Id==active?(g<2?Ui.L("Выбран","Selected"):g==2?Ui.L("След. вход","Next call"):Ui.L("Приоритет","Preferred")):a.Count==0?Ui.L("Нет данных","No data"):a.Last<0?Ui.L("Сбой","Failed"):a.Last>2500?Ui.L("Медленно","Slow"):a.Wins>1?Ui.L("Резерв","Backup"):Ui.L("Первый успех","First success");
            if(g==0&&a.Id!=active&&a.Last>=0)state=r.Stable(a,time)?Ui.L("Резерв","Backup"):Ui.L("Перепроверка","Recheck");
            rows.Children.Add(Row(new[]{(a.Id+1).ToString("00"),names[a.Id],a.Count==0?"—":a.Wins+" / "+a.Count,a.Median<0?"—":a.Median+Ui.L(" мс"," ms"),a.Last<0?(a.Count>0?Ui.L("Сбой","Failed"):"—"):a.Last+Ui.L(" мс"," ms"),state},a.Id==active));
        }
    }
}
