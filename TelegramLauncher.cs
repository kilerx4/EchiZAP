using System;
using System.IO;
using Microsoft.Win32;

namespace EchiZAP;

internal static class TelegramLauncher
{
    // Match the native Telegram Desktop registration, never execute a command line from the registry.
    internal static string? Resolve()
    {
        using var reg=Registry.ClassesRoot.OpenSubKey(@"tg\shell\open\command");
        string command=(reg?.GetValue(null) as string??"").TrimStart();
        string path=command.StartsWith('"')?command.Split('"')[1]:command.Split(' ')[0];
        if(Path.IsPathFullyQualified(path)&&Path.GetFileName(path).Equals("Telegram.exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path))return path;
        string standard=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Telegram Desktop","Telegram.exe");
        return File.Exists(standard)?standard:null;
    }

    // Ask the desktop shell to open Telegram in the interactive user's session.
    // Never pass tg:// as a directory or start Telegram with the driver's elevation.
    internal static object Desktop()
    {
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
        dynamic windows=shell.Windows();
        object location=0,root=null!;
        int hwnd=0;
        dynamic desktop=windows.FindWindowSW(ref location,ref root,8,out hwnd,1);
        if(hwnd==0||desktop==null)throw new IOException();
        return desktop!.Document.Application;
    }

    internal static void Open(TelegramBridge proxy)
    {
        dynamic shell=Desktop();
        string? exe=Resolve();
        if(exe!=null)
        {
            shell.ShellExecute(exe,"-- \""+proxy.Link+"\"",Path.GetDirectoryName(exe)!,"open",1);
            return;
        }
        using var handler=Registry.ClassesRoot.OpenSubKey("tg");
        if(handler?.GetValue("URL Protocol")==null)throw new FileNotFoundException();
        shell.ShellExecute(proxy.Link,"","","open",1);
    }
}
