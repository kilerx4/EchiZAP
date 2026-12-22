using System;
using System.IO;
using System.Threading;
using System.IO.Pipes;
using System.Threading.Tasks;
using System.Windows;
namespace EchiZAP;
static class Program{
    [STAThread] public static void Main(string[] args){
        Ui.Load(args);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{
            SupportLog.Current.Add(ActionKind.Crash,Area.App,e.ExceptionObject is Exception ex?SupportLog.Error(ex):Outcome.Unknown);
            SupportLog.Current.Stop(false);
        };
        if(args.Length==1 && args[0]=="--check-scope"){
            try{
                Directory.CreateDirectory(Options.Home);
                using var output=new StreamWriter(Path.Combine(Options.Home,"scope-test.log"));
                try{
                    Engine.Install();
                    DriverScopeTests.Run((ok,label)=>{if(!ok)throw new IOException(label);output.WriteLine("OK "+label);}).GetAwaiter().GetResult();
                    output.WriteLine("DONE");
                }catch(Exception e){output.WriteLine(e.Message);Environment.ExitCode=1;}
            }catch{Environment.ExitCode=1;}
            return;
        }
        if(args.Length==1 && args[0]=="--check-pool"){CommunityTests.Live().GetAwaiter().GetResult();return;}
        if(args.Length==1 && args[0]=="--check-startup"){Startup.Test();return;}
        if(args.Length==1 && args[0]=="--diagnose"){BridgeTests.Diagnose().GetAwaiter().GetResult();return;}
        if(Array.IndexOf(args,"--offline")>=0){Offline.Run().GetAwaiter().GetResult();return;}
        if(args.Length==1 && args[0]=="--latency"){BridgeTests.Run(true).GetAwaiter().GetResult();return;}
        if(args.Length==1 && args[0]=="--check-bridge"){BridgeTests.Run().GetAwaiter().GetResult();return;}
        using var singleton = new Mutex(true,@"Local\EchiZAP_Desktop_19",out bool first);
        if(!first){
            try{using var client=new NamedPipeClientStream(".","EchiZAPOpen19",PipeDirection.Out);client.Connect(900);client.WriteByte(1);}catch{}
            return;
        }
        try{
            if(args.Length==1 && args[0]=="--recheck"){Tests.VerifyBest().GetAwaiter().GetResult();return;}
            if(args.Length==1 && args[0]=="--bench"){Tests.Bench().GetAwaiter().GetResult();return;}
            if(args.Length==1 && args[0]=="--test"){Tests.Run().GetAwaiter().GetResult();return;}
            var app=new Application();
            var shell=new Shell(Array.IndexOf(args,"--verify-ui")>=0,args.Length==1 && args[0]=="--open-telegram");
            _=Task.Run(async ()=>{
                try{while(true){
                    await using var server=new NamedPipeServerStream("EchiZAPOpen19",PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    using var cancel=new CancellationTokenSource(1500);
                    var b=new byte[1];
                    if(await server.ReadAsync(b,cancel.Token)==1 && b[0]==1)await shell.Dispatcher.InvokeAsync(shell.OpenWindow);
                }}catch{}
            });
            app.Run(shell);
        }catch(Exception e){
            SupportLog.Current.Add(ActionKind.Fault,Area.App,SupportLog.Error(e));SupportLog.Current.Stop(false);
            MessageBox.Show(e.Message,"EchiZAP", MessageBoxButton.OK,MessageBoxImage.Error);
        }
    }
}
