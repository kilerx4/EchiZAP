using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

// Passive copies of Discord discovery only. No driver installation or packet injection.
internal sealed class VoiceTrace : IDisposable {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    delegate IntPtr Open(string filter,int layer,short priority,ulong flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate bool Receive(IntPtr handle,[Out]byte[] packet,uint length,out uint size,[Out]byte[] addr);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate bool Close(IntPtr handle);
    readonly object gate=new();
    IntPtr handle;
    Close? close;
    readonly long until=Environment.TickCount64+7000;
    internal bool Expired=>Environment.TickCount64>=until;
    int sent,marked,replies;
    internal (int Sent,int Marked,int Replies) Counts=>(Volatile.Read(ref sent),Volatile.Read(ref marked),Volatile.Read(ref replies));
    internal VoiceTrace(IPAddress ip,int port,int adapter,string directory){
        if(adapter<=0||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
            !(port is >=19294 and <=19344 or >=50000 and <=50100))throw new ArgumentException();
        string filter=$"ifIdx=={adapter} and !loopback and udp and remoteAddr=={ip} and remotePort=={port} and udp.PayloadLength==74 and ((outbound and udp.Payload32[0]==0x00010046) or (inbound and udp.Payload32[0]==0x00020046))";
        var dll=NativeLibrary.Load(Path.Combine(directory,"WinDivert.dll"));
        try{
            T Fn<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(dll,name));
            close=Fn<Close>("WinDivertClose");
            var receive=Fn<Receive>("WinDivertRecv");
            var h=Fn<Open>("WinDivertOpen")(filter,0,1100,1|4|16);
            if(h==IntPtr.Zero||h==new IntPtr(-1))throw new IOException("Passive UDP monitor unavailable");
            handle=h;
            _=Task.Run(()=>{
                var packet=new byte[256];var addr=new byte[80];
                try{
                    while(Volatile.Read(ref handle)==h&&receive(h,packet,256,out _,addr)){
                        Array.Clear(packet);
                        if((addr[10]&2)==0)Interlocked.Increment(ref replies);
                        else{
                            Interlocked.Increment(ref sent);
                            if((addr[10]&8)!=0)Interlocked.Increment(ref marked);
                        }
                    }
                }finally{lock(gate){Dispose();NativeLibrary.Free(dll);}}
            });
        }catch{NativeLibrary.Free(dll);throw;}
    }
    public void Dispose(){
        lock(gate){
            var h=Interlocked.Exchange(ref handle,IntPtr.Zero);
            if(h!=IntPtr.Zero)close!(h);
        }
    }
}
