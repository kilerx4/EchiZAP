using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;
namespace EchiZAP;

public partial class Shell:Window{
    readonly Forms.NotifyIcon tray=new();
    readonly System.Collections.Generic.Dictionary<string,System.Drawing.Icon> icons=new();
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    void TrayColor(string key){
        if(!icons.TryGetValue(key,out var icon)){
            using var bm=new System.Drawing.Bitmap(32,32);
            using var g=System.Drawing.Graphics.FromImage(bm);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var fill=new System.Drawing.SolidBrush(System.Drawing.ColorTranslator.FromHtml(key));
            g.FillEllipse(fill,0,0,31,31);
            using var pen=new System.Drawing.Pen(System.Drawing.Color.FromArgb(15,27,34),3){LineJoin=System.Drawing.Drawing2D.LineJoin.Round};
            g.DrawLines(pen,new System.Drawing.Point[]{new(9,9),new(23,9),new(9,23),new(23,23)});
            var h=bm.GetHicon();try{icon=(System.Drawing.Icon)System.Drawing.Icon.FromHandle(h).Clone();}finally{DestroyIcon(h);}
            icons[key]=icon;
        }
        if(tray.Icon!=icon)tray.Icon=icon;
    }
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly EngineGroup engine=new();
    readonly UpdateSession updates=new();
    internal bool Paused=>!running;
    void UpdateClick(object sender,RoutedEventArgs e){
        if(!preview&&!shutting&&ready)_=updates.Click();
    }
    void CancelUpdate(object sender,RoutedEventArgs e)=>updates.Cancel();
    void PaintUpdates(UpdateSession? sample=null){
        var model=sample??updates;
        CancelDownload.Content=Ui.L("Отмена","Cancel");
        CancelDownload.Visibility=model.CanCancel?Visibility.Visible:Visibility.Collapsed;
        var menu=tray.ContextMenuStrip!.Items;
        InstallButton.Content=UpdateButton.Content=menu[7].Text=model.Label;
        menu[7].Enabled=UpdateButton.IsEnabled=InstallButton.IsEnabled=!model.Busy&&!shutting;
        UpdateButton.ToolTip=InstallButton.ToolTip=UpdateHint.Text=model.Detail;
        UpdateNotice.Visibility=model.Available||model.Installing?Visibility.Visible:Visibility.Collapsed;
        UpdateButton.Visibility=UpdateNotice.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        menu[5].Enabled=PrefsButton.IsEnabled=!model.Installing;
        VersionText.Text="avgrain   ·   EchiZAP "+SupportLog.Version+"   ·   Zapret2 1.0.9";
    }
    readonly Voice voice=new();
    TelegramBridge? tg;
    string lastTg="",errTg="";
    void StopTelegram(){tg?.Dispose();tg=null;lastTg="";errTg="";}
    void SetTelegram(){
        if(wire==null || !running || VpnHold || cards[2].Rule.Mode==-1){StopTelegram();return;}
        try{
            int mode=cards[2].Rule.Mode;
            if(tg==null){
                tg=new TelegramBridge(wire,preview?null:folder,mode);
                Event(Ui.L("Telegram Desktop  ·  прокси на 127.0.0.1:","Telegram Desktop  ·  proxy at 127.0.0.1:")+tg.Port);
            }
            tg.Update(wire,mode);tg.ConfigureCommunity(mode==0&&prefs.Community&&!preview,folder);errTg="";
            if(openTelegram){
                openTelegram=false;
                Dispatcher.BeginInvoke(OpenProxyDialog);
            }
        }catch(Exception e){
            if(errTg!=e.Message)Event(Ui.L("Прокси Telegram  ·  ","Telegram proxy  ·  ")+e.Message,Card.Red);
            Log.Add(ActionKind.Fault,Area.Telegram,SupportLog.Error(e));
            errTg=e.Message;
        }
    }
    void ActivateTelegram(object sender,RoutedEventArgs e)=>OpenProxyDialog();
    void OpenProxyDialog(){
        if(tg==null)return;
        try{
            TelegramLauncher.Open(tg);
            Event(Ui.L("Проверьте адрес 127.0.0.1:","Check 127.0.0.1:")+tg.Port+Ui.L(" в Telegram Desktop и подтвердите подключение."," in Telegram Desktop and confirm."));
        }catch{Event(Ui.L("Не удалось открыть Telegram Desktop. Проверьте установку Telegram.","Could not open Telegram Desktop. Check your installation."),Card.Amber);}
    }
    readonly Card[] cards=new Card[3];
    readonly bool preview;
    bool running,busy,quitting,shutting,pending,refreshRequested,ready;
    DateTime next,checkedAt,retryEngine;
    int engineFaults;
    Wire? wire;
    string prior="",error="";
    readonly string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP");
    string Settings=>Path.Combine(folder,"modes-2.json");
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    bool openTelegram;
    public Shell(bool preview,bool openTelegram=false){
        this.openTelegram=openTelegram;
        this.preview=preview;InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-20);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-20);
        Directory.CreateDirectory(folder);
        InitAvatar();
        if(!preview){voice.Discovery+=WatchDiscovery;voice.DiscoveryResult+=FinishDiscovery;}
        if(!preview)engine.BrowserMedia+=(profile,udp,host,address,port)=>{
            var source=endpoints;
            var epoch=System.Threading.Volatile.Read(ref generation);
            if(address!=null&&!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(()=>{
                    if(epoch!=generation||source!=endpoints||!running||VpnHold||shutting||cards[1].Rule.Effective<0)return;
                    source.Observe(host,address);
                    var node=udp?null:source.Verified(host,address);
                    int trial=mediaChoice.Trial(node,profile-1,Ranking.Now);
                    Log.Add(ActionKind.BrowserMedia,Area.YouTube,Outcome.Unverified,profile,udp?1:0,udp&&port==0?1:0,e:trial);
                    if(port>0)SampleTraffic(profile,udp,host,address,port,trial);
                }));
        };
        if(!preview)engine.VoiceDiscovery+=(primary,actual)=>{
            voice.RecordDiscovery(DateTime.Now,primary,actual);
            Log.Add(ActionKind.VoiceDiscovery,Area.Voice,Outcome.Ok,actual,primary);
        };
        int[] cfg={0,0,0,8,5,0};
        try{int[]? saved=JsonSerializer.Deserialize<int[]>(File.ReadAllText(Settings));if(saved?.Length==6 && saved.Take(2).All(n=>n>=-1&&n<=32)&&saved[2]>=-1&&saved[2]<=3&&saved.Skip(3).All(n=>n>=0&&n<=31))cfg=saved;}catch{}
        for(int i=0;i<3;i++){
            int id=i;
            var c=cards[i]=new Card(i,cfg[i],cfg[3+i]);
            Cards.Children.Add(c.Root);
            c.Picker.SelectionChanged+=(_,_)=>Change(id);
        }
        var icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
        Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        tray.Icon=icon;tray.Text="EchiZAP";
        var menu=tray.ContextMenuStrip=new Forms.ContextMenuStrip();
        menu.Items.Add(Ui.L("Открыть EchiZAP","Open EchiZAP"),null,(_,_)=>OpenWindow());
        menu.Items.Add(Ui.L("Проверить сейчас","Check now"),null,(_,_)=>Request());
        menu.Items.Add(Ui.L("Остановить","Stop"),null,(_,_)=>Toggle());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Ui.L("Остановить и выйти","Stop and exit"),null,(_,_)=>Quit());
        menu.Items.Insert(3,new Forms.ToolStripMenuItem(Ui.L("Настройки","Settings"),null,(_,_)=>{OpenWindow();Preferences(this,new RoutedEventArgs());}));
        menu.Items.Add(Ui.L("Сохранить логи","Save logs"),null,(_,_)=>ExportLogs(this,new RoutedEventArgs()));
        menu.Items.Add(new Forms.ToolStripMenuItem("",null,(_,_)=>{OpenWindow();UpdateClick(this,new RoutedEventArgs());}));
        updates.Changed+=()=>{if(!shutting)PaintUpdates();};
        updates.Message+=msg=>{
            if(shutting)return;
            Event(msg,updates.State==UpdateState.Error?Card.Amber:Card.Green);
            if(updates.Available)Notify(msg);
        };
        updates.Restart+=Quit;
        tray.DoubleClick+=(_,_)=>OpenWindow();tray.BalloonTipClicked+=(_,_)=>OpenWindow();
        Localize();
        SourceInitialized+=(_,_)=>{int one=1;DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle,20,ref one,4);};
        Closing+=(_,e)=>{if(!quitting){e.Cancel=true;Hide();}};
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)Hide();};
        if(!preview)System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=AddressChanged;
        Closed+=(_,_)=>{StopTraffic();System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=AddressChanged;timer.Stop();launchLife?.Cancel();updates.Dispose();StopAntigravity();Log.Stop();StopTelegram();tray.Visible=false;tray.Dispose();foreach(var ic in icons.Values)ic.Dispose();icon.Dispose();engine.Dispose();};
        var rtcTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        rtcTimer.Tick+=(_,_)=>PollVoice();
        Loaded+=(_,_)=>rtcTimer.Start();
        Closed+=(_,_)=>{rtcTimer.Stop();StopTrace();youtube?.Dispose();};
        timer.Tick+=(_,_)=>{if(!preview)updates.Tick();ReadVpn();Step();};
        Loaded+=async (_,_)=>{
            if(!preview){
                Log.On(prefs.Logging);
                Log.Add(ActionKind.Start);
                LogSettings();
                tray.Visible=true;
                updates.Configure(prefs.AutoCheck);
                if(UpdateHandoff.Updated)Event(Ui.L("Установлена EchiZAP ","Updated to EchiZAP ")+SupportLog.Version,Card.Green);
            }
            bool startup=Environment.GetCommandLineArgs().Contains("--startup");
            if(startup && prefs.Tray && !preview)Hide();
            if(preview) _=InspectApp();
            Paint();
            try{
                await Task.Run(Engine.Install);
                if(!startup&&!preview)try{
                    await Task.Run(()=>{
                        if(Startup.ProtectedCopy){
                            if(UpdateHandoff.Updated)Startup.SyncPortable(UpdateHandoff.PriorHash);
                        }else if(Startup.Enabled())Startup.Set(true);
                    });
                }catch{Event(Ui.L("Не удалось обновить автозапуск","Could not refresh startup task"),Card.Amber);}
                ready=true;running=!UpdateHandoff.Paused&&!Environment.GetCommandLineArgs().Contains("--paused");pending=true;
                if(!running)Log.Add(ActionKind.Pause);
                Event("EchiZAP "+SupportLog.Version+Ui.L("  ·  Правила применяются к новым соединениям.","  ·  Rules apply to new connections."));
                timer.Start();ReadVpn();Step();
            }catch(Exception e){Problem(e);ready=true;timer.Start();}
        };
    }
    void AddressChanged(object? sender,EventArgs args){
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{
            if(shutting)return;
            nextVpn=default;ReadVpn();
            if(running&&!VpnHold&&ready){
                // Even if the adapter name stays the same, a DNS result
                // obtained before an address notification may now be stale.
                generation++;CancelDownloads();
                pending=true;
                Request();
            }
        }));
    }
    void Save(){
        if(preview)return;
        try{
            var json=JsonSerializer.Serialize(cards.Select(c=>c.Rule.Mode).Concat(cards.Select(c=>c.Rule.Profile)));
            File.WriteAllText(Settings+".tmp",json);File.Move(Settings+".tmp",Settings,true);
        }catch{Event(Ui.L("Не удалось сохранить выбор профилей.","Could not save profile settings."),Card.Amber);}
    }
    public void OpenWindow(){Show();WindowState=WindowState.Normal;Activate();}
    void Quit(){shutting=true;CancelDownloads();Backup();timer.Stop();if(!busy){quitting=true;Close();}}
    void Notify(string msg){
        if(prefs.Notify&&!IsVisible)tray.ShowBalloonTip(4500,"EchiZAP",msg,Forms.ToolTipIcon.Info);
    }
    void Event(string msg,string color="#C2C6D0"){
        if(preview)File.AppendAllText(Path.Combine(folder,"verify.log"),DateTime.Now.ToString("HH:mm:ss")+" "+msg+Environment.NewLine);
        var row=new DockPanel{Margin=new(0,2,0,2)};
        row.Children.Add(new TextBlock{Text=DateTime.Now.ToString("HH:mm:ss"),FontSize=12,Foreground=Card.B(Card.Gray),Width=70});
        row.Children.Add(new TextBlock{Text=msg,FontSize=13,TextWrapping=TextWrapping.Wrap,Foreground=Card.B(color)});
        Events.Children.Insert(0,row);History.ScrollToTop();
        if(Events.Children.Count>60)Events.Children.RemoveAt(60);
    }
    void Toggle(){
        if(!ready||shutting)return;generation++;CancelDownloads();nextRace=default;nextVpn=default;ReadVpn();
        running=!running;ResetVoicePolicy();if(!running){ResetVideo();launchLife?.Cancel();StopAntigravity();StopTelegram();engine.Stop();}Log.Add(running?ActionKind.Resume:ActionKind.Pause);error="";engineFaults=0;pending=true;
        foreach(var c in cards){c.Clear();}
        Event(running?Ui.L("Возобновляем работу.","Resuming."):Ui.L("Модуль остановлен пользователем.","Stopped by user."));
        Step();Paint();
    }
    void PowerClick(object s,RoutedEventArgs e)=>Toggle();
    void Retry(object s,RoutedEventArgs e)=>Request();
    void Request(){if(!running||!ready||VpnHold)return;refreshRequested=true;Step();}
    void Change(int id){
        if(localizing)return;
        if(!ready)return;generation++;CancelDownloads();nextRace=default;
        var c=cards[id];int m=c.Picker.SelectedIndex;
        if(m<0)return;
        if(id==1){StopTraffic();mediaChoice.Reset();mediaChoice.Focus(wire?.Video);}
        c.Rule.Mode=m==c.Picker.Items.Count-1?-1:m;c.Clear();
        if(id==1&&c.Rule.Effective<0)ResetVideo();
        Log.Add(ActionKind.Mode,(Area)(id+1),c.Rule.Mode<0?Outcome.Off:c.Rule.Mode==0?Outcome.Auto:Outcome.Manual,c.Rule.Effective+1);
        pending=true;Save();Event(c.Name+"  ·  "+c.Picker.SelectedItem);
        Step();
    }
    int[] Modes()=>cards.Select(c=>c.Rule.Effective).ToArray();
    void Paint(){
        bool enabled=running&&!VpnHold&&engine.Alive;
        int browserFlow=signals.Status(wire?.Video,Environment.TickCount64);
        int relayFlow=youtube?.TransferState??0;
        int flow=browserFlow>0?browserFlow:relayFlow!=0?relayFlow:browserFlow;
        int n=cards.Count(c=>c.Rule.Effective>=0),ok=cards.Count(c=>c.Rule.Effective>=0&&c.Healthy && c.Last?.Verified==true && (c!=cards[1]||c.Last.MediaChecked&&flow>=0) && (c!=cards[2]||tg!=null&&!tg.RecentFailure) && (c!=cards[0]||(!voice.Silent&&!voice.Issue&&!voice.StreamFailure&&!voice.Launching)));
        string h=!ready?Ui.L("Подготовка модуля","Preparing engine"):error!=""?Ui.L("Ошибка запуска","Startup error"):!running?Ui.L("Остановлено","Stopped"):n==0?Ui.L("Все сервисы выключены","All services off"):wire==null?Ui.L("Нет прямого подключения","No direct connection"):!enabled?Ui.L("Запускаем Zapret2","Starting Zapret2"):checkedAt==default?Ui.L("Проверяем соединения","Checking connections"):ok==n?Ui.L("Все проверки пройдены","All checks passed"):Ui.L($"Проверки пройдены   {ok} из {n}",$"Checks passed   {ok} of {n}");
        if(n==1 && enabled && wire!=null && checkedAt!=default)h=ok==1?Ui.L("Проверки пройдены","Checks passed"):Ui.L("Есть сбой соединения","Connection issue");
        bool waiting=enabled&&cards[1].Rule.Effective>=0&&cards[1].Last is {Ok:true,Verified:true,MediaChecked:false};
        if(waiting&&ok==n-1)h=Ui.L("Ждём видеосервер YouTube","Waiting for YouTube video server");
        if(running&&engine.Partial){h=Ui.L("Часть правил недоступна · повторяем проверку","Some rules unavailable · retrying");}
        if(running&&VpnHold)h=Ui.L("Автопауза · VPN","Paused for VPN");
        Headline.Text=h;
        string hue=error!=""?Card.Red:!running||n==0?Card.Gray:enabled&&wire!=null&&ok==n?Card.Green:!waiting&&checkedAt!=default&&ok==0?Card.Red:Card.Amber;
        Lamp.Fill=Card.B(hue);TrayColor(hue);
        Route.Text=error!=""?Ui.L("Подробности в событиях","See events for details"):!running?Ui.L("Проверки сервисов и обработка трафика выключены","Service checks and traffic processing are off"):wire==null?Ui.L("Ожидание Ethernet или Wi-Fi","Waiting for Ethernet or Wi-Fi"):wire.Name+Ui.L("   /   прямая проверка","   /   direct checks")+"   ·   "+vpnStatus;
        Clock.Text=checkedAt==default?"—":checkedAt.ToString("HH:mm:ss");
        Power.Content=running?Ui.L("Остановить","Stop"):Ui.L("Запустить","Start");Power.IsEnabled=ready;
        Refresh.Content=busy?Ui.L("Проверяем…","Checking…"):Ui.L("Проверить","Check");Refresh.IsEnabled=running&&!VpnHold&&!busy&&n>0;
        if(running&&VpnHold)Route.Text=vpnStatus+Ui.L("  ·  возобновление после отключения","  ·  resumes after disconnect");
        YtLaunch.Content="YouTube";
        YtPlayer.Content=Ui.L("По ссылке","Play link");
        YtPlayer.ToolTip=Ui.L("Открыть ролик в плеере YouTube. Звук включается в плеере.","Play a YouTube link. Use the player controls to unmute.");
        YtLaunch.ToolTip=Ui.L("Отдельное окно Яндекс Браузера. Только YouTube через локальное подключение EchiZAP.","Separate Yandex Browser profile. Only YouTube uses the local EchiZAP connection.");
        YtPlayer.IsEnabled=YtLaunch.IsEnabled=CanRelay&&File.Exists(AntigravityLaunch.Browser);
        DcLaunch.IsEnabled=enabled&&!busy&&!dcLaunching&&!preview&&cards[0].Rule.Effective>=0;
        DcLaunch.ToolTip=Ui.L("Сначала выйдите из Discord через трей. Проверим загрузку и выберем адреса на один запуск.","Quit Discord from the tray first. Test downloads and pick addresses for one launch.");
        DcLaunch.Content=dcLaunching?Ui.L("Подбор…","Testing…"):Ui.L("Запустить Discord","Launch Discord");

        foreach(var c in cards)c.Paint(enabled,voice,tg,YtLabel,sessionVoice,running&&VpnHold,flow);
        Race.Text=raceText;
        Race.ToolTip=Ui.L("Нажмите «Рейтинг и история», чтобы посмотреть все замеры.","Open Rankings and history for all results.");
        if(inspector?.IsVisible==true)inspector.Sync();
        TgConnect.IsEnabled=tg!=null && !preview;
        bool linked=tg!=null&&tg.Sessions>0&&tg.InBytes>0;
        TgTitle.Text=tg==null?"Telegram Desktop":("Telegram Desktop   ·   127.0.0.1:"+tg.Port);
        TgInfo.Text=tg==null?(errTg!=""?Ui.L("Не удалось запустить прокси. См. события.","Local proxy failed. See events."):Ui.L("Локальный прокси выключен","Local proxy off")):linked?Ui.L("Трафик идёт через EchiZAP. Для связи оставьте его в трее.","Traffic is using EchiZAP. Keep the app in the system tray."):Ui.L("Нажмите кнопку и подтвердите локальный прокси в Telegram.","Click the button and confirm the local proxy in Telegram.");
        if(running&&VpnHold)TgInfo.Text=Ui.L("Прокси на паузе. Для работы через VPN отключите его в Telegram.","Relay paused. Disable it in Telegram to use your VPN.");
        TgConnect.Content=linked?Ui.L("Настройки Telegram","Telegram settings"):Ui.L("Подключить Telegram","Connect Telegram");
        tray.ContextMenuStrip!.Items[2].Text=running?Ui.L("Остановить","Stop"):Ui.L("Запустить","Start");
        tray.ContextMenuStrip.Items[1].Enabled=running&&!VpnHold&&!busy;
        UiLabel4.Text=!prefs.Logging?Ui.L("Запись выкл.","Logging off"):Log.WriteFailed?Ui.L("Ошибка записи","Log error"):Ui.L("Журнал · 24 ч","Log · 24 h");
        tray.Text="EchiZAP  ·  "+h;
    }
    void Problem(Exception e){
        ResetVideo();generation++;CancelDownloads();
        Log.Add(ActionKind.Fault,Area.Engine,SupportLog.Error(e));
        error=e.Message;StopAntigravity();running=false;pending=false;
        StopTelegram();try{StopTrace();engine.Stop();}catch{}
        string s=error.Length>340?error[^340..]:error;
        Event(s,Card.Red);Notify(Ui.L("Ошибка запуска. Откройте EchiZAP.","Startup error. Open EchiZAP."));Paint();
    }
    string videoScope="false";
    VideoEndpoints endpoints=new();
    readonly DiscordAddresses discordAddresses=new();
    System.Threading.CancellationTokenSource? addressLife;
    System.Net.IPAddress[] appliedDiscord=[],discordScope=[];
    async Task<bool> ReadDiscordScope(){
        if(preview||cards[0].Rule.Effective<0||!SecureDns.Protected){discordScope=[];return true;}
        if(discordAddresses.Due){
            using var life=addressLife=new System.Threading.CancellationTokenSource();
            try{await discordAddresses.Resolve(life.Token);}
            catch(OperationCanceledException) when(life.IsCancellationRequested){return false;}
            finally{if(addressLife==life)addressLife=null;}
        }
        discordScope=discordAddresses.Last;
        return !pending&&!VpnHold&&running&&!shutting;
    }
    DateTime nextVideo;
    async void Step(){
        if(busy||!ready||shutting)return;
        if(VpnHold||dcLaunching||!running&&!pending)return;
        busy=true;
        try{
            bool configuring=pending;
            if(configuring){
                pending=false;
                if(!running||!Modes().Any(n=>n>=0)){
                    StopTelegram();StopTrace();engine.Stop();checkedAt=default;
                    raceText=Ui.L("Автоподбор остановлен","Auto selection stopped");return;
                }
                if(cards[2].Rule.Mode==-1)StopTelegram();
                if(!File.Exists(Path.Combine(Engine.Root,"winws2.exe")))await Task.Run(Engine.Install);
                next=DateTime.MinValue;checkedAt=default;
            }
            if(!running||pending||shutting||!Modes().Any(n=>n>=0))return;
            bool videoDue=cards[1].Rule.Effective>=0&&DateTime.UtcNow>=nextVideo;
            bool discordDue=!preview&&cards[0].Rule.Effective>=0&&SecureDns.Protected&&discordAddresses.Due;
            if(configuring||DateTime.Now>=next||refreshRequested||videoDue||discordDue){
                var detected=await Task.Run(Wire.Detect);
                if(pending||!running||shutting)return;
                bool changedAdapter=detected==null?wire!=null:!detected.SameLink(wire)||network!=Catalog.Network(detected);
                if(changedAdapter){
                    if(wire!=null)SecureDns.Configure(prefs.ProtectedDns);
                    ResetVideo();wire=detected;
                    Log.Add(ActionKind.Network,Area.App,wire==null?Outcome.NoNetwork:Outcome.Connected);
                    foreach(var c in cards)c.Clear();
                    if(wire!=null)LoadNetwork(wire);
                    else{generation++;CancelDownloads();rateText="";}
                    Event(wire==null?Ui.L("Адаптер недоступен. Подбор приостановлен.","No adapter. Auto selection paused."):Ui.L("Проверки через ","Checks via ")+wire.Name+".");
                }
                if(wire==null){
                    refreshRequested=false;StopTrace();engine.Stop();StopTelegram();
                    next=DateTime.Now.AddSeconds(8);return;
                }
                if(!await ReadDiscordScope())return;
                bool videoChanged=!discordScope.SequenceEqual(appliedDiscord);
                if(cards[1].Rule.Effective>=0&&(configuring||changedAdapter||refreshRequested||DateTime.UtcNow>=nextVideo)){
                    var resolver=endpoints;
                    var snapshot=await resolver.Refresh(!preview,configuring||changedAdapter||refreshRequested);
                    if(resolver!=endpoints)return;
                    if(pending||VpnHold||!running||shutting)return;
                    videoChanged|=UpdateVideoScope(snapshot,configuring||changedAdapter);
                }
                if(configuring||changedAdapter||videoChanged){
                    Paint();Apply();
                    await engine.Switch(EngineGroup.Plans(Modes(),wire.Index,videoScope,yandexOnly,discordScope),()=>running&&!VpnHold&&!pending&&!shutting);
                    if(pending||!running||shutting)return;
                    ScopeApplied();
                }
                if(configuring||changedAdapter||refreshRequested||DateTime.Now>=next)SetTelegram();
            }
            if(wire==null)return;
            if(!engine.Alive&&DateTime.Now>=retryEngine){
                if(!engine.Partial&&++engineFaults>3)throw new Exception(Ui.L("Модуль несколько раз завершился. Проверьте конфликты с другими программами.","Engine stopped repeatedly. Check for conflicts."));
                Event(engine.Partial?Ui.L("Часть правил недоступна. Восстанавливаем их без остановки остальных сервисов.","Retrying unavailable rules while the other services stay active."):
                    Ui.L("Модуль остановился, восстанавливаем работу.","Engine stopped. Recovering."),Card.Amber);
                Log.Add(ActionKind.Restart,Area.Engine,Outcome.Failed,a:engineFaults);
                retryEngine=DateTime.Now.AddSeconds(20);
                Apply();await engine.Switch(EngineGroup.Plans(Modes(),wire.Index,videoScope,yandexOnly,discordScope),()=>running&&!VpnHold&&!pending&&!shutting);
            }
            if(VpnHold||pending||!running||shutting)return;
            if(!engine.Alive&&!engine.Partial)return;
            if(engine.Alive)engineFaults=0;
            StartDiscovery();PrimeDiscovered();
            if(CanRelay)youtube?.Resume();
            if(tg!=null && tg.Sessions>0 && tg.InBytes>0 && lastTg!=tg.Dcs){
                lastTg=tg.Dcs;Event(Ui.L("Telegram Desktop  ·  есть входящие данные через ","Telegram Desktop  ·  received data from ")+lastTg,Card.Green);
            }
            if(tg!=null && tg.Sessions==0)lastTg="";
            UpdateRates();
            if(DateTime.Now<next&&!refreshRequested){Scout();return;}
            bool manual=refreshRequested;
            refreshRequested=false;Paint();
            var route=wire;var checking=generation;
            PollVoice();
            if(manual||cards[0].Last==null||voice.LaunchStalled&&DateTime.UtcNow-lastDiscordPage>TimeSpan.FromSeconds(60))
                nextDiscordPage=default;
            var tasks=cards.Select((c,i)=>c.Rule.Effective<0||engine.Partial&&!engine.Serving(i)?Task.FromResult<Report?>(null):Probe(i,route)).ToArray();
            bool Obsolete()=>checking!=generation||pending||!running||shutting||VpnHold;
            (Report?[] Results,bool RetryVideo) batch;
            try{batch=await CheckServices(Task.WhenAll(tasks),route,checking);}
            catch(Exception) when(Obsolete()){return;}
            if(Obsolete())return;
            var (results,retryVideo)=batch;
            var now=checkedAt=DateTime.Now;bool changed=retryVideo;
            if(Engine.LastError!=""){Log.Add(ActionKind.Fault,Area.Engine,Outcome.Failed);Event(Ui.L("Ошибка правила: ","Rule error — ")+Engine.LastError,Card.Red);Engine.LastError="";}
            if(cards[0].Rule.Effective>=0){
                if(!voice.NoRoute)UpdateCall();
                if(voice.LaunchStalled)Log.Add(ActionKind.DiscordStart,Area.Discord,Outcome.Stalled,cards[0].Rule.Effective+1);
                if(voice.Live||voice.Issue)Log.Add(ActionKind.VoiceStats,Area.Voice,voice.Issue?Outcome.Stalled:voice.Heard?Outcome.Receiving:Outcome.Waiting,
                    sessionVoice+1,voice.Rtt,(int)Math.Round(voice.Loss*10),(int)voice.Variation,voice.JitterBuffer);
            }
            if(tg!=null)Log.Add(ActionKind.ProxyState,Area.Telegram,tg.RecentFailure?Outcome.Failed:tg.Sessions>0?Outcome.Connected:Outcome.Waiting,
                0,tg.Sessions,(int)tg.LastConnect,tg.Hits,tg.InBytes>0?1:0);
            for(int i=0;i<3;i++){
                var r=results[i];if(r==null)continue;
                var c=cards[i];var old=c.Last;
                Log.Probe(i,i==2?0:c.Rule.Effective+1,r);
                c.Add(r);
                bool issue=i==0&&(voice.Issue||voice.Launching);
                bool bad=!c.Healthy||issue||!r.Verified;
                string reason=issue?(voice.VoiceBad||voice.Launching?voice.Status:Ui.L("нет связи со шлюзом","gateway unavailable")):!r.Ok?r.Detail:Ui.L("ответ ","response ")+r.Ms+Ui.L(" мс"," ms");
                if((!c.Incomplete||r.Full||!r.Ok)&&(old==null||old.Ok!=r.Ok||(old.Ms>2500)!=(r.Ms>2500)||r.Full&&!r.Ok))
                    Event(c.Name+"  ·  "+(bad?reason:Ui.L("ответ ","response ")+r.Ms+Ui.L(" мс"," ms")),bad?Card.Amber:Card.Green);
                var track=book.Sets[i];
                if(i==2||(i==0?r.Full:r.MediaChecked)&&r.Verified&&!r.RateLimited)book.History.Add(new Tick(Ranking.Now,i,r.Ms,true));
                if(i==2)continue;
                int id=c.Rule.Effective;
                if(i==0){
                    if(r.RateLimited){discordBackoff=DateTime.UtcNow.AddMinutes(3);continue;}
                    track.RecordDiscord(id,r,true);
                    if(r.Verified)fails[i]=r.Ok?0:fails[i]+1;
                    if(!r.Full&&!r.Ok&&DateTime.UtcNow-lastDiscordPage>TimeSpan.FromSeconds(45))nextDiscordPage=default;
                    if(r.Full&&r.Verified&&!r.Ok)nextRace=default;
                }else{
                    if(r.RateLimited)continue;
                    if(r.Verified){
                        fails[i]=r.Front.Ok&&r.Front.Ms<=2500?0:fails[i]+1;
                        pageOnly.Add(id,r.Front.Ms,true);
                        if(r.MediaChecked&&r.MediaProfile is int media){
                            track.Add(media,r.Data.Ms,true);
                            if(c.Rule.Mode==0&&mediaChoice.Record(route.Video,media,r,Ranking.Now))Apply();
                        }
                        if(!r.Ok)nextRace=default;
                    }
                }
                if(!r.Verified&&(old?.Verified!=false||old.Stages?.Hint!=r.Stages?.Hint))
                    Event(c.Name+"  ·  "+(r.Stages?.Hint??Ui.L("Не подтверждено","Unverified"))+Ui.L(" · вне рейтинга"," · excluded"),Card.Amber);
                if(c.Rule.Mode!=0||i==1&&!r.Verified)continue;
                bool emergency=i==0 && (voice.CanSwitch&&!voice.VoiceBad||voice.LaunchStalled&&!r.Ok);
                if(Choose(i,emergency))changed=true;
            }
            if(changed)next=DateTime.Now.AddSeconds(3);
            else if(cards[0].Rule.Effective>=0&&voice.Launching)next=now.AddSeconds(9);
            else next=now.AddSeconds(cards.Take(2).Any(c=>c.Rule.Effective>=0&&!c.Healthy)?11:prefs.Quiet?60:22);
            Backup();Scout();
            if(voice.Status!=prior&&voice.Silent&&cards[0].Rule.Effective>=0&&!prior.Contains(Ui.L("нет входящих","no incoming")))Event("Discord  ·  "+voice.Status+Ui.L(". Возможна пауза в разговоре.",". Others may be silent."),Card.Amber);
            prior=voice.Status;
        }catch(Exception) when(VpnHold||!running||shutting||pending){}
        catch(Exception e){Problem(e);}
        finally{
            busy=false;Paint();
            if(shutting)Quit();
            else if(!VpnHold&&(pending||refreshRequested&&running&&Modes().Any(n=>n>=0)))_ = Dispatcher.BeginInvoke(Step);
        }
    }
    async Task<Report?> Probe(int i,Wire w){
        if(i>0)await Task.Delay(i*265);
        if(i==2){
            if(tg==null)return new Report(new(-1,Ui.L("выкл.","off")),new(-1,Ui.L("выкл.","off")),"DC2","DC4");
            return await tg.Measure();
        }
        if(!running||VpnHold||shutting||pending)return null;
        if(i==0){
            if(DateTime.UtcNow<discordBackoff)return null;
            if(DateTime.UtcNow>=nextDiscordPage)return await FullDownload(w,cards[0].Rule.Effective,false);
        }
        if(i==1&&w.Video!=null&&cards[i].Rule.Mode==0)w=w with{MediaCandidate=mediaChoice.Selected??MediaChoice.Bootstrap};
        return await Probes.Matched(i,w,cards[i].Rule.Effective,false);
    }
    async Task InspectApp(){
        string log=Path.Combine(folder,"verify.log");
        File.WriteAllText(log,"");
        for(int i=0;i<15;i++){
            await Task.Delay(1500);
            if(!busy && checkedAt!=default){
                if(i>=1 && cards[2].Last!=null && cards.All(c=>c.Last!=null || c.Rule.Effective<0))break;
                Request();
            }
        }
        // Observe an idle interval so asynchronous scouting does not race the language test.
        timer.Stop();
        for(int i=0;i<80&&(busy||scouting);i++)await Task.Delay(150);
        await Snapshot();
        if(preview && ready && running){
            var before=Modes();
            var pid=engine.Pid;
            Events.Children.Clear();
            ToggleLocale(this,new RoutedEventArgs());
            for(int wait=0;wait<55 && busy;wait++)await Task.Delay(200);
            await Snapshot();
            File.AppendAllText(log,$"Language switched, same profiles {before.SequenceEqual(Modes())}, same pid {pid==engine.Pid}"+Environment.NewLine);
        }
        File.AppendAllText(log,"Before exit: "+engine.Pid+Environment.NewLine);
        Quit();
    }
    async Task Snapshot(){
        await Task.Delay(250);
        UpdateLayout();
        void Capture(string prefix){
            var content=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen()){
                dc.DrawRectangle(Background,null,new Rect(0,0,ActualWidth,ActualHeight));

                dc.DrawRectangle(new VisualBrush(content),null,new Rect(0,0,content.ActualWidth,content.ActualHeight));
            }
            bitmap.Render(visual);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(folder,prefix+(Ui.En?"-en.png":"-ru.png"))))enc.Save(file);
        }
        Capture("preview");
        // Offline UI fixture only. No network or installation is available in preview.
        using(var example=new UpdateSession(_=>Task.FromResult(new ReleaseAsset(
            new Version(ReleaseFeed.Current.Major,ReleaseFeed.Current.Minor,ReleaseFeed.Current.Build+1),
            ReleaseFeed.Name,"",0)),(_,_,_)=>throw new InvalidOperationException())){
            await example.Click();
            PaintUpdates(example);UpdateLayout();Capture("update-preview");
            PaintUpdates();UpdateLayout();
        }
        Details(this,new RoutedEventArgs());
        await Task.Delay(500);
        var ic=(FrameworkElement)inspector!.Content;
        var snap=new RenderTargetBitmap((int)ic.ActualWidth+48,(int)ic.ActualHeight+34,96,96,PixelFormats.Pbgra32);
        var layer=new DrawingVisual();
        using(var dc=layer.RenderOpen()){
            dc.DrawRectangle(Background,null,new Rect(0,0,snap.PixelWidth,snap.PixelHeight));
            dc.DrawRectangle(new VisualBrush(ic),null,new Rect(24,18,ic.ActualWidth,ic.ActualHeight));
        }
        snap.Render(layer);var encoding=new PngBitmapEncoder();encoding.Frames.Add(BitmapFrame.Create(snap));
        using(var file=File.Create(Path.Combine(folder,Ui.En?"ranking-en.png":"ranking-ru.png")))encoding.Save(file);
        inspector.Close();
        var settings=BuildPreferences();settings.Show();await Task.Delay(300);settings.UpdateLayout();
        var wc=(FrameworkElement)settings.Content;
        var bm=new RenderTargetBitmap((int)wc.ActualWidth,(int)wc.ActualHeight,96,96,PixelFormats.Pbgra32);
        var bg=new DrawingVisual();
        using(var gfx=bg.RenderOpen()){
            var rect=new Rect(0,0,wc.ActualWidth,wc.ActualHeight);
            gfx.DrawRectangle(settings.Background,null,rect);
            gfx.DrawRectangle(new VisualBrush(wc),null,rect);
        }
        bm.Render(bg);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bm));
        using(var file=File.Create(Path.Combine(folder,Ui.En?"settings-en.png":"settings-ru.png")))encoder.Save(file);
        settings.Close();
    }
}
