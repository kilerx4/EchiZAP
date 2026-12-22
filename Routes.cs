using System.Collections.Generic;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

// Only the winning transport receives client data. No application frames are replayed.
internal static class Connector {
    internal static async Task<T> First<T>(int[] paths,int stagger,Func<int,CancellationToken,Task<T>> dial,CancellationToken stop) where T:class,IDisposable {
        using var all=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var cancel=all.Token;
        var winner=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg=cancel.Register(()=>winner.TrySetCanceled(cancel));
        int left=paths.Length;
        async Task Run(int path,int delay){
            try{
                if(delay>0)await Task.Delay(delay,cancel).ConfigureAwait(false);
                var result=await dial(path,cancel).ConfigureAwait(false);
                if(!winner.TrySetResult(result))result.Dispose();
            }catch(Exception e){
                if(Interlocked.Decrement(ref left)==0)winner.TrySetException(new IOException("No reachable endpoint",e));
            }
        }
        if(left==0)throw new IOException("No candidates");
        for(int i=0;i<paths.Length;i++)_=Run(paths[i],i*stagger);
        try{return await winner.Task.ConfigureAwait(false);}
        finally{all.Cancel();}
    }
}
internal sealed partial class TelegramBridge {
    internal volatile Community? Pool;
    internal bool DiagnosticPoolOnly {get;init;}
    long nextPool;
    internal void ConfigureCommunity(bool enabled,string folder){
        if(!enabled||Pool?.Matches(Adapter)==false){
            Pool?.Dispose();Pool=null;nextPool=0;
        }
        if(!enabled||closed)return;
        var current=Pool??=new Community(Adapter,folder);
        if(Environment.TickCount64>=nextPool){
            nextPool=Environment.TickCount64+900000;
            _=Task.Run(()=>current.Refresh());
        }
    }
    sealed record Slot(TgUpstream Socket,long Until);
    readonly ConcurrentDictionary<short,Slot> spare=new();
    readonly ConcurrentDictionary<short,byte> opening=new();
    int poolEpoch;
    internal int Hits;
    internal long LastConnect;
    void ResetPool(){
        Interlocked.Increment(ref poolEpoch);
        foreach(var dc in spare.Keys)if(spare.TryRemove(dc,out var slot))slot.Socket.Dispose();
    }
    void Refill(short dc,int path){
        if(closed||Choice!=0||path>1||spare.ContainsKey(dc)||!opening.TryAdd(dc,0))return;
        int epoch=poolEpoch;
        var wire=Adapter;
        var lifetime=life.Token;
        _=Fill();
        async Task Fill(){
            TgUpstream? conn=null;
            try{
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                limit.CancelAfter(2500);
                conn=await TgUpstream.Connect(wire,Math.Abs((int)dc),dc<0,path,limit.Token).ConfigureAwait(false);
                var slot=new Slot(conn,Environment.TickCount64+14000);
                if(epoch!=poolEpoch||closed||!spare.TryAdd(dc,slot))return;
                conn=null;
                if(epoch!=poolEpoch || closed){
                    if(spare.TryRemove(new(dc,slot)))slot.Socket.Dispose();
                    return;
                }
                _=Expire(slot,lifetime);
            }catch{}finally{conn?.Dispose();opening.TryRemove(dc,out _);}
        }
        async Task Expire(Slot slot,CancellationToken token){
            try{await Task.Delay(14000,token).ConfigureAwait(false);}catch(OperationCanceledException){}
            if(spare.TryRemove(new(dc,slot)))slot.Socket.Dispose();
        }
    }

    async Task<TgUpstream> Route(short dc,CancellationToken ct,bool probe=false){
        var wire=Adapter;int mode=Choice;
        int id=Math.Abs((int)dc);
        int[] paths=(id==2||id==4)?(dc<0?new[]{0,1,2,3}:new[]{0,2,3}):new[]{2,3};
        int first=Preferred(dc);
        long now=Environment.TickCount64;
        bool Good(int p)=>confirmed.GetValueOrDefault((dc,p))>now;
        bool Bad(int p)=>rejected.GetValueOrDefault((dc,p))>now;
        var order=paths.OrderBy(p=>mode!=0&&p==first?-1:Bad(p)?3:Good(p)?0:p==3?2:1)
                       .ThenBy(p=>p==first?0:1).ToArray();
        if(!probe && mode==0 && spare.TryRemove(dc,out var cached)){
            if(cached.Until>now && cached.Socket.Open && cached.Socket.PathId==order[0] && !Bad(order[0])){
                Interlocked.Increment(ref Hits);
                return cached.Socket;
            }
            cached.Socket.Dispose();
        }
        var pool=Pool;
        var node=mode==0?pool?.Pick(dc):null;
        async Task<TgUpstream> Dial(int p,CancellationToken cancel){
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(3600);
            TgUpstream? up=null;
            try{
                if(p==4 && node!=null){
                    if(Pool!=pool||Choice!=0)throw new OperationCanceledException();
                    up=await node.Connect(wire,timeout.Token);
                    if(probe)await BridgeTests.Confirm(up,dc,timeout.Token);
                    if(Pool!=pool||Choice!=0||!wire.SameLink(Adapter))throw new OperationCanceledException();
                    return up;
                }
                if(!probe && p==3 && !Good(p)){
                    using var test=await TgUpstream.Connect(wire,id,dc<0,p,timeout.Token);
                    await VerifyRoute(test,dc,wire,timeout.Token);
                }
                up=await TgUpstream.Connect(wire,id,dc<0,p,timeout.Token);
                if(probe && (!Good(p)||Bad(p)))await VerifyRoute(up,dc,wire,timeout.Token);
                if(!wire.SameLink(Adapter))throw new IOException("Network changed");
                return up;
            }catch{
                up?.Dispose();
                if(!cancel.IsCancellationRequested&&wire.SameLink(Adapter)){
                    if(p==4&&node!=null)pool?.Reject(node);
                    rejected[(dc,p)]=Environment.TickCount64+25000;
                    confirmed.TryRemove((dc,p),out _);
                }
                throw;
            }
        }
        // For DC2/4 the DNS and TCP alternatives may both be unavailable.
        // Retry one slow WebSocket handshake on a separate socket before falling back.
        // No payload is sent on a racing socket except a disposable service probe.
        if(mode==0 && dc is 2 or 4 && order[0]==0 && !order.Skip(1).Any(Good))
            order=new[]{0,0}.Concat(order.Skip(1)).ToArray();
        if(node!=null){
            // Give the best direct route a head start. Never send client data twice.
            order=order.Take(1).Append(4).Concat(order.Skip(1)).ToArray();
        }
        if(DiagnosticPoolOnly)order=node!=null?new[]{4}:Array.Empty<int>();
        var result=await Connector.First(order,360,Dial,ct);
        if(mode==0&&Choice==0&&result.PathId<4)preferred[dc]=result.PathId;
        return result;
    }
}
