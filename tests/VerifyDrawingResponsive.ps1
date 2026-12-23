$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$p=[Axisnetextr.RebarProject]::new()
$taskSource=[Threading.Tasks.TaskCompletionSource[string]]::new()
$action=[Func[Axisnetextr.RebarProject,string,Action[string],Threading.Tasks.Task[string]]]{param($project,$floor,$progress) $progress.Invoke('test pending');return $taskSource.Task}
$window=[Axisnetextr.RebarWorkbenchWindow]::new($p,$null,$null,$null,$null,$action)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$type=$window.GetType();$busy=$type.GetField('busy',$flags);$shell=$type.GetField('shell',$flags)
$type.GetMethod('GenerateNativeDrawings',$flags).Invoke($window,@())|Out-Null
$frame=[Windows.Threading.DispatcherFrame]::new();$ticks=0
$timer=[Windows.Threading.DispatcherTimer]::new();$timer.Interval=[TimeSpan]::FromMilliseconds(30)
$timer.Add_Tick({
 $script:ticks++
 if($script:ticks -eq 3){
  if(-not $busy.GetValue($window) -or $shell.GetValue($window).IsEnabled){throw 'Generation did not remain busy during asynchronous preparation'}
  $taskSource.SetResult('test completed')
 }
 if($script:ticks -gt 3 -and -not $busy.GetValue($window)){$frame.Continue=$false}
 if($script:ticks -gt 100){$frame.Continue=$false}
})
$timer.Start();[Windows.Threading.Dispatcher]::PushFrame($frame);$timer.Stop()
if($busy.GetValue($window) -or -not $shell.GetValue($window).IsEnabled){throw 'UI not restored after asynchronous completion'}
if($ticks -lt 4){throw 'Dispatcher did not tick during generation'}
$feedback=$type.GetField('feedback',$flags).GetValue($window).Text
if($feedback -notlike '*test completed*'){throw "Completion result missing: $feedback"}
'PASS dispatcher responds while generation awaits, reentry disabled and UI restored on completion'