using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Text;
namespace EchiZAP;

// One IN question per HTTPS request. RFC 8484 recommends ID zero.
internal static class DnsMessage {
    internal record Answer(IPAddress[] Ips,int Seconds);
    internal static byte[] Question(string host,int type){
        if(host.Length>253||type is not (1 or 28))throw new InvalidDataException();
        using var buffer=new MemoryStream();
        buffer.Write(new byte[]{0,0,1,0,0,1,0,0,0,0,0,0});
        foreach(string label in host.Split('.')){
            if(label.Length is <1 or >63||!label.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))throw new InvalidDataException();
            buffer.WriteByte((byte)label.Length);
            buffer.Write(Encoding.ASCII.GetBytes(label));
        }
        buffer.Write(new byte[]{0,0,(byte)type,0,1});
        return buffer.ToArray();
    }
    static string Name(byte[] data,ref int offset){
        int pos=offset,resume=-1,hops=0;
        var name=new StringBuilder();
        while(pos<data.Length){
            int n=data[pos++];
            if(n==0){
                offset=resume<0?pos:resume;
                return name.ToString().ToLowerInvariant();
            }
            if((n&192)==192){
                if(pos>=data.Length||++hops>20)throw new InvalidDataException();
                int target=((n&63)<<8)|data[pos++];
                if(target<12||target>=pos-2)throw new InvalidDataException();
                if(resume<0)resume=pos;
                pos=target;
                continue;
            }
            if(n>63||pos+n>data.Length)throw new InvalidDataException();
            if(name.Length>0)name.Append('.');
            if(name.Length+n>253)throw new InvalidDataException();
            for(int i=0;i<n;i++){
                char c=(char)data[pos++];
                if(!char.IsAsciiLetterOrDigit(c)&&c!='-'&&c!='_')throw new InvalidDataException();
                name.Append(c);
            }
        }
        throw new InvalidDataException();
    }
    internal static Answer Parse(byte[] data,string host,int type){
        int Word(int i)=>BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i,2));
        if(data.Length is <17 or >65535||Word(0)!=0||(Word(2)&0xfa0f)!=0x8000||
           Word(4)!=1||Word(6)>256)throw new InvalidDataException();
        int p=12;
        if(Name(data,ref p)!=host||p+4>data.Length||Word(p)!=type||Word(p+2)!=1)throw new InvalidDataException();
        p+=4;
        var aliases=new Dictionary<string,string>();
        var addresses=new List<(string name,IPAddress ip)>();
        uint ttl=120;
        for(int i=0;i<Word(6);i++){
            string owner=Name(data,ref p);
            if(p+10>data.Length||Word(p+2)!=1)throw new InvalidDataException();
            int kind=Word(p),size=Word(p+8);
            ttl=Math.Min(ttl,BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p+4)));
            p+=10;
            int end=p+size;
            if(end>data.Length)throw new InvalidDataException();
            if(kind==5){
                string target=Name(data,ref p);
                if(p!=end||!aliases.TryAdd(owner,target))throw new InvalidDataException();
            }else if(kind==type){
                if(size!=(type==1?4:16))throw new InvalidDataException();
                addresses.Add((owner,new IPAddress(data.AsSpan(p,size))));
            }
            p=end;
        }
        for(int n=0;aliases.TryGetValue(host,out var next);n++){
            if(n>=16)throw new InvalidDataException();
            host=next;
        }
        var ips=addresses.Where(pair=>pair.name==host).Select(pair=>pair.ip).Distinct().ToArray();
        if(ips.Any(ip=>type==1?!PublicNode.Public(ip):(ip.GetAddressBytes()[0]&0xe0)!=0x20))throw new InvalidDataException();
        if(ips.Length==0&&(addresses.Count>0||type==1))throw new InvalidDataException();
        return new(ips,ips.Length==0?0:(int)ttl);
    }
}
