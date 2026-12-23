$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$type=[Axisnetextr.PlugIn_SlicingPanel].Assembly.GetType('Axisnetextr.SlicingCancelableService')
$task=$type.GetMethod('Ensure',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@([Threading.CancellationToken]::None))
$task.GetAwaiter().GetResult()
$health=Invoke-RestMethod 'http://127.0.0.1:18084/health'
if($health.protocol -ne 'easybim-cancel-v1'){throw 'Wrong cancellation service'}
$id=[Guid]::NewGuid().ToString('N')
$task=$type.GetMethod('Cancel',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($id))
if(-not $task.GetAwaiter().GetResult()){throw 'C# cancel acknowledgement failed'}
'PASS hidden service startup, health protocol and C# cancellation acknowledgement'
