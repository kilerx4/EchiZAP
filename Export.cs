using System;
using System.IO;
using System.Windows;
using System.Threading.Tasks;
using static EchiZAP.Ui;
namespace EchiZAP;
public partial class Shell{
    static SupportLog Log=>SupportLog.Current;
    bool saving;
    void LogSettings()=>Log.Add(ActionKind.Settings,a:prefs.Quiet?1:0,b:prefs.Notify?1:0,c:prefs.Tray?1:0,d:Engine.NameKind,e:prefs.ProtectedDns?1:0);
    async void ExportLogs(object sender,RoutedEventArgs args){
        if(saving||preview)return;
        saving=true;SaveLogs.IsEnabled=false;
        try{
            var dest=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolderOption.Create);
            if(string.IsNullOrWhiteSpace(dest))throw new IOException();
            var file=await Task.Run(()=>Log.Export(dest));
            var msg=L("Архив на рабочем столе","Saved to desktop")+"\n"+Path.GetFileName(file)+"\n\n"+
                L("Пришлите этот ZIP владельцу avgrain и коротко опишите проблему. Внутри только сводка и события за 24 часа. Автоматической отправки нет.",
                "Send this ZIP to avgrain with a short description of the problem. It contains a summary and up to 24 hours of events. Nothing is sent automatically.");
            MessageBox.Show(msg,"EchiZAP",MessageBoxButton.OK,MessageBoxImage.Information);
        }catch{
            MessageBox.Show(L("Не удалось сохранить ZIP. Проверьте свободное место и доступ к рабочему столу.","Could not save ZIP. Check available disk space and desktop access."),"EchiZAP",MessageBoxButton.OK,MessageBoxImage.Warning);
        }finally{saving=false;SaveLogs.IsEnabled=true;}
    }
}
