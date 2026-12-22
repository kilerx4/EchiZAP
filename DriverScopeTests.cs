using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Buffers.Binary;

namespace EchiZAP;

// Offline packets only. Ask the same WinDivert build that ships with EchiZAP
// to evaluate winws2's complete, generated rule. Never send these packets.
internal static class DriverScopeTests {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    delegate bool Evaluate(string filter,byte[] packet,uint length,byte[] address);

    static bool Match(Evaluate eval,string filter,string ip,int remotePort,bool outgoing,bool udp,byte[]? payload=null){
        var remote=IPAddress.Parse(ip).GetAddressBytes();
        bool v6=remote.Length==16;
        var local=IPAddress.Parse(v6?"2001:db8::1":"192.168.3.5").GetAddressBytes();
        int header=v6?40:20,transport=udp?8:20;
        payload??=new byte[]{22,3,1,0,1,1};
        var bytes=new byte[header+transport+payload.Length];
        void Put(int pos,int value)=>BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(pos),(ushort)value);
        bytes[0]=(byte)(v6?0x60:0x45);
        Put(v6?4:2,v6?bytes.Length-40:bytes.Length);
        bytes[v6?6:9]=(byte)(udp?17:6);
        bytes[v6?7:8]=64;
        (outgoing?local:remote).CopyTo(bytes,v6?8:12);
        (outgoing?remote:local).CopyTo(bytes,v6?24:16);
        Put(header,outgoing?51826:remotePort);
        Put(header+2,outgoing?remotePort:51826);
        if(udp)Put(header+4,transport+payload.Length);
        else{bytes[header+12]=0x50;bytes[header+13]=0x18;}
        payload.CopyTo(bytes,header+transport);
        var address=new byte[80]; // WINDIVERT_ADDRESS, NETWORK layer
        address[10]=(byte)((outgoing?2:0)|(v6?16:0));
        return eval(filter,bytes,(uint)bytes.Length,address);
    }

    internal static async Task Run(Action<bool,string> check){
        var lib=NativeLibrary.Load(Path.Combine(Engine.Root,"WinDivert.dll"));
        try{
            var eval=Marshal.GetDelegateForFunctionPointer<Evaluate>(NativeLibrary.GetExport(lib,"WinDivertHelperEvalFilter"));
            int samples=0;
            for(int mask=1;mask<=7;mask++){
                bool dc=(mask&1)!=0,yt=(mask&2)!=0,tg=(mask&4)!=0;
                int[] modes={dc?0:-1,yt?0:-1,tg?0:-1};
                string name="scope-"+Guid.NewGuid().ToString("N")+".txt";
                string file=Path.Combine(Engine.Root,name),filter;
                try{
                    await Engine.Validate("--wf-save="+name+" "+Engine.Build(modes));
                    filter=File.ReadAllText(file);
                }finally{if(File.Exists(file))File.Delete(file);}
                if(!filter.Contains(CaptureScope.Filter(modes)))throw new IOException("Missing Windows address filter");
                void Expect(string ip,int port,bool outgoing,bool udp,bool expected,byte[]? data=null){
                    if(Match(eval,filter,ip,port,outgoing,udp,data)!=expected)
                        throw new IOException($"Filter mismatch #{mask}: {ip} port {port} outgoing={outgoing} udp={udp} expected={expected}");
                    samples++;
                }
                foreach(bool outgoing in new[]{true,false}){
                    foreach(bool udp in new[]{true,false}){
                        // Public example endpoints only, never included in the live filter.
                        foreach(string ip in new[]{"176.114.124.24","95.181.182.185","185.73.193.68","77.88.44.242","185.62.202.2",
                            "176.114.120.24","130.117.76.67","185.73.194.82","77.88.55.242",
                            "93.184.216.34","104.16.0.1","192.168.1.1","2a02:6b8::2:242","2001:db8::7"})
                            Expect(ip,443,outgoing,udp,false);
                        Expect("162.159.135.232",443,outgoing,udp,dc);
                        Expect("142.251.155.17",443,outgoing,udp,yt);
                        Expect("2a00:1450:4001::1",443,outgoing,udp,yt);
                        Expect("149.154.167.99",443,outgoing,udp,tg);
                        Expect("2001:b28:f23d::123",443,outgoing,udp,tg);
                    }
                }
                foreach(int port in new[]{80,8888,8443,2053,2083,2087,2096}){
                    Expect("176.114.124.24",port,true,false,false);
                    Expect("149.154.167.99",port,true,false,tg&&port is 80 or 8888);
                    Expect("162.159.135.232",port,true,false,dc&&port is not (80 or 8888));
                }
                byte[] discovery=new byte[74],stun=new byte[20];
                discovery[1]=1;discovery[3]=70;
                BinaryPrimitives.WriteUInt32BigEndian(stun.AsSpan(4),0x2112a442);
                foreach(int port in new[]{19294,19344,50000,50100}){
                    Expect("203.0.113.8",port,true,true,dc,discovery);
                    Expect("203.0.113.8",port,true,true,dc,stun);
                    Expect("203.0.113.8",port,true,true,false,new byte[74]);
                    Expect("203.0.113.8",port,false,true,false,discovery);
                }
                Expect("203.0.113.8",443,true,true,false,stun);
                check(true,$"driver scope mask {mask} and disabled services");
            }
            check(true,$"{samples} synthetic IPv4/IPv6 packet decisions");
        }finally{NativeLibrary.Free(lib);}
    }
}
