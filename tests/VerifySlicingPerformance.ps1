$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyOpeningLastResort.ps1"
$batch=[Axisnetextr.Cmd_06_ModularSlicing+SlicingBatchPreparation]::new()
$batch.RequireToken('model-A');$batch.RequireToken('model-A')
$rejected=$false;try{$batch.RequireToken('model-B')}catch{$rejected=$true}
if(-not $rejected -or $batch.InputToken -ne 'model-A'){throw 'Changed model accepted by batch cache'}
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$pipeline.BatchPreparation=$batch
$w=Wall 0 0 4290 0 'cache-fixture'
$rows=[Activator]::CreateInstance($listType);$rows.Add((Row $w 4290 (HoleList 1500 2500)))
$original=$rows[0].OriginalUid
$first=$planner.Invoke($pipeline,@($rows,4200.0))
$shared=$cache.GetValue($pipeline);$count=$shared.Count
if($count -ne 1 -or $first.Count -ne 1){throw 'Opening fixture did not populate cache'}
$expected=[string]::Join(',',$first[$w.UniqueId])
$first[$w.UniqueId].Clear()
$other=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$other.BatchPreparation=$batch
$next=Wall 0 0 4290 0 'cache-fixture'
$rows[0]=Row $next 4290 (HoleList 1500 2500);$rows[0].OriginalUid=$original
$second=$planner.Invoke($other,@($rows,4200.0))
if($shared.Count -ne $count -or [string]::Join(',',$second[$next.UniqueId]) -ne $expected){throw 'Cache not reused across temporary IDs or output mutated cached data'}
$planner.Invoke($other,@($rows,2700.0))|Out-Null
if($shared.Count -ne 2){throw 'Transport limit missing from cache key'}
$rows[0].Length=4280;$rows[0].Mandatory=Cuts @(0,4280)
$planner.Invoke($other,@($rows,4200.0))|Out-Null
if($shared.Count -ne 3){throw 'Changed physical geometry reused cache'}
'PASS batch token guard, temporary-ID cache reuse, output isolation and geometry/transport invalidation'
Add-Type -ReferencedAssemblies $pluginTestDll -TypeDefinition @'
using System;
using System.Threading;
using System.Threading.Tasks;
using Axisnetextr;
public static class PerformanceQueueTest {
 public static void Run() {
  var queue=new SlicingValidationQueue();
  var gates=new TaskCompletionSource<P1ValidationArtifact>[4];
  int started=0, finished=0, active=0, peak=0;
  for(int i=0;i<4;i++) {
   gates[i]=new TaskCompletionSource<P1ValidationArtifact>();
   int index=i;
   queue.Add(async () => {
    int current=Interlocked.Increment(ref active);
    int old;
    do { old=peak; if(old>=current)break; } while(Interlocked.CompareExchange(ref peak,current,old)!=old);
    Interlocked.Increment(ref started);
    try { return await gates[index].Task.ConfigureAwait(false); }
    finally { Interlocked.Decrement(ref active);Interlocked.Increment(ref finished); }
   });
  }
  if(started!=2)throw new Exception("Initial concurrency should be exactly two");
  var completion=queue.CompleteAsync();
  if(completion.IsCompleted)throw new Exception("Returned before validation finished");
  gates[0].SetResult(new P1ValidationArtifact {IsFeasible=false,AuditId="rejected-fixture"});
  gates[1].SetException(new Exception("offline-fixture"));
  if(!SpinWait.SpinUntil(()=>Volatile.Read(ref started)==4,5000))throw new Exception("Queue stalled after failure");
  if(completion.IsCompleted)throw new Exception("Failed without draining other requests");
  gates[2].SetResult(new P1ValidationArtifact {IsFeasible=true});
  gates[3].SetResult(new P1ValidationArtifact {IsFeasible=true});
  try {completion.GetAwaiter().GetResult();throw new Exception("Failed validation accepted");}
  catch(InvalidOperationException ex) {
   if(!ex.Message.Contains("rejected-fixture")||!ex.Message.Contains("offline-fixture"))throw;
  }
  if(peak!=2||finished!=4||active!=0)throw new Exception("Concurrency bound or drain failed");
  queue.CompleteAsync().GetAwaiter().GetResult();
  queue.Add(()=>Task.FromResult(new P1ValidationArtifact {IsFeasible=true}));
  queue.CompleteAsync().GetAwaiter().GetResult();
 }
}
'@
[PerformanceQueueTest]::Run()
'PASS P1 maximum concurrency two; waits for all; rejects infeasible and exception; successful queue accepted'
