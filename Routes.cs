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
    // Media sockets can look open long after the far end stopped responding.
    // Reserve them for an immediate burst. Chat connections tolerate longer idle gaps.
    internal static int WarmLifetime(short dc)=>dc<0?1500:14000;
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
                conn=await OpenDirect(wire,Math.Abs((int)dc),dc<0,path,limit.Token).ConfigureAwait(false);
                var slot=new Slot(conn,Environment.TickCount64+WarmLifetime(dc));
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
            try{await Task.Delay(WarmLifetime(dc),token).ConfigureAwait(false);}catch(OperationCanceledException){}
            if(spare.TryRemove(new(dc,slot)))slot.Socket.Dispose();
        }
    }

    readonly ConcurrentDictionary<(short,int),SemaphoreSlim> validating=new();

    // Public fallbacks are scheduled independently, so enabling them never
    // moves a direct media path back by a slot. Paths 4/5 denote two possible
    // public candidates; both report transport 4 to existing diagnostics.
    internal (int Path,int Delay)[] Plan(short dc,int publicCount){
        int mode=Choice,id=Math.Abs((int)dc);
        int[] paths=(id==2||id==4)?(dc<0?new[]{0,1,2,3}:new[]{0,2,3}):new[]{2,3};
        int first=Preferred(dc);
        bool Good(int p)=>Known(dc,p,true);
        bool Bad(int p)=>Known(dc,p,false);
        var order=paths.OrderBy(p=>mode!=0&&p==first?-1:Bad(p)?4:DeferSlowMedia(dc,p)?2:Good(p)?0:p==3?3:
                           dc is -2 or -4&&p==2?2:1)
                       .ThenBy(p=>p==first?0:1).ToArray();
        if(mode==0&&dc is 2 or 4&&order[0]==0&&!order.Skip(1).Any(Good)&&!Bad(0))
            order=new[]{0,0}.Concat(order.Skip(1)).ToArray();
        bool mediaRace=mode==0&&dc is -2 or -4&&order[0]<=1&&order[1]<=1&&!Good(order[0]);
        var plan=new List<(int Path,int Delay)>();
        if(!DiagnosticPoolOnly)for(int i=0;i<order.Length;i++)
            plan.Add((order[i],i==0?0:(mediaRace?120:360)+(i-1)*360));
        if(mode==0&&id is 2 or 4){
            int start=DiagnosticPoolOnly||order.All(Bad)?0:order.Any(Good)?820:480;
            for(int i=0;i<Math.Min(2,publicCount);i++)plan.Add((4+i,start+360*i));
        }
        return plan.ToArray();
    }
    async Task<TgUpstream> Route(short dc,CancellationToken ct,bool probe=false){
        var wire=Adapter;int mode=Choice,epoch=poolEpoch;
        int id=Math.Abs((int)dc);
        var pool=Pool;
        var nodes=mode==0&&pool?.Matches(wire)==true?pool.Candidates(dc):Array.Empty<PublicNode>();
        var plan=Plan(dc,nodes.Length);
        bool Current()=>epoch==poolEpoch&&!closed&&mode==Choice&&wire.SameLink(Adapter);
        if(!Current())throw new OperationCanceledException();
        if(!probe&&mode==0&&plan.Length>0&&spare.TryRemove(dc,out var cached)){
            if(cached.Until>Environment.TickCount64&&cached.Socket.Open&&cached.Socket.PathId==plan[0].Path&&Known(dc,cached.Socket.PathId,true)){
                Interlocked.Increment(ref Hits);
                cached.Socket.FromPool=true;
                return cached.Socket;
            }
            cached.Socket.Dispose();
        }
        async Task<TgUpstream> Dial(int index,CancellationToken cancel){
            var (p,delay)=plan[index];
            if(delay>0)await Task.Delay(delay,cancel).ConfigureAwait(false);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(3600);
            var token=timeout.Token;
            PublicNode? node=p>=4?nodes[p-4]:null;
            bool Allowed()=>Current()&&(node==null||Pool==pool&&Choice==0);
            bool Ready()=>node!=null?pool!.Ready(node,dc):Known(dc,p,true);
            Task<TgUpstream> Open(){
                if(!Allowed())throw new OperationCanceledException();
                return node!=null?node.Connect(wire,token):OpenDirect(wire,id,dc<0,p,token);
            }
            async Task Confirm(TgUpstream test){
                await BridgeTests.Confirm(test,dc,token).ConfigureAwait(false);
                if(!Allowed())throw new OperationCanceledException();
                if(node!=null)pool!.Confirmed(node,dc);
                else Remember(dc,p,true);
            }
            // Only a disposable connection may carry a service test. In
            // particular, a DC2 response does not validate media DC -2.
            async Task EnsureReady(){
                var guard=validating.GetOrAdd((dc,p),_=>new SemaphoreSlim(1,1));
                await guard.WaitAsync(token).ConfigureAwait(false);
                try{
                    if(Ready())return;
                    using var test=await Open().ConfigureAwait(false);
                    await Confirm(test).ConfigureAwait(false);
                }finally{guard.Release();}
            }
            TgUpstream? up=null;
            Task validation=Task.CompletedTask;
            try{
                if(!probe&&!Ready()){
                    validation=EnsureReady();
                    // Open WebSockets while the service test runs. No user
                    // bytes or transport header are sent before it succeeds.
                    if(p>=3)await validation.ConfigureAwait(false);
                }
                up=await Open().ConfigureAwait(false);
                if(probe)await Confirm(up).ConfigureAwait(false);
                else await validation.ConfigureAwait(false);
                if(!Allowed())throw new OperationCanceledException();
                return up;
            }catch{
                up?.Dispose();
                timeout.Cancel();
                try{await validation.ConfigureAwait(false);}catch{}
                if(!cancel.IsCancellationRequested&&Allowed()){
                    if(node!=null)pool!.Reject(node,dc);
                    else Remember(dc,p,false);
                }
                throw;
            }
        }
        var result=await Connector.First(Enumerable.Range(0,plan.Length).ToArray(),0,Dial,ct).ConfigureAwait(false);
        if(!Current()||result.ProxyNode!=null&&Pool!=pool){result.Dispose();throw new OperationCanceledException();}
        if(mode==0&&result.PathId<4)preferred[dc]=result.PathId;
        return result;
    }
}
