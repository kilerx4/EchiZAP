using System;
using System.Numerics;

namespace EchiZAP;

internal sealed partial class Voice {
    internal enum AttemptEnd { Cancelled, NoReply, Connected }
    internal readonly record struct Attempt(AttemptEnd End,int Primary,int Duration,int Echoes,
        int Receipts,int Actual,int Tried,bool TryBackup,int TransportRtt);

    // Discord's native UDP messages have no call identifier. Use them only
    // inside one unambiguous default-lane window, never as failures by themselves.
    bool activeStream;
    DateTime retiredSocket,retiredAt,lastEcho,transportAt,scoredAt;
    void RetireSocket(){
        if(call.Ambiguous||call.Conflict||call.Socket==default)return;
        retiredSocket=call.Socket;
        retiredAt=call.Finished;
    }
    sealed partial class DiscoveryWindow {
        internal DateTime Socket;
        internal bool Conflict,Interrupted,Succeeded,Reported,AutoBlocked;
        internal int EchoCount,ReceiptCount;
        readonly DateTime[] sent=new DateTime[6];
        int matchedEchoes,matchedProfiles;
        internal void ClearAttempt(){
            Socket=default;
            Conflict=Interrupted=Succeeded=Reported=AutoBlocked=false;
            EchoCount=0;
            ClearMatches();
        }
        internal void ClearMatches()=>ReceiptCount=matchedEchoes=matchedProfiles=0;
        internal void OpenSocket(DateTime t,bool conflict){
            if(Started==default||Finished!=default||t<Started)return;
            Conflict|=conflict||Socket!=default||currentEndpoint==null;
            Socket=t;
        }
        internal void Echo(DateTime socket,DateTime t){
            if(socket!=Socket||Finished!=default)return;
            if(EchoCount==sent.Length){Conflict=true;return;}
            sent[EchoCount++]=t;
        }
        internal void Match(Receipt r){
            ReceiptCount++;
            for(int i=0;i<EchoCount;i++){
                if((r.At-sent[i]).TotalMilliseconds is < -EarlyMs or > LateMs)continue;
                matchedEchoes|=1<<i;
                matchedProfiles|=1<<(r.Actual-1);
                break;
            }
        }
        // A delayed or duplicate receipt cannot stand in for a missing send.
        bool MatchedLast=>EchoCount>0&&(matchedEchoes&(1<<(EchoCount-1)))!=0&&
            ReceiptCount==BitOperations.PopCount((uint)matchedEchoes);
        // A manual exit is inconclusive. Require three distinct native sends,
        // a real wait after the last, and two different engine plans timed to
        // early and final sends. Neither duplicate log nor callback lines suffice.
        internal bool Retried=>Interrupted&&!Succeeded&&EchoCount>=3&&
            (Finished-Started).TotalMilliseconds is >=3500 and <=10000&&
            (sent[EchoCount-1]-sent[0]).TotalMilliseconds>=2250&&
            (Finished-sent[EchoCount-1]).TotalMilliseconds is >=450 and <=3500&&
            MatchedLast&&BitOperations.PopCount((uint)matchedProfiles)>=2;
        internal bool ConfirmedSuccess=>Succeeded&&MatchedLast;
    }

    // A real RTT can arrive between two full service checks. Record that
    // measurement once, without equating a working socket to audible speech.
    internal bool TakeRtt(){
        if(transportAt==default||transportAt<=scoredAt||transportAt<connected||
           (now-transportAt).TotalSeconds is <0 or >=27||Rtt<=0)return false;
        scoredAt=transportAt;
        return true;
    }
    internal Attempt? TakeAttempt(int selected,bool automatic,DateTime repliedSocket=default){
        if(!automatic||activeStream&&NoRoute)call.AutoBlocked=true;
        if(call.Reported||call.Started==default||call.Finished==default)return null;
        var age=(now-call.Finished).TotalMilliseconds;
        var duration=(call.Finished-call.Started).TotalMilliseconds;
        if(age<0||age>3000||duration is <0 or >15000)return null;
        var end=call.Finished==connected?AttemptEnd.Connected:
            call.Finished==routeFailed?AttemptEnd.NoReply:AttemptEnd.Cancelled;
        // Let duplicate renderer/native transitions settle. A fast connection
        // normally emits its first transport sample within the next second.
        if(end==AttemptEnd.Cancelled&&age<80||
           end==AttemptEnd.Connected&&Live&&(age<250||Rtt<=0&&age<2000))return null;
        call.Reported=true;
        bool confirmed=ResolveDiscovery(call,stream)&&!call.Conflict;
        int primary=confirmed?call.Last!.Value.Primary:0,actual=confirmed?call.Last!.Value.Actual:0;
        bool eligible=automatic&&!call.AutoBlocked&&primary==selected+1&&!activeStream;
        bool retry=eligible&&end==AttemptEnd.Cancelled&&!Live&&trying==default&&routeFailed==default&&
            call.Started>switched&&(now-switched).TotalSeconds>=3&&call.Socket!=repliedSocket&&call.Retried;
        if(retry)call.RememberFailure();
        int rtt=eligible&&end==AttemptEnd.Connected&&Live&&Fresh&&!VoiceBad&&!Silent&&
            Rtt is >0 and <650&&call.ConfirmedSuccess&&TakeRtt()?Rtt:0;
        return new(end,primary,(int)duration,call.EchoCount,confirmed?call.ReceiptCount:0,
            actual,confirmed?call.Tried:0,retry,rtt);
    }
}
