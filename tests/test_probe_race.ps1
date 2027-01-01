# No external connections. Exercise the real scheduling code using synthetic requests.
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\bin\ClaudeGuard.exe")
$m=$a.GetType('ClaudeGuard.TransparentSession').GetMethod('FirstReachable',[Reflection.BindingFlags]'Static,NonPublic')
Add-Type @"
using System;
using System.Threading;
using System.IO;
public static class ProbeRace {
    public delegate bool Race(CancellationToken token, Action<string,CancellationToken> action);
    public static void Run(System.Reflection.MethodInfo method) {
        var run=(Race)Delegate.CreateDelegate(typeof(Race), method);
        var none=CancellationToken.None;
        int count=0;
        if (!run(none,(url,t)=>Interlocked.Increment(ref count)) || count!=1) throw new Exception("fast");
        count=0;
        if (run(none,(url,t)=>{Interlocked.Increment(ref count);throw new InvalidDataException();}) || count!=2) throw new Exception("both failed");
        foreach (bool backupWins in new[]{true,false}) {
            bool done=false;
            using(var seen=new ManualResetEventSlim()) {
                bool ok=run(none,(url,t)=>{
                    if(url.Contains("microsoft")) {
                        if(!seen.Wait(3000)) throw new Exception("backup never started");
                        if(backupWins && !t.WaitHandle.WaitOne(1000)) throw new Exception("loser not cancelled");
                        if(!backupWins) Thread.Sleep(100);
                        done=true;
                        t.ThrowIfCancellationRequested();
                    } else {
                        seen.Set();
                        if(!backupWins) throw new InvalidDataException();
                    }
                });
                if(!ok || !done) throw new Exception("race lost or leaked");
            }
        }
        using(var stop=new CancellationTokenSource()) {
            try { run(stop.Token,(url,t)=>{stop.Cancel(); t.ThrowIfCancellationRequested();}); throw new Exception("ignored cancellation"); }
            catch(OperationCanceledException){}
        }
    }
}
"@
[ProbeRace]::Run($m)
'OK'
