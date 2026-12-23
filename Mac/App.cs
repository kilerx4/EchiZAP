using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using static EchiZAP.Ui;
namespace EchiZAP;

public sealed class App:Application {
    internal static bool Smoke,Updating,Paused;
    public override void Initialize(){RequestedThemeVariant=ThemeVariant.Dark;Styles.Add(new FluentTheme());}
    public override void OnFrameworkInitializationCompleted(){
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)desktop.MainWindow=new Dashboard();
        base.OnFrameworkInitializationCompleted();
    }
}
internal sealed partial class Dashboard:Window {
    readonly Settings prefs=App.Smoke?new():Settings.Read();
    readonly Controller control;
    readonly UpdateSession updates=new();
    Button updateButton=null!,cancelUpdate=null!;
    TextBlock updateHint=null!;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly SupportLog log=SupportLog.Current;
    readonly TextBlock[] times=new TextBlock[3],notes=new TextBlock[3];
    readonly Button[] launch=new Button[3];
    TextBlock status=null!,pool=null!,notice=null!;
    Button toggle=null!,check=null!,refreshPool=null!;
    long next;
    static IBrush B(string s)=>Brush.Parse(s);
    static TextBlock Text(string text,int size=13,string color="#C8BFD8")=>new(){
        Text=text,FontSize=size,Foreground=B(color),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    static StackPanel Row()=>new(){Orientation=Orientation.Horizontal,Spacing=10,VerticalAlignment=VerticalAlignment.Center};
    static Button Button(string label,Action action,bool bright=false){
        var b=new Button{Content=label,Padding=new Thickness(15,9),CornerRadius=new CornerRadius(10),
            VerticalAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center,
            Background=B(bright?"#D6BCFF":"#383045"),Foreground=B(bright?"#20182F":"#F9F4FF")};
        b.Click+=(_,_)=>action();return b;
    }
    static Grid Pair(Control left,Control right){
        var g=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        Grid.SetColumn(right,1);g.Children.Add(left);g.Children.Add(right);return g;
    }
    static Border Card(Control c)=>new(){Child=c,CornerRadius=new CornerRadius(18),Padding=new Thickness(18,14),
        Background=B("#211E2B"),BorderBrush=B("#393247"),BorderThickness=new Thickness(1)};
    readonly Bitmap portrait;
    public Dashboard(){
        Title="EchiZAP";Width=810;Height=735;MinWidth=720;MinHeight=530;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=B("#13111B");
        using var img=typeof(App).Assembly.GetManifestResourceStream("Portrait.png")!;
        portrait=new Bitmap(img);En=prefs.English;
        if(!App.Smoke&&AvatarPhoto.Saved(Options.Home) is {} saved){
            avatar=saved;custom=Decode(saved);
        }
        control=new Controller(prefs);
        Build();
        if(App.Updating){
            if(!UpdateHandoff.Accept())Environment.Exit(1);
            control.Running=!UpdateHandoff.Paused;
            Paint();
        }
        updates.Configure(prefs.AutoCheck);
        updates.Changed+=PaintUpdates;
        updates.Message+=msg=>notice.Text=msg;
        updates.Restart+=Close;
        Closing+=(_,e)=>{if(updates.Installing&&updates.State!=UpdateState.Restarting)e.Cancel=true;};
        Closed+=(_,_)=>{App.Paused=!control.Running;updates.Dispose();timer.Stop();control.Dispose();log.Stop();custom?.Dispose();portrait.Dispose();};
        Opened+=async (_,_)=>{
            if(App.Smoke){
                await Task.Delay(350);
                foreach(bool en in new[]{true,false}){
                    En=en;Build();await Task.Delay(200);
                    using(var sample=typeof(App).Assembly.GetManifestResourceStream("Portrait.png")!){
                        var photo=AvatarPhoto.Read(sample);
                        avatar=photo.Crop(new AvatarFrame(photo));
                        Bitmap? preview=null;
                        var editor=PhotoDialog(next=>{preview?.Dispose();preview=next;});
                        editor.Show(this);await Task.Delay(150);
                        if(editor.Bounds.Width<350||editor.Bounds.Height<350)throw new InvalidOperationException("Avatar layout");
                        using var image=new RenderTargetBitmap(new PixelSize((int)editor.Bounds.Width,(int)editor.Bounds.Height));
                        image.Render((Control)editor.Content!);image.Save(Path.Combine(Path.GetTempPath(),en?"echizap-avatar-en.png":"echizap-avatar-ru.png"));
                        editor.Close();preview?.Dispose();avatar=null;
                    }
                    using var bmp=new RenderTargetBitmap(new PixelSize((int)Bounds.Width,(int)Bounds.Height));
                    bmp.Render((Control)Content!);bmp.Save(Path.Combine(Path.GetTempPath(),en?"echizap-en.png":"echizap-ru.png"));
                }
                Console.WriteLine("OK UI");Close();return;
            }
            if(!OperatingSystem.IsWindows())Directory.CreateDirectory(Options.Home,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            log.On(prefs.Logging);log.Add(ActionKind.Start);
            timer.Tick+=(_,_)=>{updates.Tick();Paint();if(Environment.TickCount64>=next&&!control.Busy&&control.Running)_=Check();};
            timer.Start();if(control.Running)await Check();
        };
    }
    void Build(){
        var body=new StackPanel{Spacing=12,Margin=new Thickness(24,22)};
        Content=new ScrollViewer{Content=body};
        var brand=Row();
        var gradient=new LinearGradientBrush{StartPoint=RelativePoint.TopLeft,EndPoint=RelativePoint.BottomRight,
            GradientStops={new GradientStop(Color.Parse("#FAC6DC"),0),new GradientStop(Color.Parse("#AC8CFF"),.55),new GradientStop(Color.Parse("#ACF7D8"),1)}};
        var avatarButton=Button("",()=>_=EditPhoto());
        avatarButton.BorderThickness=new Thickness(0);avatarButton.Padding=new Thickness(3);avatarButton.Width=avatarButton.Height=72;
        avatarButton.Background=gradient;avatarButton.CornerRadius=new CornerRadius(36);
        avatarButton.Cursor=new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        avatarButton.Content=avatarFace=new Border{Width=66,Height=66,CornerRadius=new CornerRadius(33),Background=CurrentPhoto()};
        var label=L("Изменить фото","Change photo");
        ToolTip.SetTip(avatarButton,label);
        Avalonia.Automation.AutomationProperties.SetName(avatarButton,label);
        brand.Children.Add(avatarButton);
        var title=Text("EchiZAP",28);title.FontWeight=FontWeight.Bold;title.Foreground=gradient;
        brand.Children.Add(new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={title,Text("macOS   /   "+SupportLog.Version+"     •     avgrain")}});
        var tools=Row();
        tools.Children.Add(Button(En?"RU":"EN",()=>{En=prefs.English=!En;Save();Build();}));
        tools.Children.Add(Button(L("Сохранить логи","Save logs"),()=>_=Export()));
        tools.Children.Add(toggle=Button("",()=>{control.Running=!control.Running;control.Reset();
            log.Add(control.Running?ActionKind.Resume:ActionKind.Pause);next=0;Paint();if(control.Running)_=Check();},true));
        body.Children.Add(Pair(brand,tools));
        status=Text("",17,"#F5F0FF");
        body.Children.Add(Pair(status,check=Button(L("Проверить","Check now"),()=>_=Check())));
        for(int i=0;i<3;i++){
            int id=i;
            var col=new StackPanel{Spacing=5};
            var top=Row();top.Children.Add(Text(new[]{"Discord","YouTube","Telegram"}[i],19,"#FFF9FF"));
            top.Children.Add(times[i]=Text("",14));col.Children.Add(top);
            col.Children.Add(notes[i]=Text(""));
            var actions=Row();
            if(i<2){
                var mode=new ComboBox{ItemsSource=new[]{L("Авто","Auto"),L("Прямой","Direct"),"Split 1","Split 5","SNI","Multi 2","Multi 3","SNI ½","SNI 3","Delay 1","Delay 2"},
                    SelectedIndex=prefs.Modes[i]+1,Width=116,VerticalAlignment=VerticalAlignment.Center};
                mode.SelectionChanged+=(_,_)=>{
                    if(mode.SelectedIndex<0)return;
                    prefs.Modes[id]=mode.SelectedIndex-1;Save();control.Configure();next=0;
                    log.Add(ActionKind.Mode,(Area)(id+1),mode.SelectedIndex==0?Outcome.Auto:Outcome.Manual,mode.SelectedIndex);
                };
                actions.Children.Add(mode);
            }
            launch[i]=Button(i==2?L("Подключить","Connect"):L("Открыть","Open"),()=>_=Launch(id),true);
            launch[i].Width=125;actions.Children.Add(launch[i]);
            body.Children.Add(Card(Pair(col,actions)));
        }
        body.Children.Add(Text(L("Сначала полностью закройте Discord (⌘Q). Голосовой UDP идёт напрямую. Для YouTube нужен Chrome, Brave, Edge или Chromium. Оставьте EchiZAP открытым.",
            "Quit Discord first (⌘Q). Voice UDP stays direct. YouTube needs Chrome, Brave, Edge or Chromium. Keep EchiZAP open.")));
        var options=new StackPanel{Spacing=4};
        void Option(string text,bool value,Action<bool> apply){
            var box=new CheckBox{Content=text,IsChecked=value};
            box.Click+=(_,_)=>{apply(box.IsChecked==true);Save();control.Configure();Paint();};options.Children.Add(box);
        }
        Option(L("Проверять GitHub при запуске и каждые 6 часов","Check GitHub at startup and every 6 hours"),prefs.AutoCheck,v=>{prefs.AutoCheck=v;updates.Configure(v);});
        updateButton=Button("",()=>_=updates.Click());
        updateHint=Text("",13,"#D6BCFF");
        var updateActions=Row();
        updateActions.Children.Add(updateButton);
        updateActions.Children.Add(cancelUpdate=Button(L("Отмена","Cancel"),updates.Cancel));
        options.Children.Add(Pair(updateHint,updateActions));
        Option(L("Записывать диагностику за 24 часа","Keep diagnostics for 24 hours"),prefs.Logging,v=>{prefs.Logging=v;log.On(v);});
        Option(L("Резерв Telegram из @ProxyMTProto · сторонние прокси видят ваш IP","Telegram fallback via @ProxyMTProto · third-party proxies see your IP"),prefs.Community,v=>prefs.Community=v);
        refreshPool=Button(L("Обновить резерв","Refresh fallback"),()=>_=RefreshPool());
        options.Children.Add(Pair(pool=Text(""),refreshPool));body.Children.Add(Card(options));
        body.Children.Add(notice=Text(L("Логи остаются на устройстве. ZIP можно отправить avgrain вручную.","Logs stay on this Mac. You can send the ZIP to avgrain manually."),13,"#D6BCFF"));
        PaintUpdates();Paint();
    }
    void PaintUpdates(){
        cancelUpdate.IsVisible=updates.CanCancel;
        updateButton.Content=updates.Label;
        updateButton.IsEnabled=!updates.Busy;
        updateButton.Background=B(updates.Available?"#B1EBD3":"#383045");
        updateButton.Foreground=B(updates.Available?"#172922":"#F9F4FF");
        updateHint.Text=updates.Detail;
        updateHint.Foreground=B(updates.State==UpdateState.Error?"#FFAEBA":"#D6BCFF");
    }
    void Save(){try{prefs.Save();}catch{notice.Text=L("Ошибка сохранения настроек","Could not save settings");}}
    void Paint(){
        bool on=control.Running;
        toggle.Content=on?L("Остановить","Stop"):L("Запустить","Start");
        check.IsEnabled=on&&!control.Busy;
        status.Text=!on?L("Остановлено","Stopped"):control.Busy?L("Проверяем соединения…","Checking connections…"):
            control.Web==null?L("Ожидание сети","Waiting for network"):L("Проверки пройдены","Checks passed")+"   "+control.Reports.Count(x=>x?.Ok==true)+" / 3";
        for(int i=0;i<3;i++){
            var r=control.Reports[i];bool tg=i==2;
            launch[i].IsEnabled=on&&(tg?control.Tg!=null:control.Web!=null);
            times[i].Foreground=B(r==null?"#BEB4DA":r.Ok?"#A9EFCD":"#FFAEBA");
            times[i].Text=r==null?"—":r.Ok?r.Ms+L(" мс"," ms"):L("Нет ответа","No reply");
            string extra=tg?control.Tg?.Used??"":control.Web==null?"":"#"+(control.Web.Plans[i]+1);
            notes[i].Text=tg&&control.TelegramError?L("Порт недоступен","Port unavailable"):(r?.Detail??"")+"   "+extra;
        }
        var p=control.Tg?.Pool;
        pool.IsVisible=refreshPool.IsVisible=p!=null;
        refreshPool.IsEnabled=p!=null&&!p.Checking;
        if(p!=null)pool.Text=(p.Checking?L("Проверка…","Checking…"):p.FeedError?L("Лента недоступна","Feed unavailable"):
            L("В ленте ","In feed ")+p.Found)+"   ·   "+L("Работают ","Working ")+p.Working+" / "+p.Saved;
    }
    async Task RefreshPool(){
        if(control.Tg?.Pool is not {} p||p.Checking)return;
        refreshPool.IsEnabled=false;
        try{await Task.Run(()=>p.Refresh(true));}
        catch{notice.Text=L("Не удалось обновить резерв","Fallback refresh failed");}
        finally{Paint();}
    }
    async Task Check(){
        if(control.Busy||!control.Running)return;
        try{var work=control.Check();Paint();await work;}
        catch(Exception e){log.Add(ActionKind.Fault,state:SupportLog.Error(e));notice.Text=L("Проверьте сеть и доступность порта 17843.","Check the network and port 17843.");}
        finally{next=Environment.TickCount64+30000;Paint();}
    }
    async Task Launch(int i){
        try{
            if(i==2)MacOS.Telegram(control.Tg!.Link);else await MacOS.Launch(i,control.Web!.PacUrl(i));
            notice.Text=i==2?L("Подтвердите локальный прокси в Telegram.","Confirm the local proxy in Telegram."):L("Приложение запущено. Проверьте соединение.","App launched. Check the connection.");
        }catch{notice.Text=L("Приложение не найдено или не открылось.","Application missing or failed to open.");}
    }
    async Task Export(){
        try{
            var dest=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if(string.IsNullOrEmpty(dest))throw new IOException();
            var file=await Task.Run(()=>log.Export(dest));
            notice.Text=L("На рабочем столе. Отправьте avgrain файл ","On your desktop. Send avgrain the file ")+Path.GetFileName(file);
        }catch{notice.Text=L("Нет доступа к рабочему столу","Cannot save to desktop");}
    }
}
