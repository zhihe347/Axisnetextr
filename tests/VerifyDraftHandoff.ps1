param([string]$PluginDll,[string]$Artifacts,[string]$Drawing,[string]$Draft)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
function Read-Project([string]$path){
 return [Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($path),[Axisnetextr.ArchitecturalProject])
}
function Invoke-Internal($obj,[string]$name,[object[]]$items=@()){
 $m=$obj.GetType().GetMethod($name,$flags)
 if(!$m){throw "Missing method $name"}
 return $m.Invoke($obj,$items)
}

function Set-TestWindow($view){
 $view.WindowStartupLocation=[Windows.WindowStartupLocation]::Manual
 $view.ShowInTaskbar=$false
 $view.ShowActivated=$false
 $view.Left=-30000
 $view.Top=-30000
 $view.Opacity=0
}
$windowApi=$backend.GetType('Axisnetextr.WorkflowWindows')
$static=[Reflection.BindingFlags]'NonPublic,Static'

$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$testProject=Read-Project $Drawing
$ws=$testProject.Structure
[Axisnetextr.WorkflowProjectFiles]::Remember($testProject,(Join-Path $Artifacts 'handoff.json'))
$next=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($Draft),[Axisnetextr.ArrangementScheme])
$before=[Axisnetextr.ArrangementEngine]::Stamp($next)
$old=[Axisnetextr.ArrangementEngine]::Stamp($ws.Schemes[0])
$ws.Schemes.Add($next)
$ws.SelectedId=$next.Id
# Force a stale previous view even if the caller has not supplied one.
if(!$ws.Session){$ws.Session=[Axisnetextr.ArrangementViewState]::new()}
$ws.Session.SchemeId=$ws.Schemes[0].Id
$ws.Session.Scale=0.03
$script:returned=0
$script:dismissed=0
$root=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
Set-TestWindow $root
$root.Show()
$method=$windowApi.GetMethod('ShowChild',$static)
try {
 foreach($pass in 'normal','cancelled','partition'){
  $editor=[Axisnetextr.ArrangementWorkbench]::new($null,$testProject)
  Set-TestWindow $editor
  $editor.GetType().GetProperty('FromPartition',$flags).SetValue($editor,$true)
  $callback=[Action]{
   if(!$root.Content.IsEnabled){throw 'Slicing controls not restored'}
   if($editor.GetType().GetProperty('PartitionRequested',$flags).GetValue($editor)){$script:returned++}
   else{$script:dismissed++}
  }
  $method.Invoke($null,[object[]]@($root,$editor,$callback))
  $editor.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
  $current=Read-Field $editor 'scheme'
  Assert-Design ($editor.IsLoaded -and $current.Id -eq $next.Id -and $ws.SelectedId -eq $next.Id) "Loaded editor keeps the reviewed draft during $pass"
  Assert-Design ([Axisnetextr.ArrangementEngine]::Stamp($current) -eq $before) "Automatic slab directions match the tested draft during $pass"
  if($pass -eq 'cancelled'){
   $doNotClose=[ComponentModel.CancelEventHandler]{param($view,$ev) $ev.Cancel=$true}
   $editor.add_Closing($doNotClose)
   Invoke-Internal $editor 'CloseForPartition'
   $editor.remove_Closing($doNotClose)
   Assert-Design ($editor.IsVisible -and !$editor.GetType().GetProperty('PartitionRequested',$flags).GetValue($editor) -and $script:returned -eq 0) 'Cancelled close clears the pending handoff'
  }
  if($pass -eq 'partition'){Invoke-Internal $editor 'CloseForPartition'}
  else{$editor.Close()}
  Assert-Design (!$editor.IsVisible -and $root.Content.IsEnabled -and $script:returned -eq ([int]($pass -eq 'partition'))) "Only an explicit return requests a calculation during $pass"
 }
 Assert-Design ($script:dismissed -eq 2 -and $script:returned -eq 1) 'Exactly one return to partition, no calculation on dismissal'
 Assert-Design ([Axisnetextr.ArrangementEngine]::Stamp($ws.Schemes[0]) -eq $old) 'Original scheme unchanged by the draft view lifecycle'
}finally{
 if($editor -and $editor.IsVisible){$editor.Close()}
 if($root.IsVisible){$root.Close()}
}
