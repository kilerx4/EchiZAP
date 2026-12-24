using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EchiZAP;

// The driver UI is elevated. Never start a user-writable editor or its plugins
// under that token. Fail closed if UAC has no limited token for this user.
internal static class AntigravityLaunch {
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Antigravity");
    internal static readonly string App=Path.Combine(Root,"Antigravity.exe");
    internal static readonly string Backend=Path.Combine(Root,"resources","bin","language_server.exe");

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo {
        public int Size;
        public IntPtr Reserved,Desktop,Title;
        public int X,Y,Width,Height,Cols,Rows,Fill,Flags;
        public short Show,ReservedSize;
        public IntPtr ReservedBytes,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child {public IntPtr Process,Thread;public int Id,ThreadId;}
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int kind,out IntPtr value,int size,out int bytes);
    [DllImport("userenv.dll")]
    static extern bool CreateEnvironmentBlock(out IntPtr block,SafeAccessTokenHandle token,bool inherit);
    [DllImport("userenv.dll")]
    static extern bool DestroyEnvironmentBlock(IntPtr block);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcessWithTokenW(SafeAccessTokenHandle token,int flags,string app,StringBuilder cmd,
        int creation,IntPtr environment,string dir,ref StartupInfo startup,out Child result);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll")] static extern bool DuplicateTokenEx(SafeAccessTokenHandle source,uint access,IntPtr attributes,int level,int type,out SafeAccessTokenHandle copy);

    static SafeAccessTokenHandle Limited(){
        using var self=WindowsIdentity.GetCurrent();
        if(GetWindowThreadProcessId(GetShellWindow(),out var pid)==0)throw new UnauthorizedAccessException();
        using var shell=Process.GetProcessById(pid);
        if(shell.SessionId!=Session||!OpenProcessToken(shell.SafeHandle,0x000A,out var desktop))
            throw new UnauthorizedAccessException();
        // Use the interactive desktop's restricted user context only. A different
        // account (e.g. Run as another user) or elevated desktop is rejected below.
        using var source=desktop;
        const uint maximumAllowed=0x02000000;
        const int impersonationLevel=2,primaryToken=1;
        if(!DuplicateTokenEx(source,maximumAllowed,IntPtr.Zero,impersonationLevel,primaryToken,out var token))throw new UnauthorizedAccessException();
        try{
            using var user=new WindowsIdentity(token.DangerousGetHandle());
            if(user.User==null||user.User!=self.User||!GetTokenInformation(token,18,out var kind,4,out _)||
                kind.ToInt32()!=3||new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException();
            return token;
        }catch{token.Dispose();throw;}
    }

    static string EnvironmentFor(SafeAccessTokenHandle token,string? proxy){
        if(!CreateEnvironmentBlock(out var block,token,false))throw new IOException();
        var entries=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try{
            for(var p=block;Marshal.PtrToStringUni(p) is {Length:>0} item;p+=(item.Length+1)*2){
                int pos=item.IndexOf('=',1);
                if(pos>0)entries[item[..pos]]=item[(pos+1)..];
            }
        }finally{DestroyEnvironmentBlock(block);}
        if(proxy!=null){
            foreach(var name in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY"})entries[name]=proxy;
            entries["NO_PROXY"]="localhost,127.0.0.1,::1";
        }
        var data=new StringBuilder();
        foreach(var kv in entries)data.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        return data.Append('\0').ToString();
    }

    internal static Process Start(int port){
        string proxy="http://127.0.0.1:"+port;
        return StartLimited(App,"--proxy-server="+proxy+" --disable-quic",proxy);
    }
    internal static Process Discord(string app,IPAddress page,IPAddress gateway){
        if(!string.Equals(app,DiscordStart.FindClient(),StringComparison.OrdinalIgnoreCase))throw new IOException();
        return StartLimited(app,DiscordStart.Arguments(page,gateway),null);
    }
    internal static string Browser=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Yandex","YandexBrowser","Application","browser.exe");
    internal static bool BrowserOwner(int source,int listener){
        try{
            using var p=Process.GetProcessById(Owner(source,listener));
            return p.SessionId==Session&&Browser.Equals(p.MainModule?.FileName,StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    internal static Process YouTube(YouTubeRelay relay,string? video=null){
        var profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EchiZAP","YouTubeBrowser");
        string target=video==null?"--new-window https://www.youtube.com/":"--window-size=1920,1080 --app="+relay.PlayerUrl(video,Ui.L("ru","en")=="en");
        return StartLimited(Browser,$"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --disable-quic --proxy-pac-url=\"{relay.PacUrl}\" {target}",null);
    }
    static Process StartLimited(string app,string args,string? proxy){
        using var token=Limited();
        var cmd=new StringBuilder($"\"{app}\" {args}");
        var si=new StartupInfo{Size=Marshal.SizeOf<StartupInfo>()};
        var env=Marshal.StringToHGlobalUni(EnvironmentFor(token,proxy));
        try{
            if(!CreateProcessWithTokenW(token,0,app,cmd,0x400,env,Path.GetDirectoryName(app)!,ref si,out var child))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try{return Process.GetProcessById(child.Id);}
            finally{CloseHandle(child.Thread);CloseHandle(child.Process);}
        }finally{Marshal.FreeHGlobal(env);}
    }

    [DllImport("iphlpapi.dll")]
    static extern int GetExtendedTcpTable(IntPtr buf,ref int length,bool sort,int family,int type,int unused);
    internal static int Owner(int source,int listener){
        int n=0;
        GetExtendedTcpTable(IntPtr.Zero,ref n,false,2,5,0);
        if(n<=0||n>32*1024*1024)return 0;
        n+=65536;
        var b=Marshal.AllocHGlobal(n);
        try{
            if(GetExtendedTcpTable(b,ref n,false,2,5,0)!=0)return 0;
            int count=Marshal.ReadInt32(b);
            if(count>(n-4)/24)return 0;
            for(int i=0;i<count;i++){
                var row=b+4+24*i;
                int Port(int off)=>unchecked((ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row,off)));
                if(Marshal.ReadInt32(row)==5&&Port(8)==source&&Port(16)==listener&&
                    Marshal.ReadInt32(row,4)==0x0100007f&&Marshal.ReadInt32(row,12)==0x0100007f)
                    return Marshal.ReadInt32(row,20);
            }
        }finally{Marshal.FreeHGlobal(b);}
        return 0;
    }
    internal static bool AllowedPath(string? file)=>App.Equals(file,StringComparison.OrdinalIgnoreCase)||
        Backend.Equals(file,StringComparison.OrdinalIgnoreCase);
    internal static bool Owns(int source,int listener){
        try{
            using var p=Process.GetProcessById(Owner(source,listener));
            return p.SessionId==Session&&AllowedPath(p.MainModule?.FileName);
        }catch{return false;}
    }
    static int CurrentSession(){using var p=Process.GetCurrentProcess();return p.SessionId;}
    static readonly int Session=CurrentSession();
}
