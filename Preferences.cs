using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;
using static EchiZAP.Ui;
namespace EchiZAP;
public partial class Shell{
    Options prefs=Options.Read();
    bool diagnosing;
    string lastReport="";
    void Preferences(object sender,RoutedEventArgs args){
        var dialog=BuildPreferences();
        dialog.ShowDialog();
    }
    Window BuildPreferences(){
        var dialog=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=566,Height=Math.Min(636,SystemParameters.WorkArea.Height-20),ResizeMode=ResizeMode.CanResize,
            MinHeight=400,MinWidth=480,Title=L("Настройки EchiZAP","EchiZAP settings"),Background=Card.B("#17151E"),Foreground=Card.B("#FAF7FC"),
            FontFamily=FontFamily,FontSize=14,Icon=Icon,ShowInTaskbar=false};
        dialog.Resources[typeof(Button)]=Resources[typeof(Button)];
        var body=new StackPanel{Margin=new(24,18,24,16)};
        dialog.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        TextBlock Text(string text,double size=13,string color="#BEB5CC"){
            var line=new TextBlock{Text=text,Foreground=Card.B(color),FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new(0,3,0,7)};
            body.Children.Add(line);return line;
        }
        CheckBox Option(string label,bool value){
            var box=new CheckBox{Content=label,IsChecked=value,Foreground=Card.B("#F6F1FB"),VerticalContentAlignment=VerticalAlignment.Center,Margin=new(0,6,0,7)};
            body.Children.Add(box);return box;
        }
        Text(L("Настройки","Settings"),23,"#F7F1FF").FontWeight=FontWeights.SemiBold;
        bool started=false,canStart=true;
        try{started=Startup.Enabled();}catch{canStart=false;}
        var automatic=Option(L("Запускать при входе в Windows","Start at Windows sign-in"),started);
        automatic.IsEnabled=canStart;
        Text(canStart?L("Задача Windows для текущего пользователя. Защищённая копия EXE хранится в Program Files.","Windows task for this user. A protected copy of the EXE is stored in Program Files."):L("Планировщик задач недоступен","Task Scheduler is unavailable"));
        var trayOnly=Option(L("При автозапуске сворачивать в трей","Start minimized to the tray at sign-in"),prefs.Tray);
        trayOnly.IsEnabled=started;
        automatic.Click+=(_,_)=>trayOnly.IsEnabled=automatic.IsChecked==true;
        var notices=Option(L("Уведомления при смене профиля в фоне","Notify me of background profile changes"),prefs.Notify);
        var quiet=Option(L("Экономить трафик фоновых проверок","Reduce background check traffic"),prefs.Quiet);
        Text(L("Проверять доступные сервисы раз в минуту вместо 22 секунд, резервные профили — в три раза реже.","Check healthy services every minute instead of every 22 seconds. Probe alternatives one third as often."));
        Text(L("Диагностика Telegram","Telegram diagnostics"),17,"#D7BEFF").FontWeight=FontWeights.SemiBold;
        var diag=new Button{Content=L("Проверить задержки","Test connection times"),HorizontalAlignment=HorizontalAlignment.Left,IsEnabled=!diagnosing};
        body.Children.Add(diag);
        var report=Text(lastReport!=""?lastReport:L("20 подключений без входа в аккаунт. Проверяются TCP, TLS, WebSocket и ответ Telegram.","20 connections without signing in. Measures TCP, TLS, WebSocket and Telegram response time."));
        diag.Click+=async (_,_)=>{
            if(diagnosing)return;
            diagnosing=true;diag.IsEnabled=false;
            report.Text=L("Проверяем соединения…","Checking connections…");
            try{
                await Task.Run(BridgeTests.Diagnose);
                var rows=File.ReadLines(Path.Combine(folder,"phases.log")).Select(l=>l.Split(' ')).Where(v=>v.Length==6&&v.All(a=>int.TryParse(a,out _))).Select(v=>v.Select(int.Parse).ToArray()).OrderBy(x=>x[5]).ToArray();
                var worst=rows.Last();double median=(rows[(rows.Length-1)/2][5]+rows[rows.Length/2][5])/2d;
                lastReport=L($"Успехов {rows.Length}/20, медиана {median:0.#} мс. Самое долгое подключение {worst[5]} мс.\n",$"Success {rows.Length}/20, median {median:0.#} ms. Slowest connection {worst[5]} ms.\n")+$"TCP {worst[1]} · TLS {worst[2]} · WS {worst[3]} · Telegram {worst[4]} "+L("мс","ms");
            }catch{lastReport=L("Нет подтверждённых ответов. Проверьте подключение.","No confirmed responses. Check your connection.");}
            finally{diagnosing=false;diag.IsEnabled=true;report.Text=lastReport;}
        };
        var err=Text("",12,Card.Red);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        body.Children.Add(buttons);
        var cancel=new Button{Content=L("Отмена","Cancel"),IsCancel=true,Margin=new(0,0,9,0)};
        var save=new Button{Content=L("Сохранить","Save"),IsDefault=true,Foreground=Card.B("#172922"),Background=Card.B("#B1EBD3")};
        buttons.Children.Add(cancel);buttons.Children.Add(save);
        cancel.Click+=(_,_)=>dialog.Close();
        save.Click+=(_,_)=>{
            try{
                if(canStart && (automatic.IsChecked==true)!=started)Startup.Set(!started);
                var updated=new Options(trayOnly.IsChecked==true,notices.IsChecked==true,quiet.IsChecked==true);
                updated.Save();prefs=updated;nextRace=nextTg=default;
                dialog.Close();Event(L("Настройки сохранены","Settings saved"),Card.Green);
            }catch(Exception e){err.Text=L("Не удалось сохранить. ","Save failed. ")+e.Message;}
        };
        return dialog;
    }
}
