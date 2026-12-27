using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EchiZAP;

// Explicit diagnostic. No discovery outside validated, recently resolved media
// names. Log aggregate counts, never request URLs, hostnames or addresses.
internal static class AddressAudit {
    internal static async Task Run(){
        Directory.CreateDirectory(Options.Home);
        using var output=new StreamWriter(Path.Combine(Options.Home,"coverage-test.log")){AutoFlush=true};
        try{
            if(!Engine.DiagnosticMode(Environment.GetCommandLineArgs().Skip(1).ToArray())||
                !SecureDns.Protected||Process.GetProcessesByName("winws2").Length!=0)
                throw new InvalidOperationException();
            var wire=Wire.Detect()??throw new IOException();
            using var timeout=new CancellationTokenSource(300000);
            var token=timeout.Token;
            var resolver=new VideoEndpoints();
            var dc=new DiscordAddresses();
            var discord=dc.Resolve(token);
            var snapshot=await resolver.Refresh(true,true);
            for(int i=1;i<16&&resolver.HasPendingHints;i++){
                token.ThrowIfCancellationRequested();
                snapshot=await resolver.Refresh(true,false);
            }
            var extra=await discord;
            var scope=snapshot.Scope.Trim('(',')').Split(" or ").ToHashSet();
            var nodes=resolver.DiagnosticAll.DistinctBy(n=>n.Address).ToArray();
            if(nodes.Length==0||nodes.Any(n=>!scope.Contains("remoteAddr=="+n.Address)||
               resolver.Verified(n.Host,n.Address)!=n))throw new InvalidDataException();
            var rules=EngineGroup.Plans([-1,0,-1],wire.Index,snapshot.Scope)
                .Select(p=>p with{Args=p.Args.Split(" --new ")[0]}).ToArray();
            if(rules.Length==0||rules.Any(p=>!p.Args.EndsWith("pl_select:key=test",StringComparison.Ordinal)))
                throw new InvalidOperationException();
            output.WriteLine($"browser_names={resolver.HintCount} pending={resolver.HasPendingHints} pairs={resolver.DiagnosticNodes.Length} ipv4={nodes.Length} google={nodes.Count(n=>CaptureScope.IsGoogle(n.Address))} isp={nodes.Count(n=>!CaptureScope.IsGoogle(n.Address))} exact_scope={scope.Count} workers={rules.Length} discord_extra={extra.Length}");
            Engine.Install();
            using var engine=new EngineGroup();
            await engine.Switch(rules);
            var remaining=nodes;
            int[] initial=[MediaChoice.Bootstrap,..MediaRecovery.Alternatives(MediaChoice.Bootstrap,0)];
            foreach(int id in initial){
                if(remaining.Length==0)break;
                int ok=0,unseen=0,noReply=0,http=0,tcp=0,tls=0,providerOk=0;
                var retry=new System.Collections.Generic.List<VideoNode>();
                // A slow TLS handshake must not block other workers. Stop
                // scheduling new jobs on rate limiting or an adapter change.
                int cursor=-1,processed=0,limited=0;
                async Task Worker(){
                    while(Volatile.Read(ref limited)==0){
                        token.ThrowIfCancellationRequested();
                        int at=Interlocked.Increment(ref cursor);
                        if(at>=remaining.Length)return;
                        if(!engine.Alive||at%16==0&&!wire.SameLink(Wire.Detect()))
                            throw new IOException();
                        var node=remaining[at];
                        var r=await MediaRecovery.Probe(wire,node,id,token,1550);
                        lock(retry){
                            processed++;
                            if(r.Connected)tcp++;
                            if(r.TlsReady)tls++;
                            if(r.Reply.Error=="HTTP 429"){
                                Interlocked.Exchange(ref limited,1);return;
                            }
                            if(r.Reply.Ok&&r.Confirmed){
                                ok++;
                                if(!CaptureScope.IsGoogle(node.Address))providerOk++;
                            }
                            else{
                                if(!r.Confirmed)unseen++;
                                else if(r.Reply.Error.StartsWith("HTTP ",StringComparison.Ordinal))http++;
                                else noReply++;
                                if(!r.Reply.Error.StartsWith("HTTP ",StringComparison.Ordinal))retry.Add(node);
                            }
                            if(processed%40==0)output.WriteLine($"profile={id+1} progress={processed}/{remaining.Length} confirmed_204={ok}");
                        }
                        await Task.Delay(60,token);
                    }
                }
                await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Worker()));
                if(limited!=0){
                    output.WriteLine("RATE LIMITED - stopped");Environment.ExitCode=2;return;
                }
                output.WriteLine($"profile={id+1} tried={remaining.Length} confirmed_204={ok} no_ack={unseen} network_failure={noReply} http_other={http} tcp={tcp} tls={tls} isp_204={providerOk}");
                remaining=retry.ToArray();
                if(http!=0)Environment.ExitCode=2;
            }
            output.WriteLine($"unconfirmed={remaining.Length} transport_only=true");
            // Distinguish an aggressive short timeout from a repeatable TLS
            // failure. Limit the long tail to three DNS-verified endpoints.
            var sample=remaining.GroupBy(n=>BitConverter.ToUInt16(n.Address.GetAddressBytes(),0))
                .Select(g=>g.First()).Concat(remaining).DistinctBy(n=>n.Address).Take(3).ToArray();
            var stillCurrent=await Task.WhenAll(sample.Select(async n=>
                (await SecureDns.VideoAnswer(n.Host,token)).Ips.Contains(n.Address)));
            sample=sample.Where((n,i)=>stillCurrent[i]).ToArray();
            foreach(int id in new[]{MediaChoice.Bootstrap}.Concat(Enumerable.Range(0,32).Except(initial))){
                if(sample.Length==0)break;
                if(!engine.Alive||!wire.SameLink(Wire.Detect()))throw new IOException();
                var results=await Task.WhenAll(sample.Select(n=>MediaRecovery.Probe(wire,n,id,token,id==MediaChoice.Bootstrap?5000:1700)));
                if(results.Any(r=>r.Reply.Error=="HTTP 429")){
                    output.WriteLine("RATE LIMITED - stopped");Environment.ExitCode=2;return;
                }
                int hits=results.Count(r=>r.Confirmed&&r.Reply.Ok);
                output.WriteLine($"sample_profile={id+1} tried={results.Length} confirmed_204={hits} ack={results.Count(r=>r.Confirmed)} tcp={results.Count(r=>r.Connected)} tls={results.Count(r=>r.TlsReady)}");
                sample=sample.Where((n,i)=>!(results[i].Confirmed&&results[i].Reply.Ok)&&
                    !results[i].Reply.Error.StartsWith("HTTP ",StringComparison.Ordinal)).ToArray();
                await Task.Delay(130,token);
            }
            if(remaining.Length!=0||resolver.HasPendingHints)Environment.ExitCode=2;
        }catch(Exception e){
            output.WriteLine("ERROR "+e.GetType().Name);Environment.ExitCode=1;
        }
    }
}
