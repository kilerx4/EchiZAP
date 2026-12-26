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
    Antigravity? gravity;
    void StopAntigravity(){
        gravity?.Dispose();
        gravity=null;
    }
    bool diagnosing;
    string lastReport="";
    void Preferences(object sender,RoutedEventArgs args){
        var dialog=BuildPreferences();
        dialog.ShowDialog();
    }
    Window BuildPreferences(){
        var dialog=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=566,Height=Math.Min(805,SystemParameters.WorkArea.Height-20),ResizeMode=ResizeMode.CanResize,
            MinHeight=400,MinWidth=480,Title=L("Настройки EchiZAP","EchiZAP settings"),Background=Card.B("#17151E"),Foreground=Card.B("#FAF7FC"),
            FontFamily=FontFamily,FontSize=14,Icon=Icon,ShowInTaskbar=false};
        dialog.Resources[typeof(Button)]=Resources[typeof(Button)];
        var body=new StackPanel{Margin=new(24,18,24,16)};
        var layout=new DockPanel{Background=dialog.Background};
        dialog.Content=layout;
        TextBlock Text(string text,double size=13,string color="#BEB5CC"){
            var line=new TextBlock{Text=text,Foreground=Card.B(color),FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new(0,3,0,7)};
            body.Children.Add(line);return line;
        }
        CheckBox Option(string label,bool value){
            var box=new CheckBox{Content=label,IsChecked=value,Foreground=Card.B("#F6F1FB"),VerticalContentAlignment=VerticalAlignment.Center,Margin=new(0,6,0,7)};
            body.Children.Add(box);return box;
        }
        Text(L("Настройки","Settings"),23,"#F7F1FF").FontWeight=FontWeights.SemiBold;
        Text("Antigravity   ·   "+L("Эксперимент","Experimental"),17,"#D7BEFF").FontWeight=FontWeights.SemiBold;
        Text(L("Закройте Antigravity и запустите его отсюда. На этот сеанс приложение использует Ethernet или Wi-Fi в обход VPN. Доступ к Gemini зависит от аккаунта и региона.",
            "Quit Antigravity and launch it here. This session uses Ethernet or Wi-Fi outside the VPN. Gemini access depends on your account and region."));
        var smart=Option(L("SmartDNS для API Antigravity и Gemini","SmartDNS for Antigravity and Gemini APIs"),gravity?.Smart==true);
        Text(L("Для одного запуска отметьте SmartDNS и нажмите «Запустить Antigravity». Pereval и MagicDNS видят ваш IP и имена API. Вход в Google идёт напрямую. Настройки Windows и файлы Antigravity не меняются.",
            "Select SmartDNS and click Launch Antigravity for this session. Pereval and MagicDNS can see your IP and API hostnames. Google sign-in uses a direct connection. Windows settings and Antigravity files stay unchanged."));
        var launch=new Button{HorizontalAlignment=HorizontalAlignment.Left};
        body.Children.Add(launch);
        var gravityStatus=Text("",13,"#B1EBD3");
        string? hint=null;
        void PaintGravity(){
            bool active=gravity?.Active==true;
            smart.IsEnabled=!active&&!preview;
            launch.IsEnabled=!preview&&running&&!shutting;
            launch.Content=active?L("Остановить прокси","Stop proxy"):L("Запустить Antigravity","Launch Antigravity");
            if(!active&&gravity!=null){
                StopAntigravity();
                hint=L("Сеанс завершён. Если приложение осталось открытым, перезапустите его.","Session ended. Restart the app if it is still open.");
            }
            gravityStatus.Text=active?
                (gravity!.Smart?(gravity.ProviderName.Length>0?gravity.ProviderName:"SmartDNS"):L("Напрямую","Direct"))+
                L($"  ·  ответы TLS {gravity.Replies}  ·  ошибки {gravity.Failures}",$"  ·  TLS replies {gravity.Replies}  ·  errors {gravity.Failures}") :
                !running?L("Сначала запустите EchiZAP.","Start EchiZAP first."):hint??L("Выключено. После остановки прокси перезапустите Antigravity.","Off. Restart Antigravity after stopping the proxy.");
        }
        launch.Click+=(_,_)=>{
            if(preview||!running||shutting)return;
            if(gravity?.Active==true){
                StopAntigravity();
                hint=L("Прокси выключен. Перезапустите Antigravity обычным способом.","Proxy stopped. Restart Antigravity normally.");
            }else{
                hint=null;
                StopAntigravity();
                try{gravity=Antigravity.Start(smart.IsChecked==true);}
                catch(FileNotFoundException){hint=L("Не найден файл %LocalAppData%\\Programs\\Antigravity\\Antigravity.exe","Missing %LocalAppData%\\Programs\\Antigravity\\Antigravity.exe");}
                catch(InvalidOperationException){hint=L("Сначала полностью закройте Antigravity.","Quit Antigravity completely first.");}
                catch(UnauthorizedAccessException){hint=L("Windows не предоставила обычные права. Запуск отменён.","Windows denied a standard user session. Launch cancelled.");}
                catch{hint=L("Не удалось запустить Antigravity с локальным прокси.","Could not launch Antigravity with the local proxy.");}
            }
            PaintGravity();
        };
        PaintGravity();
        Text(L("Основные","General"),17,"#D7BEFF").FontWeight=FontWeights.SemiBold;
        bool started=false,canStart=true;
        try{started=Startup.Enabled();}catch{canStart=false;}
        var automatic=Option(L("Запускать при входе в Windows","Start at Windows sign-in"),started);
        automatic.IsEnabled=canStart;
        Text(canStart?L("Задача Windows для текущего пользователя. Защищённая копия EXE хранится в Program Files.","Windows task for this user. A protected copy of the EXE is stored in Program Files."):L("Планировщик задач недоступен","Task Scheduler is unavailable"));
        var trayOnly=Option(L("При автозапуске сворачивать в трей","Start minimized to the tray at sign-in"),prefs.Tray);
        trayOnly.IsEnabled=started;
        automatic.Click+=(_,_)=>trayOnly.IsEnabled=automatic.IsChecked==true;
        var notices=Option(L("Уведомлять о профилях и новых версиях в фоне","Notify me of profile changes and updates in the background"),prefs.Notify);
        var autoCheck=Option(L("Проверять обновления EchiZAP на GitHub","Check GitHub for EchiZAP updates"),prefs.AutoCheck);
        Text(L("При запуске и каждые 6 часов. Загрузка и перезапуск только по кнопке «Обновить».","At launch and every 6 hours. Click Update to download and restart."));
        var secure=Option(L("Защищённый DNS только для EchiZAP","Secure DNS for EchiZAP only"),prefs.ProtectedDns);
        var dnsStatus=Text("",13,"#B1EBD3");
        void PaintDns()=>dnsStatus.Text=secure.IsChecked!=prefs.ProtectedDns?L("Применится при сохранении","Applies when saved"):
            (prefs.ProtectedDns?"DNS over HTTPS · ":"")+SecureDns.Status;
        secure.Click+=(_,_)=>PaintDns();PaintDns();
        Text(L("Автовыбор по задержке. При сбое — другой защищённый сервер. DNS Windows и браузера не меняется.",
            "Selects by latency and retries over HTTPS only. Windows and browser DNS stay unchanged."));
        var detect=Option(L("YouTube в открытых вкладках Яндекс Браузера","Find YouTube video servers in Yandex Browser"),prefs.YandexDiscovery);
        Text(L("Читает имя сайта в начале TLS-соединений Яндекса с Google. Сохраняет в памяти только имена видеосерверов YouTube. Записи действуют 90 секунд и не пишутся на диск.",
            "Checks the site name at the start of Yandex Browser TLS connections to Google. Only YouTube video server names are kept in memory. Entries expire after 90 seconds. No names are saved to disk."));
        var quiet=Option(L("Экономить трафик фоновых проверок","Reduce background check traffic"),prefs.Quiet);
        Text(L("Проверять доступные сервисы раз в минуту вместо 22 секунд, резервные профили — в три раза реже.","Check healthy services every minute instead of every 22 seconds. Probe alternatives one third as often."));
        var logging=Option(L("Записывать диагностику за 24 часа","Keep diagnostics for 24 hours"),prefs.Logging);
        Text(L("«Сохранить логи» создаст ZIP на рабочем столе. Отправьте его avgrain вручную. Сообщения, адреса и ключи в архив не попадают.","Save logs creates a ZIP on the desktop. Send it manually to avgrain. Messages, addresses and keys are excluded."));
        var community=Option(L("Telegram · резерв из @ProxyMTProto в режиме Авто","Telegram · @ProxyMTProto fallback in Auto mode"),prefs.Community);
        Text(L("Сторонние прокси видят ваш IP и время соединения. Проверка каждые 15 минут. Удаление после более 10 дней сбоев.","Third-party proxies see your IP and connection times. Checked every 15 minutes. Removed after more than 10 days of failures."));
        var status=Text("",13,"#B1EBD3");
        var refresh=new Button{Content=L("Обновить резерв","Refresh fallback"),HorizontalAlignment=HorizontalAlignment.Left};
        body.Children.Add(refresh);
        void PaintPool(){
            var pool=tg?.Pool;
            refresh.IsEnabled=pool!=null&&!pool.Checking&&community.IsChecked==true;
            status.Text=pool==null&&preview?L("В режиме проверки резерв не запускается.","Fallback is inactive during UI tests."):
                pool==null&&prefs.Community&&community.IsChecked==true&&!running?
                L("На паузе · проверка возобновится после запуска","Paused · checks resume on start"):
                pool==null?L("Для запуска включите резерв, сохраните и выберите Авто.","Enable fallback, save and select Auto to start.") :
                (pool.Checking?L("Проверка… ","Checking… "):pool.FeedError?L("Лента недоступна · ","Feed unavailable · "):"")+
                L($"В ленте {pool.Found}  ·  работают {pool.Working} из {pool.Saved} сохранённых",$"Found {pool.Found}  ·  {pool.Working} working of {pool.Saved} saved");
        }
        var tick=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        tick.Tick+=(_,_)=>{PaintPool();PaintDns();PaintGravity();};dialog.Closed+=(_,_)=>tick.Stop();
        dialog.Loaded+=(_,_)=>{if(!preview)tick.Start();};PaintPool();
        refresh.Click+=async (_,_)=>{
            if(tg?.Pool is not {} pool)return;
            refresh.IsEnabled=false;await Task.Run(()=>pool.Refresh(true));PaintPool();
        };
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
        buttons.Margin=new(24,10,24,14);
        DockPanel.SetDock(buttons,Dock.Bottom);layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var cancel=new Button{Content=L("Отмена","Cancel"),IsCancel=true,Margin=new(0,0,9,0)};
        var save=new Button{Content=L("Сохранить","Save"),IsDefault=true,Foreground=Card.B("#172922"),Background=Card.B("#B1EBD3")};
        buttons.Children.Add(cancel);buttons.Children.Add(save);
        cancel.Click+=(_,_)=>dialog.Close();
        save.Click+=(_,_)=>{
            try{
                if(canStart && (automatic.IsChecked==true)!=started)Startup.Set(!started);
                var updated=new Options(trayOnly.IsChecked==true,notices.IsChecked==true,quiet.IsChecked==true,logging.IsChecked==true,community.IsChecked==true,autoCheck.IsChecked==true,secure.IsChecked==true,detect.IsChecked==true);
                updated.Save();
                if(updated.ProtectedDns!=prefs.ProtectedDns||updated.YandexDiscovery!=prefs.YandexDiscovery){
                    generation++;CancelDownloads();ResetVideo();
                    SecureDns.Configure(updated.ProtectedDns);
                    checkedAt=default;pending=true;
                }
                prefs=updated;updates.Configure(prefs.AutoCheck);
                Log.On(!preview&&prefs.Logging);LogSettings();
                tg?.ConfigureCommunity(prefs.Community&&!preview&&cards[2].Rule.Mode==0,folder);
                Request();nextRace=nextTg=default;
                dialog.Close();Event(L("Настройки сохранены","Settings saved"),Card.Green);
            }catch(Exception e){err.Text=L("Не удалось сохранить. ","Save failed. ")+e.Message;}
        };
        return dialog;
    }
}
