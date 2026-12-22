// Compatibility surface for WTelegramClient's TlsStream, MIT, see Notices/WTelegramClient.txt.
// Upstream file pinned at wiz0u/WTelegramClient 347dc687f61d9e5bb8b36ffa1244d1223013b51b.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
namespace WTelegram;
internal sealed class WTException(string message):IOException(message);
internal static class Encryption{
    internal static readonly RandomNumberGenerator RNG=RandomNumberGenerator.Create();
}
internal static class Helpers{
    internal static void Log(int level,string text){}
    internal static ValueTask<int> FullReadAsync(this Stream stream,byte[] buffer,int count,CancellationToken cancel)
        =>stream.ReadAtLeastAsync(buffer.AsMemory(0,count),count,false,cancel);
    internal abstract class IndirectStream(Stream stream):Stream{
        protected readonly Stream _innerStream=stream;
        public override bool CanRead=>true;
        public override bool CanWrite=>true;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush()=>_innerStream.Flush();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){
            if(disposing)_innerStream.Dispose();
            base.Dispose(disposing);
        }
    }
}
