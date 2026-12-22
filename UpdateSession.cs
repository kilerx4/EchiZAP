using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using static EchiZAP.Ui;
namespace EchiZAP;

internal enum UpdateState { Idle, Checking, Current, Available, Downloading, Installing, Restarting, Error }

// UI-thread state. Scheduled work can fetch metadata only. Only a separate click
// on a version the user has seen may initiate an installation.
internal sealed class UpdateSession : IDisposable {
    readonly CancellationTokenSource life=new();
    readonly Func<CancellationToken,Task<ReleaseAsset>> latest;
    readonly Func<ReleaseAsset,IProgress<int>,CancellationToken,Task> install;
    readonly Func<long> clock;
    long next;
    bool enabled,manual;
    CancellationTokenSource? active;
    Version? notified;
    ReleaseAsset? offer;
    internal UpdateState State{get;private set;}
    internal event Action? Changed;
    internal event Action<string>? Message;
    internal event Action? Restart;
    internal bool Busy=>State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Installing or UpdateState.Restarting;
    internal bool Installing=>State is UpdateState.Downloading or UpdateState.Installing or UpdateState.Restarting;
    internal bool CanCancel=>State==UpdateState.Downloading&&active is {IsCancellationRequested:false};
    internal void Cancel(){if(CanCancel){active!.Cancel();Changed?.Invoke();}}
    internal bool Available=>State==UpdateState.Available;
    internal int Percent{get;private set;}
    internal DateTime? LastChecked{get;private set;}
    int failure;
    internal UpdateSession():this(ReleaseFeed.Latest,UpdateInstaller.Install){}
    internal UpdateSession(Func<CancellationToken,Task<ReleaseAsset>> fetch,
        Func<ReleaseAsset,IProgress<int>,CancellationToken,Task> apply,Func<long>? time=null){
        clock=time??(()=>Environment.TickCount64);
        latest=fetch;install=apply;
    }
    internal string Label=>State switch {
        UpdateState.Checking=>L("Проверяю…","Checking…"),
        UpdateState.Current=>L("Версия актуальна","Up to date"),
        UpdateState.Available=>L("Обновить до ","Update to ")+offer!.Version,
        UpdateState.Downloading=>L("Загрузка","Downloading")+(Percent==0?"…":"  "+Percent+"%"),
        UpdateState.Installing=>L("Установка…","Installing…"),
        UpdateState.Restarting=>L("Перезапуск…","Restarting…"),
        UpdateState.Error=>L("Проверить ещё раз","Check again"),
        _=>L("Проверить обновления","Check for updates")
    };
    internal string Detail=>State switch{
        UpdateState.Available=>L("Нажмите для загрузки и перезапуска. Активные соединения могут прерваться.",
            "Click to download and restart. Active connections may be interrupted."),
        UpdateState.Error=>failure switch{
            1=>L("Не удалось проверить файл релиза. Установка отменена.","Release verification failed. Installation cancelled."),
            2=>L("Нет доступа к папке приложения. Переместите его в доступную для записи папку.","The application folder must be writable."),
            3=>L("Не удалось запустить обновление. Проверьте свободное место и доступ к папке приложения.",
                "Could not install the update. Check free space and folder permissions."),
            _=>L("GitHub недоступен. Повторите проверку позже.","GitHub is unavailable. Try again later.")
        },
        UpdateState.Current=>L("Новых версий нет. Проверено в ","No newer version. Checked at ")+LastChecked?.ToString("HH:mm"),
        UpdateState.Downloading=>L("Скачиваю с GitHub и проверяю SHA-256.","Downloading from GitHub and checking SHA-256."),
        UpdateState.Installing or UpdateState.Restarting=>L("Сохраняю настройки и перезапускаю EchiZAP.","Keeping your settings and restarting EchiZAP."),
        _=>L("Проверить релизы EchiZAP на GitHub","Check EchiZAP releases on GitHub")
    };

    internal void Configure(bool auto){
        if(auto&&!enabled)next=clock()+10000;
        enabled=auto;
    }
    internal void Tick(){
        if(enabled&&!Busy&&clock()>=next&&!life.IsCancellationRequested)_=Check(false);
    }
    internal Task Click()=>Busy||life.IsCancellationRequested?Task.CompletedTask:Available?Apply(offer!):Check(true);
    void Set(UpdateState state){State=state;Changed?.Invoke();}
    void Fail(Exception ex,bool applying){
        if(life.IsCancellationRequested)return;
        failure=ex switch{InvalidDataException=>1,UnauthorizedAccessException=>2,
            System.Net.Http.HttpRequestException or OperationCanceledException=>0,_=>applying?3:0};
        SupportLog.Current.Add(ActionKind.Update,state:ex is InvalidDataException?Outcome.Unverified:SupportLog.Error(ex),a:applying?2:1);
        next=clock()+30*60*1000;
        if(!applying&&offer!=null){Set(UpdateState.Available);return;}
        offer=null;Set(UpdateState.Error);
        if(manual||applying)Message?.Invoke(Detail);
    }
    async Task Check(bool user){
        if(Busy||life.IsCancellationRequested)return;
        manual=user;Set(UpdateState.Checking);
        try{
            var result=await latest(life.Token);
            if(life.IsCancellationRequested)return;
            LastChecked=DateTime.Now;
            next=clock()+6*60*60*1000;
            offer=result.Version>ReleaseFeed.Current?result:null;
            Set(offer==null?UpdateState.Current:UpdateState.Available);
            SupportLog.Current.Add(ActionKind.Update,state:offer==null?Outcome.Ok:Outcome.Waiting,a:1);
            if(offer!=null&&(notified!=offer.Version||user)){
                notified=offer.Version;
                Message?.Invoke(L($"Доступна EchiZAP {offer.Version}. Обновление перезапустит приложение.",
                    $"EchiZAP {offer.Version} is available. Updating restarts the app."));
            }else if(user&&offer==null)Message?.Invoke(Detail);
        }catch(Exception e){Fail(e,false);}
    }
    async Task Apply(ReleaseAsset selected){
        using var task=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        active=task;
        Percent=0;Set(UpdateState.Downloading);
        var progress=new Progress<int>(pct=>{
            if(active!=task||State!=UpdateState.Downloading||task.IsCancellationRequested)return;
            Percent=Math.Clamp(pct,0,100);
            Set(pct>100?UpdateState.Installing:UpdateState.Downloading);
        });
        try{
            // A retracted or replaced release must be presented again before installing.
            var fresh=await latest(task.Token);
            if(fresh.Version!=selected.Version||fresh.Name!=selected.Name||fresh.Hash!=selected.Hash)
                throw new InvalidDataException();
            await install(fresh,progress,task.Token);
        }catch(OperationCanceledException)when(task.IsCancellationRequested){
            if(!life.IsCancellationRequested){Set(UpdateState.Available);Message?.Invoke(L("Загрузка отменена","Download cancelled"));}
            return;
        }catch(Exception ex){Fail(ex,true);return;}
        finally{active=null;}
        SupportLog.Current.Add(ActionKind.Update,a:2);
        Set(UpdateState.Restarting);Restart?.Invoke();
    }
    public void Dispose(){life.Cancel();life.Dispose();}
}
