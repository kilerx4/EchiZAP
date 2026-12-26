using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Collections.Generic;
using System.Linq;
namespace EchiZAP;
internal class Card{
    internal static readonly string[] Names={"Discord","YouTube","Telegram"};
    public readonly Policy Rule=new();
    public readonly ComboBox Picker=new(){Width=142,Height=35,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
    public readonly Border Root;
    readonly TextBlock status=Txt(13,"#BBC4D5"), detail=Txt(13,"#C5CAD5"),sub=Txt(12,"#A1A8B6"),label=Txt(13,"#C2C7D3");
    readonly Ellipse dot=new(){Width=7,Height=7,Margin=new(0,2,7,0)};
    readonly Canvas graph=new(){Width=114,Height=20,ClipToBounds=true};
    readonly Queue<int> history=new();
    public Report? Last;
    Report? lastDownload;
    internal bool Incomplete=>index==0&&lastDownload!=null&&(!lastDownload.Ok||!lastDownload.Verified);
    public string Name=>Names[index];
    readonly int index;
    static TextBlock Txt(double size,string color,string text="")=>new(){Text=text,FontSize=size,Foreground=B(color),VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis};
    internal static SolidColorBrush B(string color){var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));brush.Freeze();return brush;}
    public const string Green="#88DBB9",Amber="#E6B370",Red="#FF878C",Gray="#9CA5B6";
    public Card(int i,int mode,int current){
        index=i; Rule.Profile=current;Rule.Mode=mode;
        Root=new Border{Padding=new(4,14,0,14),BorderBrush=B("#31333C"),BorderThickness=new(0,0,0,1)};
        Grid grid=new();Root.Child=grid;
        foreach(double w in new double[]{52,0,152,146})grid.ColumnDefinitions.Add(new ColumnDefinition{Width=w==0?new(1,GridUnitType.Star):new(w)});
        var logo=new Grid{Width=36,Height=36,HorizontalAlignment=HorizontalAlignment.Left};
        var path=new Path{Fill=B(new[]{"#8C96FF","#FF5566","#56B9F0"}[i]),Stretch=Stretch.Uniform,Height=i==2?24:23,Width=i==2?27:31,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Data=Geometry.Parse(new[]{
        "M5,3 Q8,1 11,1 L12,3 Q15,2 18,3 L19,1 Q22,1 25,3 Q30,11 29,19 Q26,22 22,23 L20,20 L23,18 Q15,22 7,18 L10,20 L8,23 Q4,22 1,19 Q0,11 5,3 Z M8,12 A2.7,3.3 0 1 0 13.4,12 A2.7,3.3 0 1 0 8,12 M17,12 A2.7,3.3 0 1 0 22.4,12 A2.7,3.3 0 1 0 17,12",
        "M5,0 L23,0 Q28,0 28,5 L28,15 Q28,20 23,20 L5,20 Q0,20 0,15 L0,5 Q0,0 5,0 Z M11,5 L20,10 L11,15 Z",
        "M1,10 L24,1 Q26,0 25,4 L21,22 Q20,24 18,23 L10,17 Q9,16 11,14 L20,6 L8,14 L1,12 Q-1,11 1,10 Z"}[i])};
        logo.Children.Add(path);grid.Children.Add(logo);
        var body=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var top=new StackPanel{Orientation=Orientation.Horizontal};
        var title=Txt(17,"#F5F7FC",Name);title.FontWeight=FontWeights.SemiBold;title.Margin=new(0,0,14,0);
        top.Children.Add(title);top.Children.Add(dot);top.Children.Add(status);body.Children.Add(top);
        detail.Margin=new(0,4,0,2);body.Children.Add(detail);body.Children.Add(sub);Grid.SetColumn(body,1);grid.Children.Add(body);
        var box=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        label.HorizontalAlignment=HorizontalAlignment.Center;label.Margin=new(0,0,0,6);box.Children.Add(label);box.Children.Add(graph);
        Grid.SetColumn(box,2);grid.Children.Add(box);Grid.SetColumn(Picker,3);
        grid.Children.Add(Picker);Localize();
    }
    public void Localize(){
        int i=index,mode=Rule.Mode;
        Picker.ItemsSource=i==2?new[]{Ui.L("Авто","Auto"),Ui.L("Сначала WS","WS first"),Ui.L("Сначала DNS","DNS first"),Ui.L("Сначала TCP","TCP first"),Ui.L("Выключено","Off")}:new[]{Ui.L("Авто","Auto")}.Concat(Catalog.Names.Select((x,id)=>$"{id+1:00}  {x}")).Append(Ui.L("Выключено","Off")).ToArray();Picker.SelectedIndex=mode<0?Picker.Items.Count-1:mode;
        System.Windows.Automation.AutomationProperties.SetName(Picker,Name+Ui.L(" · режим"," · mode"));
        Picker.ToolTip=Ui.L("Авто меняет профиль при повторных сбоях. В ручном режиме выбор сохраняется.","Auto switches after repeated failures. Manual selections are saved.");
        if(i==2)Picker.ToolTip=Ui.L("Приоритет подключения. При ошибке автоматически проверяются другие прямые маршруты Telegram.","Connection preference. If a route fails, other direct Telegram routes are tried automatically.");
        graph.ToolTip=Ui.L("Время ответа за последние 18 проверок. Красным отмечены ошибки.","Response time for the last 18 checks. Red bars indicate failures.");
        sub.ToolTip=new[]{Ui.L("Счётчики WebRTC из журнала Discord, только основной голосовой канал.","WebRTC counters from the Discord log for the main voice channel only."),Ui.L("Проверяем HTTPS на видеосервере из кэша DNS. Содержимое ролика не читаем.","Checks HTTPS on a video server from the DNS cache. Video content stays private."),Ui.L("Проверка маршрута к DC2 и DC4. Это не проверка Telegram Web. Для связи нужен Telegram Desktop с включённым локальным прокси.","DC2 and DC4 reachability. Enable the local proxy in Telegram Desktop.")}[i];
    }
    public void Add(Report r){
        if(r.Full)lastDownload=r;
        Last=r;history.Enqueue(r.Ms);if(history.Count>18)history.Dequeue();graph.Children.Clear();
        int x=0;
        foreach(int n in history){
            double h=n<0?19:Math.Min(19,3+Math.Sqrt(n)*.32);
            var b=new Border{Width=4,Height=h,CornerRadius=new(1),Background=B(n<0?Red:n>2500?Amber:Green),Opacity=.77};
            Canvas.SetLeft(b,x);Canvas.SetBottom(b,0);graph.Children.Add(b);x+=6;
        }
    }
    public void Clear(){Last=lastDownload=null;history.Clear();graph.Children.Clear();}
    public bool Healthy=>!Incomplete&&Last is {Ok:true,Ms:<=2500};
    public void Paint(bool on,Voice v,TelegramBridge? tg=null,string yt="",int voice=0,bool paused=false,int flow=0){
        bool enable=Rule.Effective>=0&&on;
        string state=Ui.L("Проверка","Checking"),color=Gray;
        if(!enable){state=paused&&Rule.Effective>=0?Ui.L("На паузе","Paused"):Ui.L("Выключено","Off");}
        else if(Last!=null){
            if(!Last.Ok){state=Ui.L("Нет ответа","No response");color=Red;}
            else if(!Healthy){state=Ui.L("Медленно","Slow");color=Amber;}
            else{state=Ui.L("Доступен","Available");color=Green;}
            if(index==0&&(v.Issue||v.Silent)){state=v.VoiceBad||v.Silent?Ui.L("Проверить голос","Check voice"):Ui.L("Сбой шлюза","Gateway error");color=Amber;}
        }
        if(index==0&&enable&&v.StreamFailure&&!v.NoRoute){state=Ui.L("Сбой трансляции","Stream failed");color=Amber;}
        if(index==1&&enable&&Last is {} ytCheck){
            if(ytCheck is {Ok:true,MediaChecked:false}){state=Ui.L("Только сайт","Site only");color=Amber;}
            else if(ytCheck is {MediaChecked:true,Front.Ok:true,Data.Ok:false}){state=Ui.L("Нет связи с видео","Video unreachable");color=Red;}
            else if(Healthy&&ytCheck.MediaChecked)state=Ui.L("Видеосервер доступен","Video server reachable");
        }
        if(index==2 && enable){
            if(tg==null){state=Ui.L("Нет прокси","No proxy");color=Amber;}
            else if(tg.LastFailed is var failed&&failed!=0){state=(failed<0?Ui.L("Сбой медиа DC","Media failed DC"):Ui.L("Сбой DC","Failed DC"))+Math.Abs((int)failed);color=Amber;}
            else if(tg.Sessions>0 && tg.InBytes>0){state=Ui.L("Подключён","Connected");color=Green;}
            else if(Healthy){state=Ui.L("Прокси готов","Proxy ready");color=Green;}
            else if(Last!=null && Last.Front.Ok!=Last.Data.Ok){state=Ui.L("Частично","Partial");color=Amber;}
        }
        if(index<2&&enable&&Last is {Verified:false}){state=Ui.L("Без подтверждения","Unverified");color=Amber;}
        if(enable&&Incomplete&&Last is {Ok:true}&&!v.Issue&&!v.Silent){
            state=lastDownload!.Verified?Ui.L("Сбой загрузки","Load failed"):Ui.L("Без подтверждения","Unverified");
            color=Amber;
        }
        if(index==0&&enable&&v.Launching){state=v.LaunchStalled?Ui.L("Долгий запуск","Slow start"):Ui.L("Запуск","Starting");color=Amber;}
        if(index==1&&enable&&flow<0){state=flow==-2?Ui.L("Проверяем видео","Rechecking media"):Ui.L("Сбой передачи","Transfer issue");color=Amber;}
        if(index==1&&enable&&flow==2){state=Ui.L("Получены данные","Data received");color=Green;}
        status.Text=state;status.Foreground=dot.Fill=B(color);
        detail.Text=enable?(Incomplete&&Last is {Ok:true}?lastDownload:Last)?.Detail??Ui.L("Ожидание ответа","Waiting for response"):Ui.L("Правила не применяются","Rules inactive");
        detail.ToolTip=(index==0&&enable?Ui.L("Последняя полная проверка · ","Last full check · ")+(lastDownload?.Detail??"—"):Ui.L("Время нового подключения по самому медленному адресу.","New connection time for the slowest endpoint."))+"\n"+detail.Text;
        sub.Text=enable?index switch{0=>v.Status+"   ·   UDP "+(voice+1),1 when flow==-2=>Ui.L("Браузер · два соединения без потока","Browser · two connections without a data burst"),
            1 when flow<0=>Ui.L("Окно YouTube · сбои видеосервера","YouTube window · media server errors"),
            1 when flow==2=>Ui.L("Браузер · получены данные с видеосервера","Browser · received media server data"),
            1 when flow>0=>Ui.L("Окно YouTube · идут данные","YouTube window · receiving data"),
            1=>Last switch{
            {Verified:false}=>Ui.L("Проверка профиля не подтверждена","Profile check unconfirmed"),
            {MediaChecked:false}=>Ui.L("Ждём адрес видеосервера","Waiting for a video server address"),
            {MediaChecked:true,Data.Ok:true}=>Ui.L("Зависло на 0:00? Обновите вкладку","Stuck at 0:00? Reload the tab"),
            {MediaChecked:true,Data.Ok:false}=>Rule.Mode==0?Ui.L("Проверяем другие профили","Testing other profiles"):Ui.L("Попробуйте режим «Авто»","Try Auto mode"),
            _=>yt},_=>tg==null?Ui.L("Прокси не запущен","Proxy stopped"):tg.Sessions>0?Ui.L("Сеансов ","Sessions ")+tg.Sessions+"  ·  "+tg.Dcs+Ui.L("  ·  получено ","  ·  received ")+(tg.InBytes/1048576d).ToString("0.00")+Ui.L(" МБ"," MB"):Ui.L("Ожидание Telegram Desktop","Waiting for Telegram Desktop")}:"";

        label.ToolTip=index<2&&enable?Catalog.Names[Rule.Effective]:null;
        label.Text=enable?(index==2?(string.IsNullOrEmpty(tg?.Used)?"MTProto":tg.Used):Ui.L("Профиль ","Profile ")+(Rule.Effective+1)):"—";
        if(index==1&&enable&&Last?.MediaProfile is >=0 and <32){
            int media=Last.MediaProfile.Value;
            label.Text=Ui.L($"Сайт {Rule.Effective+1} · Видео {media+1}",$"Site {Rule.Effective+1} · Video {media+1}");
            label.ToolTip=Ui.L("Сайт · ","Site · ")+Catalog.Names[Rule.Effective]+"\n"+Ui.L("Видео · ","Video · ")+Catalog.Names[media];
        }
        graph.Visibility=enable?Visibility.Visible:Visibility.Hidden;
    }
}
