using System;
using System.Buffers.Binary;
using System.Net;
using System.Text;
namespace EchiZAP;

// One outbound TLS handshake, from a single application-owned connection.
// Discard all other names as bytes. Never turn arbitrary SNI into a DNS query.
internal sealed class YandexHello : IDisposable {
    const int RecordMax=16384+5;
    readonly byte[] record=new byte[RecordMax];
    int written,goal=5;
    uint next;
    bool complete;
    internal void Clear(){Array.Clear(record);written=0;complete=true;}
    public void Dispose()=>Clear();
    internal static string? MediaName(byte[] hello){
        if(!TlsHello.ServerName(hello,out int offset,out int length)||length>86)return null;
        var name=hello.AsSpan(offset,length);
        for(int i=0;i<name.Length;i++){
            int b=name[i];
            if(b>127)return null;
            if(b>='A'&&b<='Z')name[i]=(byte)(b+32);
        }
        if(!name.EndsWith(".googlevideo.com"u8)&&!name.EndsWith(".c.youtube.com"u8))return null;
        var host=Encoding.ASCII.GetString(name);
        return VideoNode.MediaHost(host)?host:null;
    }

    // True means stop reading, including malformed, gapped and non-video handshakes.
    internal bool Add(ReadOnlySpan<byte> payload,uint sequence,out string? media){
        media=null;
        if(complete||payload.Length==0)return true;
        if(written!=0){
            int overlap=unchecked((int)(next-sequence));
            if(overlap<0||overlap>written){Clear();return true;}
            int same=Math.Min(overlap,payload.Length);
            if(!record.AsSpan(written-overlap,same).SequenceEqual(payload[..same])){Clear();return true;}
            if(overlap>=payload.Length)return false;
            payload=payload[overlap..];sequence=next;
        }
        while(payload.Length>0){
            int amount=Math.Min(payload.Length,goal-written);
            payload[..amount].CopyTo(record.AsSpan(written));
            written+=amount;payload=payload[amount..];next=sequence+=(uint)amount;
            if(record[0]!=22||written>=2&&record[1]!=3||written>=6&&record[5]!=1){Clear();return true;}
            if(written<goal)return false;
            if(goal==5){
                goal=5+BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(3));
                if(goal is <45 or >RecordMax){Clear();return true;}
            }else{
                var first=record.AsSpan(0,goal).ToArray();
                try{media=MediaName(first);}
                finally{Array.Clear(first);Clear();}
                return true;
            }
        }
        return false;
    }

    internal static bool Payload(ReadOnlySpan<byte> packet,IPAddress from,IPAddress to,int port,
            out int start,out uint seq){
        start=0;seq=0;
        if(packet.Length<40||packet[0]>>4!=4||packet[9]!=6||
           (BinaryPrimitives.ReadUInt16BigEndian(packet[6..])&0x3fff)!=0||
           BinaryPrimitives.ReadUInt16BigEndian(packet[2..])!=packet.Length||
           !packet.Slice(12,4).SequenceEqual(from.GetAddressBytes())||
           !packet.Slice(16,4).SequenceEqual(to.GetAddressBytes()))return false;
        int ipHeader=(packet[0]&15)*4;
        if(ipHeader<20||ipHeader+20>packet.Length)return false;
        var tcp=packet[ipHeader..];
        if(BinaryPrimitives.ReadUInt16BigEndian(tcp)!=port||BinaryPrimitives.ReadUInt16BigEndian(tcp[2..])!=443)return false;
        int tcpHeader=(tcp[12]>>4)*4;
        if(tcpHeader<20||tcpHeader>=tcp.Length)return false;
        seq=BinaryPrimitives.ReadUInt32BigEndian(tcp[4..]);
        start=ipHeader+tcpHeader;
        return true;
    }
}
