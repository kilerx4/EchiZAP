using System;
using System.IO;
using System.Threading;
using System.IO.Pipes;
using System.Threading.Tasks;
using System.Windows;
namespace EchiZAP;
static class Program{
    [STAThread] public static void Main(string[] args){
        SecureDns.Configure(Options.Read().ProtectedDns);
        if(args.Length==1&&args[0]=="--check-antigravity"){AntigravityTests.Live().GetAwaiter().GetResult();return;}
        if(args.Length==1&&args[0]=="--check-dns"){SecureDns.Check().GetAwaiter().GetResult();return;}
        if(args.Length==1&&args[0]=="--check-update"){ReleaseFeed.Probe().GetAwaiter().GetResult();return;}
        Ui.Load(args);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{
            SupportLog.Current.Add(ActionKind.Crash,Area.App,e.ExceptionObject is Exception ex?SupportLog.Error(ex):Outcome.Unknown);
            SupportLog.Current.Stop(false);
        };
        if(args.Length==1 && args[0] is "--check-scope" or "--check-sites"){
            bool sites=args[0]=="--check-sites";
            try{
                Directory.CreateDirectory(Options.Home);
                using var output=new StreamWriter(Path.Combine(Options.Home,sites?"sites-test.log":"scope-test.log"));
                try{
                    Engine.Install();
                    if(sites)DriverScopeTests.AuditSites(output).GetAwaiter().GetResult();
                    else DriverScopeTests.Run((ok,label)=>{if(!ok)throw new IOException(label);output.WriteLine("OK "+label);}).GetAwaiter().GetResult();
                    output.WriteLine("DONE");
                }catch(Exception e){output.WriteLine(e.Message);Environment.ExitCode=1;}
            }catch{Environment.ExitCode=1;}
            return;
        }
        if(args.Length==1 && args[0] is "--check-pool" or "--refresh-pool"){CommunityTests.Live(args[0]=="--refresh-pool").GetAwaiter().GetResult();return;}
        if(args.Length==1 && args[0]=="--check-startup"){Startup.Test();return;}
        if(args.Length==1 && args[0]=="--diagnose"){BridgeTests.Diagnose().GetAwaiter().GetResult();return;}
        if(Array.IndexOf(args,"--offline")>=0){Offline.Run().GetAwaiter().GetResult();return;}
        if(args.Length==1 && args[0]=="--latency"){BridgeTests.Run(true).GetAwaiter().GetResult();return;}
        if(args.Length==1 && args[0]=="--check-bridge"){BridgeTests.Run().GetAwaiter().GetResult();return;}
        bool child=args.Length==1&&args[0]==UpdateHandoff.Child;
        Application? app=null;
        Shell? shell=null;
        if(child){
            try{
                app=new Application();
                shell=new Shell(false);
                if(!UpdateHandoff.Accept()){Environment.ExitCode=1;return;}
            }catch{Environment.ExitCode=1;return;}
        }
        using var singleton = new Mutex(true,@"Local\EchiZAP_Desktop_19",out bool first);
        if(!first&&child){
            try{first=singleton.WaitOne(TimeSpan.FromSeconds(10));}
            catch(AbandonedMutexException){first=true;}
        }
        if(!first){
            try{using var client=new NamedPipeClientStream(".","EchiZAPOpen19",PipeDirection.Out);client.Connect(900);client.WriteByte(1);}catch{}
            return;
        }
        try{
            if(args.Length==1&&args[0]=="--check-voice-local"){VoiceLoop.Run().GetAwaiter().GetResult();return;}
            if(args.Length==1&&args[0]=="--check-coverage"){AddressAudit.Run().GetAwaiter().GetResult();return;}
            if(args.Length==1 && args[0] is "--check-links" or "--check-links-all"){Tests.Links(args[0]=="--check-links-all").GetAwaiter().GetResult();return;}
            if(args.Length==1 && args[0]=="--recheck"){Tests.VerifyBest().GetAwaiter().GetResult();return;}
            if(args.Length==1 && args[0]=="--bench"){Tests.Bench().GetAwaiter().GetResult();return;}
            if(args.Length==1 && args[0]=="--test"){Tests.Run().GetAwaiter().GetResult();return;}
            app??=new Application();
            shell??=new Shell(Array.IndexOf(args,"--verify-ui")>=0,args.Length==1 && args[0]=="--open-telegram");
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
        }finally{
            singleton.ReleaseMutex();
            UpdateHandoff.Complete(shell?.Paused??true);
        }
    }
}
