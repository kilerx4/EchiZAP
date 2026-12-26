using System;
using System.IO;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace EchiZAP;

internal sealed record Options(bool Tray=true,bool Notify=true,bool Quiet=false,bool Logging=true,bool Community=false,bool AutoCheck=true,bool ProtectedDns=true,bool YandexDiscovery=false){
    internal static string Home=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP");
    static string FileName=>Path.Combine(Home,"settings.json");
    internal static Options Read(){
        try{return JsonSerializer.Deserialize<Options>(File.ReadAllText(FileName))??new();}
        catch{return new();}
    }
    internal void Save(){
        Directory.CreateDirectory(Home);
        File.WriteAllText(FileName+".tmp",JsonSerializer.Serialize(this));
        File.Move(FileName+".tmp",FileName,true);
    }
}
internal static class Startup {
    static string Sid=>WindowsIdentity.GetCurrent().User!.Value;
    static string Name=>"EchiZAP-"+Sid;
    static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"EchiZAP");
    static string Exe=>Path.Combine(Root,"Startup",Sid,"EchiZAP.exe");
    static string Source=>Path.Combine(Path.GetDirectoryName(Exe)!,"portable.txt");
    internal static bool ProtectedCopy=>string.Equals(Environment.ProcessPath,Exe,StringComparison.OrdinalIgnoreCase);
    static dynamic Connect(){
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        service.Connect();return service;
    }
    static dynamic? Existing(dynamic folder,string name){
        try{return folder.GetTask(name);}
        catch(COMException e)when((uint)e.HResult is 0x80070002 or 0x80070003){return null;}
        catch(FileNotFoundException){return null;}
    }
    internal static bool Enabled(){
        dynamic service=Connect();dynamic folder=service.GetFolder("\\");
        dynamic? t=Existing(folder,Name);
        if(t==null)return false;
        Validate(t,Exe);
        return (bool)t.Enabled;
    }
    static void Validate(dynamic task,string expected){
        dynamic def=task.Definition;
        if(def.Actions.Count!=1 || !string.Equals((string)def.Actions.Item(1).Path,expected,StringComparison.OrdinalIgnoreCase)
            || (string)def.Actions.Item(1).Arguments!="--startup")throw new IOException(Ui.L("Имя задачи уже занято","Scheduled task name already in use"));
    }
    static string Hash(string file){using var input=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(input));}
    static void Install(){
        foreach(var path in new[]{Root,Path.Combine(Root,"Startup"),Path.GetDirectoryName(Exe)!}){
            Directory.CreateDirectory(path);
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Unexpected link");
        }
        var source=Environment.ProcessPath!;
        if(ProtectedCopy)return;
        if(File.Exists(Exe)){
            var installed=System.Diagnostics.FileVersionInfo.GetVersionInfo(Exe);
            if(new Version(installed.FileMajorPart,installed.FileMinorPart,installed.FileBuildPart)>ReleaseFeed.Current)
                throw new IOException("Newer startup version installed");
        }
        // Remember the original only in the protected per-user startup directory.
        if(!File.Exists(Source)||File.ReadAllText(Source)!=source){
            var receipt=Source+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(receipt,source);
            File.Move(receipt,Source,true);
        }
        if(File.Exists(Exe)&&Hash(Exe)==Hash(source))return;
        var tmp=Exe+"."+Guid.NewGuid().ToString("N");File.Copy(source,tmp);
        if(Hash(tmp)!=Hash(source))throw new IOException("Copy verification failed");
        File.Move(tmp,Exe,true);
    }
    internal static void SyncPortable(string priorHash){
        if(!ProtectedCopy||!File.Exists(Source)||!Enabled())return;
        var original=File.ReadAllText(Source);
        if(!Path.IsPathFullyQualified(original)||original.StartsWith(@"\\")||
            !Path.GetFileName(original).Equals("EchiZAP.exe",StringComparison.OrdinalIgnoreCase)||
            original.Equals(Exe,StringComparison.OrdinalIgnoreCase)||!File.Exists(original))return;
        UpdateInstaller.SyncCopy(Exe,original,priorHash);
    }
    static void Register(dynamic service,dynamic folder,string name,string path,bool test){
        dynamic d=service.NewTask(0);
        d.RegistrationInfo.Description="EchiZAP · Windows logon";
        d.Principal.UserId=Sid;d.Principal.LogonType=3;d.Principal.RunLevel=1;
        d.Settings.ExecutionTimeLimit="PT0S";d.Settings.MultipleInstances=2;
        d.Settings.DisallowStartIfOnBatteries=false;d.Settings.StopIfGoingOnBatteries=false;
        d.Settings.Enabled=!test;
        dynamic trigger=d.Triggers.Create(9);trigger.UserId=Sid;trigger.Enabled=!test;
        dynamic action=d.Actions.Create(0);action.Path=path;action.Arguments="--startup";
        action.WorkingDirectory=Path.GetDirectoryName(path)!;
        folder.RegisterTaskDefinition(name,d,test?10:6,Sid,null,3);
    }
    internal static void Set(bool enable){
        dynamic svc=Connect();dynamic folder=svc.GetFolder("\\");
        dynamic? old=Existing(folder,Name);
        if(old!=null)Validate(old,Exe);
        if(!enable){if(old!=null)folder.DeleteTask(Name,0);return;}
        Install();Register(svc,folder,Name,Exe,false);
        if(!Enabled())throw new IOException("Task not enabled");
    }
    internal static void Test(){
        Directory.CreateDirectory(Options.Home);
        string file=Path.Combine(Options.Home,"startup-test.log");
        string key="EchiZAP-Test-"+Guid.NewGuid().ToString("N");
        File.WriteAllText(file,"");
        try{
            dynamic svc=Connect();dynamic folder=svc.GetFolder("\\");
            bool before=Enabled();
            try{
                Register(svc,folder,key,Exe,true);
                dynamic t=folder.GetTask(key);Validate(t,Exe);
                if(t.Enabled || t.Definition.Triggers.Item(1).Enabled || t.Definition.Principal.RunLevel!=1 || t.Definition.Triggers.Item(1).Type!=9)throw new IOException("Task flags");
                File.AppendAllText(file,"OK disabled logon task, executable, arguments, run level\n");
            }finally{if(Existing(folder,key)!=null)folder.DeleteTask(key,0);}
            if(Existing(folder,key)!=null||before!=Enabled())throw new IOException("Task cleanup");
            File.AppendAllText(file,"OK test removed, original state preserved\nDONE\n");
        }catch(Exception e){File.AppendAllText(file,e.ToString());Environment.ExitCode=1;}
    }
}
