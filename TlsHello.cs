using System;
using System.IO;
using System.Text;
namespace EchiZAP;

internal static class TlsHello {
    // A CONNECT authority alone cannot authorize an arbitrary site sharing the same CDN.
    // Verify the exact TLS server name before opening an upstream connection.
    internal static bool MatchesHost(byte[] hello,string host)=>
        ServerName(hello,out int offset,out int length)&&length==host.Length&&
        Encoding.ASCII.GetString(hello,offset,length).Equals(host,StringComparison.OrdinalIgnoreCase);
    internal static bool ServerName(byte[] hello,out int offset,out int length){
        offset=length=0;
        int pos=0;
        int Read(int n){
            if(pos+n>hello.Length)throw new InvalidDataException();
            int value=0;
            while(n-->0)value=(value<<8)|hello[pos++];
            return value;
        }
        void Skip(int n){
            if(n>hello.Length-pos)throw new InvalidDataException();
            pos+=n;
        }
        try{
            if(Read(1)!=22||Read(1)!=3)return false;
            Skip(1);
            if(Read(2)!=hello.Length-5||Read(1)!=1||Read(3)!=hello.Length-9)return false;
            Skip(34);
            Skip(Read(1));Skip(Read(2));Skip(Read(1));
            if(Read(2)!=hello.Length-pos)return false;
            bool found=false;
            while(pos<hello.Length){
                int type=Read(2),size=Read(2);
                if(type!=0){Skip(size);continue;}
                if(found||size is <6 or >258||Read(2)!=size-2||Read(1)!=0||Read(2)!=size-5)return false;
                offset=pos;length=size-5;
                Skip(length);
                for(int i=offset;i<pos;i++)if(hello[i] is 0 or >127)return false;
                found=true;
            }
            return found;
        }catch(InvalidDataException){return false;}
    }
}
