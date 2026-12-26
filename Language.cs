using System;
using System.IO;
using System.Windows;
using System.Linq;
using System.Threading.Tasks;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
namespace EchiZAP;

internal static class Ui {
    internal static bool En;
    static string Pref=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP","language.txt");
    internal static string L(string ru,string en)=>En?en:ru;
    internal static void Load(string[] args){
        try{En=File.Exists(Pref)?File.ReadAllText(Pref)=="en":System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName!="ru";}catch{}
        if(args.Contains("--en"))En=true;
        if(args.Contains("--ru")||args.Contains("--test"))En=false;
    }
    internal static void Save()=>File.WriteAllText(Pref,En?"en":"ru");
    internal static string TranslateLog(string line){
        foreach(var (ru,en) in new[]{("выше рейтинг","higher ranking"),("резерв","backup"),("новые соединения","new connections"),(" медиа"," media"),("основной узел","main host"),("напрямую","direct"),("Голос","Voice"),("для следующего подключения. Текущий звонок сохранён.","on next connection. The current call is preserved.")})
            line=En?line.Replace(ru,en):line.Replace(en,ru);
        return line;
    }
}
// Do not restart the engine between quick VPN reconnects.
internal sealed class TunnelPause {
    internal bool Held{get;private set;}
    long? directSince;
    internal bool Update(bool tunnel,bool known,long now){
        bool was=Held;
        if(tunnel){Held=true;directSince=null;}
        else if(!known)directSince=null;
        else if(Held&&now-(directSince??=now)>=8000){Held=false;directSince=null;}
        return Held!=was;
    }
}
internal static class VpnRoutes {
    [DllImport("iphlpapi.dll")]static extern uint GetBestInterface(uint address,out uint index);
    internal static string Describe(int tunnels,int direct,int other,string name){
        if(tunnels>0&&direct+other>0)return Ui.L("VPN частично","VPN split")+" · "+name;
        if(tunnels>0)return Ui.L("VPN включён","VPN on")+" · "+name;
        if(other>0||direct==0)return Ui.L("VPN не определён","VPN unknown");
        return Ui.L("Без VPN по маршрутам IPv4","No VPN on checked IPv4 routes");
    }
    internal static string Read()=>Inspect().Text;
    internal static (string Text,bool Tunnel,bool Known) Inspect(){
        try{
            var adapters=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4)).ToArray();
            int tunnel=0,direct=0,other=0;string name="";
            foreach(string address in new[]{"1.1.1.1","9.9.9.9","162.159.135.232","162.159.136.234","149.154.167.220","149.154.167.51","149.154.167.91"}){
                if(GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(address).GetAddressBytes()),out uint ix)!=0){other++;continue;}
                var n=adapters.FirstOrDefault(x=>x.GetIPProperties().GetIPv4Properties()?.Index==ix);
                if(n==null){other++;continue;}
                if(n.NetworkInterfaceType==NetworkInterfaceType.Tunnel || Regex.IsMatch(n.Name+" "+n.Description,@"happ|xray|wintun|wireguard|vpn|tap-windows|tailscale|tun2socks|amnezia|sing-box|zerotier",RegexOptions.IgnoreCase)){
                    tunnel++;name=n.Name.Contains("happ",StringComparison.OrdinalIgnoreCase)?"Happ":n.Name;
                }else if(n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)direct++;
                else other++;
            }
            return (Describe(tunnel,direct,other,name),tunnel>0,other==0&&direct+tunnel>0);
        }catch{return (Describe(0,0,1,""),false,false);}
    }
}
public partial class Shell {
    bool localizing;
    string vpnStatus="";
    DateTime nextVpn;
    readonly TunnelPause tunnelPause=new();
    bool VpnHold=>tunnelPause.Held;
    void ReadVpn(){
        if(DateTime.Now<nextVpn||shutting)return;
        nextVpn=DateTime.Now.AddSeconds(2);
        var route=VpnRoutes.Inspect();
        if(route.Text!=vpnStatus&&!preview)Log.Add(ActionKind.Vpn,Area.App,
            route.Tunnel?(route.Text.StartsWith(Ui.L("VPN частично","VPN split"))?Outcome.Split:Outcome.Tunnel):
            route.Known?Outcome.Direct:Outcome.Unknown);
        vpnStatus=route.Text;
        if(!preview&&tunnelPause.Update(route.Tunnel,route.Known,Environment.TickCount64)){
            generation++;CancelDownloads();pending=true;refreshRequested=false;ResetVoicePolicy();
            checkedAt=next=nextRace=nextVideo=default;
            foreach(var c in cards)c.Clear();
            if(VpnHold){
                ResetVideo();launchLife?.Cancel();StopTrace();engine.Stop();StopTelegram();
                raceText=Ui.L("Проверки приостановлены","Checks paused");
                Event(Ui.L("Маршрут VPN. Zapret2 и локальный прокси Telegram на паузе.","VPN route detected. Zapret2 and the local Telegram relay are paused."));
            }else{
                Event(Ui.L("VPN отключён. Возобновляем работу.","VPN disconnected. Resuming."));
            }
        }
        Paint();
    }
    void ToggleLocale(object sender,RoutedEventArgs e){
        Ui.En=!Ui.En;
        if(!preview)try{Ui.Save();}catch{Event(Ui.L("Ошибка записи языка","Could not save language"));}
        bool show=inspector?.IsVisible==true;
        inspector?.Close();
        Localize();
        if(show)Details(sender,e);
        nextVpn=default;ReadVpn();UpdateRates();voice.Read();Paint();
    }
    void Localize(){
        localizing=true;
        try{
            PaintUpdates();
            AvatarButton.ToolTip=Ui.L("Изменить фото","Change photo");
            System.Windows.Automation.AutomationProperties.SetName(AvatarButton,AvatarButton.ToolTip.ToString());
            PrefsButton.ToolTip=Ui.L("Настройки","Settings");
            System.Windows.Automation.AutomationProperties.SetName(PrefsButton,PrefsButton.ToolTip.ToString());
            tray.ContextMenuStrip!.Items[3].Text=Ui.L("Настройки","Settings");
            Locale.Content=Ui.En?"RU":"EN";Locale.ToolTip=Ui.En?"Русский":"English";
            UiLabel0.Text=Ui.L("последняя проверка","last checked");
            UiLabel1.Text=Ui.L("Сервисы","Services");
            UiLabel2.Text=Ui.L("Время ответа за 18 проверок","Response time over 18 checks");
            UiLabel3.Text=Ui.L("События","Events");
            UiLabel4.Text=Ui.L("За этот сеанс","Current session");
            UiLabel5.Text=Ui.L("Закрытие окна сворачивает программу в трей","Closing this window minimizes to the system tray");
            OpenRank.Content=Ui.L("Рейтинг и история  →","Rankings and history  →");
            TgConnect.ToolTip=Ui.L("Проверьте адрес 127.0.0.1 и подтвердите прокси в Telegram","Check 127.0.0.1 and confirm the proxy in Telegram");
            var menu=tray.ContextMenuStrip!.Items;
            SaveLogs.Content=menu[6].Text=Ui.L("Сохранить логи","Save logs");
            SaveLogs.ToolTip=Ui.L("Создаёт ZIP на рабочем столе. Ничего не отправляется автоматически.","Creates a ZIP on the desktop. Nothing is sent automatically.");
            menu[0].Text=Ui.L("Открыть EchiZAP","Open EchiZAP");
            menu[1].Text=Ui.L("Проверить сейчас","Check now");
            menu[5].Text=Ui.L("Остановить и выйти","Stop and exit");
            foreach(var c in cards)c.Localize();
            raceText=Ui.L("Подготовка профилей","Preparing profiles");
        }finally{localizing=false;}
    }
}
