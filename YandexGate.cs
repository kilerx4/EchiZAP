using System;
using System.IO.Pipes;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

// winws2's app list compares executable basenames. A same-named executable
// must not inherit a Yandex-only address. Signal a verified connection using
// a local pipe for this launch and tuple. No traffic, hostnames or disk files.
// The engine only opens and closes it, never waits for a response.
internal static class YandexGate {
    internal const string Variable="ECHIZAP_YANDEX_SESSION";
    internal static readonly string Session=Guid.NewGuid().ToString("N");
    internal static string Name(IPAddress address,int port)=>
        FormattableString.Invariant($"EZ-{Session}-{address}-{port}");
    static int open;
    internal static async Task Issue(IPAddress address,int port,CancellationToken cancel){
        if(cancel.IsCancellationRequested||port is <1024 or >65535||
            address.GetAddressBytes().Length!=4||!CaptureScope.IsGoogle(address))return;
        if(Interlocked.Increment(ref open)>16){Interlocked.Decrement(ref open);return;}
        try{
            var name=Name(address,port);
            NamedPipeServerStream Create()=>new(name,PipeDirection.InOut,2,
                PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous,1024,1024);
            // The bundled Cygwin runtime opens a probe handle before fopen.
            using var probe=Create();
            using var reader=Create();
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            lifetime.CancelAfter(1700);
            await Task.WhenAll(probe.WaitForConnectionAsync(lifetime.Token),
                reader.WaitForConnectionAsync(lifetime.Token)).ConfigureAwait(false);
        }catch{/* No signal means the engine passes this connection through. */}
        finally{Interlocked.Decrement(ref open);}
    }
}
