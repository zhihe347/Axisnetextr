param([string]$PluginDll,[string]$Artifacts,[string]$Drawing,[string]$Archive,[string]$Suggestion,[switch]$Preview,[switch]$Manual,[switch]$CheckHeight,[switch]$InvalidSelection)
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
 return ,$m.Invoke($obj,$items)
}

$rr=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyPartitionReview.ps1'))
Invoke-Expression $rr.Substring($rr.IndexOf('$dispatch='),$rr.IndexOf('function New-ReviewFixture')-$rr.IndexOf('$dispatch='))
$serviceRoot=(Resolve-Path (Join-Path $PSScriptRoot '..\..\services')).Path
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Write-LocalJson($name,$object) {
 $json=[Newtonsoft.Json.JsonConvert]::SerializeObject($object,[Newtonsoft.Json.Formatting]::Indented)
 [IO.File]::WriteAllText((Join-Path $Artifacts $name),$json,[Text.Encoding]::UTF8)
}
$p=Read-Project $Drawing
$intact=[Newtonsoft.Json.JsonConvert]::SerializeObject($p)
$src=$request['source']
$raw=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'result.json')))['result']
$model=[Axisnetextr.LayoutFeedbackSource]::Read($p,$src,$raw)
Assert-Design (!$model.Live -and !$model.Blocked) 'Restore the matched edit context without rewriting the saved scheme'
$sessionType=$backend.GetType('Axisnetextr.PlacementReview')
$waive=!$CheckHeight
$session=$sessionType.GetConstructors($flags)[0].Invoke([object[]]@($model,$true,$waive))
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


$profile=$src['project_conditions'].ToObject([Axisnetextr.SlicingCostProfile])
$root=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$footer=Read-Field $root 'btnLayoutFeedback'
$board=Read-Field $root 'btnSlabReview'
Assert-Design ($footer.Visibility -eq 'Collapsed' -and $board.Visibility -eq 'Collapsed') 'No placement or slab detour before partition'
if(!$Suggestion){
  $probe=$ctor.Invoke([object[]]@($serviceRoot,$Artifacts,$src,$raw,$profile,'weighted_partition',$waive,$false,$dispatch,$verify))
  $parameters=$request['engineering_parameters'].DeepClone()
  (Read-Field $root '_skipWeightedJunctionHeightCheck').IsChecked=$waive
  $parameters['weight_grid_controls']['skip_junction_height_check']=[Newtonsoft.Json.Linq.JToken]::FromObject($waive)
  $src['junction_height_check_waived']=[Newtonsoft.Json.Linq.JToken]::FromObject($waive)
  Invoke-Internal $root 'IncludePlacementRequest' @($p,$src,$parameters,$waive)
  Assert-Design ($parameters['placement_request'] -and $parameters['placement_request']['allow_structure'].ToString() -eq 'True') 'Native lock and scope request is attached to the first solve'
  Assert-Design ([Newtonsoft.Json.Linq.JToken]::DeepEquals($parameters['placement_request'],(Invoke-Internal $session 'Request' @($true)))) 'Captured and matched native lock sets agree'
  $gateway=[Func[Newtonsoft.Json.Linq.JObject,Newtonsoft.Json.Linq.JObject]]{param($packet)throw 'No pricing call expected for a blocked geometry'}
  $task=[Axisnetextr.CompleteConstraintRunner]::RunAsync((Read-Field $probe 'python'),(Read-Field $probe 'services'),$Artifacts,$src,$request['generation_settings'],$parameters,'weight_grid',[double]120,$gateway,$dispatch,[Threading.CancellationToken]::None,$null)
  Read-ReviewTask $task | Out-Null
  $fresh=$task.Result
  $raw=$fresh['result']
  Assert-Design ($raw['status'].ToString() -eq 'weight_grid_candidate_paths_unavailable' -and $raw['placement_suggestion']['status'].ToString() -eq 'compatible') 'Original run embeds actionable placement suggestions'
  $root.GetType().GetField('_integerRunReport',$flags).SetValue($root,$fresh)
  $root.GetType().GetField('_integerProfile',$flags).SetValue($root,$profile)
  Invoke-Internal $root 'SetIntegerBusy' @($true)
  Invoke-Internal $root 'PresentIntegerResult' @($src,'weighted_partition',$null,$false,$false,$false,$null)
  Invoke-Internal $root 'SetIntegerBusy' @($false)
  Invoke-Internal $root 'ShowSelectedCost'
  Save-View $root 'partition' 1178 738
  $suggestions=Read-Field $root 'gridPlacement'
  Assert-Design ($suggestions.Items.Count -eq 8 -and $suggestions.Items[0].Subject -match 'M0922') 'Issue list retains the actual source labels'
  Assert-Design ($suggestions.Columns[1].ActualWidth -ge 170 -and $suggestions.Columns[4].ActualWidth -ge 206) 'Readable member and position columns'
  $suggestions.SelectedIndex=6
  Assert-Design ($board.Visibility -eq 'Collapsed' -and $footer.Visibility -eq 'Visible' -and $footer.IsEnabled -and $footer.Content -match '调整布置.+5' -and (Read-Field $root 'txtState').Text -match '8') 'End of solve and selection refresh retain the right command'
  $wt=$backend.GetType('Axisnetextr.PlacementWindow')
  $legacy=$wt.GetConstructors($flags)[0].Invoke([object[]]@($model,$session,$serviceRoot,$Artifacts,'加权划分',$verify,[int]5))
  Set-TestWindow $legacy
  $legacy.Show()
  Assert-Design (!(Read-Field $legacy 'active') -and (Read-Field $legacy 'calculate').Content -eq '查找建议') 'Legacy records open without an automatic recalculation'
  $legacy.Close()
}
$calculation=$ctor.Invoke([object[]]@($serviceRoot,$Artifacts,$src,$raw,$profile,'weighted_partition',$waive,$false,$dispatch,$verify))
$wt=$backend.GetType('Axisnetextr.PlacementWindow')
$failures=[Axisnetextr.PlugIn_SlicingPanel].GetMethod('BlockedWallCount',$static).Invoke($null,[object[]]@($raw,$src,'weighted_partition'))
$dialog=$wt.GetConstructors($flags)[0].Invoke([object[]]@($model,$session,$serviceRoot,$Artifacts,'三目标加权 40% / 20% / 40%',$verify,[int]$failures))
$wt.GetField('Calculation',$flags).SetValue($dialog,$calculation)
$cached=$raw['placement_suggestion']
if($Suggestion){$cached=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($Suggestion))}
if(!$cached){throw 'Expected the original partition to include placement suggestions'}
$copy=$cached.DeepClone()
$unrelated=$cached.DeepClone()
$unrelated['wall_exception_limit']=[Newtonsoft.Json.Linq.JToken]::FromObject(1)
Assert-Design ($null -eq (Invoke-Internal $session 'FromPartition' (,$unrelated))) 'Reject a placement record from a different wall rule'
$unrelated=$cached.DeepClone()
$unrelated['locked_ids'].Add([Newtonsoft.Json.Linq.JToken]::FromObject('different-lock'))
Assert-Design ($null -eq (Invoke-Internal $session 'FromPartition' (,$unrelated))) 'Reject changed member locks'
Invoke-Internal $dialog 'ShowPartitionSuggestions' (,$cached)
function Measure-TrialCount {return @(Get-ChildItem -LiteralPath $Artifacts -Filter input.json -Recurse -File).Count}
$baseCount=Measure-TrialCount
foreach($view in $root,$dialog){Set-TestWindow $view}
$root.Show()
$script:adopted=$null
$completed=[Action]{ $script:adopted=$wt.GetProperty('AcceptedDraft',$flags).GetValue($dialog) }
$stopwatch=[Diagnostics.Stopwatch]::StartNew()
function Wait-Placement {
 $frame=[Windows.Threading.DispatcherFrame]::new()
 $timer=[Windows.Threading.DispatcherTimer]::new()
 $timer.Interval=[TimeSpan]::FromMilliseconds(40)
 $timer.Add_Tick({
  if($null -eq (Read-Field $dialog 'active') -or $stopwatch.Elapsed.TotalSeconds -gt 170){$frame.Continue=$false}
 })
 try {$timer.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$timer.Stop()}
 if($stopwatch.Elapsed.TotalSeconds -gt 170){throw 'Trial timed out'}
}
try {
 $windowApi.GetMethod('ShowChild',$static).Invoke($null,[object[]]@($root,$dialog,$completed))
 $dialog.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
 $table=Read-Field $dialog 'table'
 if(!$Suggestion){
    Invoke-Internal $dialog 'FocusEdit' @($suggestions.SelectedItem.Id)
    Assert-Design ($table.SelectedIndex -eq 6) 'Select a wall end by its stable ID in the adjustment window'
    $table.SelectedIndex=0
 }
 $accept=Read-Field $dialog 'accept'
 Assert-Design ($table.Items.Count -eq 8 -and $accept.IsEnabled) 'Saved placement record displays all eight suggestions immediately'
 Assert-Design (!$($wt.GetField('active',$flags).GetValue($dialog)) -and (Measure-TrialCount) -eq $baseCount) 'Opening the editor runs no search or solve'
 if($InvalidSelection){
   $table.Items[0].Chosen=$false
   $table.SelectedIndex=4
   $accept.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
   Wait-Placement
   $explain=(Read-Field $dialog 'progress').Text
   "$explain / $((Read-Field $dialog 'report').Text)"
   Assert-Design (!$script:adopted -and $dialog.IsVisible -and $explain -match 'M0922' -and $table.SelectedIndex -eq 0) 'A rejected subset focuses the actual omitted opening'
   Assert-Design ((Measure-TrialCount) -eq $baseCount+1 -and $rt.GetProperty('BaselineRuns',$flags).GetValue($calculation) -eq 0) 'Failed selections never run the original domain'
   Save-View $dialog 'rejected' 1176 753
   $table.Items[0].Chosen=$true
   $baseCount=Measure-TrialCount
 }
 if($Manual){(Read-Field $dialog 'locationBox').Text='2630'}
 if($Preview){
   (Read-Field $dialog 'calculate').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
   Wait-Placement
   (Read-Field $dialog 'progress').Text
   (Read-Field $dialog 'report').Text
   Assert-Design ($accept.IsEnabled -and (Read-Field $dialog 'approved') -and (Measure-TrialCount) -eq $baseCount+1) 'One preview verifies the edited input'
 }
 $summary=Read-Field $dialog 'summary'
 # A loaded Window re-applies its native size during UpdateLayout.
 # Capture its entire client area, including the DockPanel margins.
 $dialog.UpdateLayout()
 $desired=$dialog.Content
 $w=[int][Math]::Ceiling($desired.ActualWidth+$desired.Margin.Left+$desired.Margin.Right)
 $h=[int][Math]::Ceiling($desired.ActualHeight+$desired.Margin.Top+$desired.Margin.Bottom)
 Save-View $dialog 'ready' $w $h
 $edge=$accept.TranslatePoint([Windows.Point]::new($accept.ActualWidth,$accept.ActualHeight),$desired)
 Assert-Design ($edge.Y+$desired.Margin.Top -le $h -and $edge.X+$desired.Margin.Left -le $w) "Review footer fits the live client area $w x $h"
 $originalWidth=$dialog.Width
 $originalHeight=$dialog.Height
 $dialog.Width=$dialog.MinWidth
 $dialog.Height=$dialog.MinHeight
 $dialog.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
 $dialog.UpdateLayout()
 $edge=$accept.TranslatePoint([Windows.Point]::new($accept.ActualWidth,$accept.ActualHeight),$desired)
 Assert-Design ($edge.X -le $desired.ActualWidth+1 -and $edge.Y -le $desired.ActualHeight+1) 'Draft button stays inside the minimum review size'
 Save-View $dialog 'ready-small' ([int]$dialog.Width) ([int]$dialog.Height)
 $dialog.Width=$originalWidth
 $dialog.Height=$originalHeight
 $windowApi.GetMethod('ViewModel',$static).Invoke($null,(,$dialog))
 Assert-Design ($root.WindowState -eq 'Minimized') 'Review hides with its owner after solving'
 $windowApi.GetMethod('Restore',$static).Invoke($null,(,$root))
 Assert-Design ($accept.IsEnabled -and $dialog.IsVisible) 'Return to the model and back keeps the reviewed result'
 $accept.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 Wait-Placement
 (Read-Field $dialog 'progress').Text
 (Read-Field $dialog 'report').Text
 Assert-Design ((Measure-TrialCount) -eq $baseCount+1) 'Generate checks only the new geometry and never repeats an approved preview'
 Assert-Design ($rt.GetProperty('BaselineRuns',$flags).GetValue($calculation) -eq 0) 'No redundant solve on original input'
 $result=$rt.GetProperty('Report',$flags).GetValue($calculation)['result']
 Assert-Design ($result['status'].ToString() -eq 'placement_preview_available' -and $result['partition_previews'].Count -eq 0 -and $result['anchors'].Count -eq 0) 'Draft is outside ranked or writeable partitions'
 Assert-Design (($result['junction_height_check'].ToString() -eq 'required') -eq $CheckHeight.IsPresent) 'Active height setting survives the transition'
 Assert-Design ($result['placement_preview']['preliminary_conflicts'].Count -eq 0) 'No unresolved geometry or support conflicts'
 Assert-Design ([Newtonsoft.Json.Linq.JToken]::DeepEquals($copy,$cached)) 'Cached suggestions are immutable across local edits'
 if(!$request['engineering_parameters']['table_types'].Count){
    Assert-Design ($result['placement_preview']['pending_preliminary_modules'].ToString() -match 'production' -and (Read-Field $dialog 'report').Text -match '模台') 'Missing production data remains explicit'
 }
 Assert-Design ($script:adopted -and !$dialog.IsVisible -and $root.Content.IsEnabled) 'The production button returns the new scheme and releases the parent'
 Assert-Design ($intact -ceq [Newtonsoft.Json.JsonConvert]::SerializeObject($p)) 'No model or original project changes while choosing a draft'
 Write-LocalJson 'accepted.json' $script:adopted
 if(!$Suggestion){
   (Read-Field $root '_skipWeightedJunctionHeightCheck').IsChecked=!$waive
   Assert-Design ($board.Visibility -eq 'Collapsed' -and $footer.Visibility -eq 'Collapsed' -and !(Read-Field $root '_integerRunReport')) 'Changing a partition rule clears both feedback entry points and the prior report'
 }
 "Seconds $([Math]::Round($stopwatch.Elapsed.TotalSeconds,1))"
 "Backend $($backend.Location)"
}finally{
 if($dialog.IsVisible){$dialog.Close()}
 if($root.IsVisible){$root.Close()}
}
