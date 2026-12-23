param([string]$PluginDll,[string]$Artifacts,[string]$Drawing,[string]$Archive,[string]$Suggest,[switch]$Solve,[switch]$Window,[switch]$CompareScopes,[switch]$Manual)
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
$session=$sessionType.GetConstructors($flags)[0].Invoke([object[]]@($model,$true,$true))
if($Suggest){
 $response=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($Suggest))
 $proposal=Invoke-Internal $session 'Read' (,$response)
}else{
 $t=Invoke-Internal $session 'Search' @($serviceRoot,$Artifacts,$true,[Threading.CancellationToken]::None,$null)
 $proposal=Read-ReviewTask $t
}
"Status=$($proposal.Status) / $($proposal.Edits.Count) edits"
foreach($o in $proposal.Edits){"$($o.Subject) / $($o.Description) / $($o.Position) / $($o.Movement)"}
Assert-Design ($proposal.Status -eq 'compatible' -and $proposal.Edits.Count -gt 0) 'Junctions agree across adjoining walls'
$trial=Invoke-Internal $session 'Trial' (,$proposal.Edits)
$copy=$trial.Source
Write-LocalJson 'placement-trial.json' $copy
Write-LocalJson 'adjusted-scheme.json' $trial.Draft
Assert-Design ($intact -ceq [Newtonsoft.Json.JsonConvert]::SerializeObject($p)) 'No change to original architecture, scheme or active bindings'
Assert-Design ($trial.Draft.Id -ne $model.Scheme.Id -and !$trial.Draft.ConfirmedStamp -and !$trial.Draft.AdjustmentsAccepted) 'Separate unconfirmed draft with review history'
Assert-Design ($trial.Fingerprint -ne $model.Fingerprint) 'The new trial has a separate model fingerprint'
$profile=$src['project_conditions'].ToObject([Axisnetextr.SlicingCostProfile])
$review=$ctor.Invoke([object[]]@($serviceRoot,$Artifacts,$src,$raw,$profile,'weighted_partition',$true,$false,$dispatch,$verify))

if($Window){
 $wt=$backend.GetType('Axisnetextr.PlacementWindow')
 $wallIssues=[Axisnetextr.PlugIn_SlicingPanel].GetMethod('BlockedWallCount',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,[object[]]@($raw,$src,'weighted_partition'))
 Assert-Design ($wallIssues -eq $proposal.Problems.Count) 'Count merged wall units once, not raw diagnostic rows'
 $dialog=$wt.GetConstructors($flags)[0].Invoke([object[]]@($model,$session,$serviceRoot,$Artifacts,'三目标加权 40% / 20% / 40%',$verify,[int]$wallIssues))
 Invoke-Internal $dialog 'Present' (,$proposal)
 $dt=Read-Field $dialog 'table'
 foreach($row in @($dt.Items)){
  $dt.SelectedItem=$row
  $selection=(Read-Field $row 'Edit')
  Save-View $dialog ("adjust-"+$selection.Kind+'-'+$dt.SelectedIndex) 1160 712
 }
 $dt.SelectedIndex=0
 Save-View $dialog 'adjust-small' 902 574
 $panel=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
 $panel.GetType().GetMethod('ReportFeedback',$flags).Invoke($panel,[object[]]@($src,$raw,'weighted_partition'))
 Save-View $panel 'action' 1178 738
 $button=Read-Field $panel 'btnLayoutFeedback'
 Assert-Design ($button.Content -match $wallIssues.ToString() -and $button.IsEnabled -and $button.Visibility -eq 'Visible') 'Blocked partition offers adjustment at calculation footer'
 Assert-Design ((Read-Field $panel 'btnSlabReview').Visibility -eq 'Collapsed') 'A wall-only failure has no second review action'
 $mixed=$raw.DeepClone()
 $slab=@($src['source_elements'] | Where-Object {$_['Kind'].ToString() -eq 'slab'})[0]
 $mixed['preparation']['issues'].Add([Newtonsoft.Json.Linq.JObject]::Parse(('{"reason":"no_compact_geometry_path","source_ids":["'+$slab['Id'].ToString()+'"]}')))
 $panel.GetType().GetMethod('ReportFeedback',$flags).Invoke($panel,[object[]]@($src,$mixed,'weighted_partition'))
 Assert-Design ((Read-Field $panel 'btnSlabReview').Visibility -eq 'Visible') 'Separate slab navigation remains available for a mixed failure'
 $panel.Close()
 if($Manual){
  $wt.GetField('Calculation',$flags).SetValue($dialog,$review)
  $shift=Read-Field $dialog 'shiftBox'
  $location=Read-Field $dialog 'locationBox'
  $baseFingerprint=$trial.Fingerprint
  $shift.Text='-'
  Assert-Design (!(Read-Field $dialog 'calculate').IsEnabled) 'Partial number invalidates a trial'
  $shift.Text='99999'
  Assert-Design (!(Read-Field $dialog 'calculate').IsEnabled) 'Opening outside the wall cannot be submitted'
  $dt.SelectedIndex=6
  $location.Text='-720.5'
  Assert-Design ($shift.Text -eq '-20.5' -and [Math]::Abs($proposal.Edits[6].After-610.5) -lt .0001) 'Wall end uses its own vertex and a signed extension'
  Save-View $dialog 'manual-end' 1140 724
  Invoke-Internal $dialog 'RestoreValue'
  $dt.SelectedIndex=7
  $shift.Text='20'
  Assert-Design ($location.Text -eq '5420' -and [Math]::Abs($proposal.Edits[7].After-1810) -lt .0001) 'A manual junction keeps its coupled wall and slab targets'
  Save-View $dialog 'manual-junction' 1140 724
  $dt.SelectedIndex=0
  Assert-Design ($shift.Text -eq '99999' -and !(Read-Field $dialog 'calculate').IsEnabled) 'Invalid value retained across row changes'
  $location.Text='2630'
  Assert-Design ($shift.Text -eq '-350' -and [Math]::Abs($proposal.Edits[0].After-410) -lt .0001) 'Opening coordinate, shift and clearance agree'
  $moved=Invoke-Internal $session 'Trial' (,$proposal.Edits)
  Assert-Design ($moved.Fingerprint -ne $baseFingerprint) 'Edited junction and opening create a fresh trial'
  $dt.SelectedIndex=7
  $shift.Text='-2500'
  Assert-Design (!(Read-Field $dialog 'calculate').IsEnabled) 'Junction cannot reverse a continuous wall'
  Invoke-Internal $dialog 'RestoreValue'
  $dt.SelectedIndex=0
  Invoke-Internal $dialog 'RestoreValue'
  Assert-Design ((Invoke-Internal $session 'Trial' (,$proposal.Edits)).Fingerprint -eq $baseFingerprint) 'Reset restores exact original offsets'
  $shift.Text='-350'
  $trial=Invoke-Internal $session 'Trial' (,$proposal.Edits)
  $copy=$trial.Source
  Write-LocalJson 'manual-trial.json' $copy
  Assert-Design ($trial.Fingerprint -ne $baseFingerprint -and $trial.Draft.AdjustmentNote.Contains('手动')) 'Manual value reaches the actual solver input and draft note'
  Save-View $dialog 'manual-opening' 1140 724
 }
 if($CompareScopes){
  $partial=$sessionType.GetConstructors($flags)[0].Invoke([object[]]@($model,$true,$true))
  $local=Read-ReviewTask (Invoke-Internal $partial 'Search' @($serviceRoot,$Artifacts,$false,[Threading.CancellationToken]::None,$null))
  Assert-Design ($local.Status -eq 'local' -and @($local.Edits|Where-Object Kind -ne 'opening').Count -eq 0 -and $local.Remaining.Count -gt 0) 'Opening-only search leaves the short wall unresolved and changes no structure'
  $limited=$wt.GetConstructors($flags)[0].Invoke([object[]]@($model,$partial,$serviceRoot,$Artifacts,'三目标加权 40% / 20% / 40%',$verify,[int]$wallIssues))
  $wt.GetField('allowStructure',$flags).SetValue($limited,$false)
  Invoke-Internal $limited 'Present' (,$local)
  Save-View $limited 'openings-only' 1160 712
  $notice=(Read-Field $limited 'summary').Text
  $notice
  Assert-Design ($notice -match '10 mm' -and $notice -match '墙 4' -and !(Read-Field $limited 'accept').IsEnabled) 'Residual wall and exact deficit are visible with no draft approval'
  $limited.Close()
 }
}

if($Solve){
 $job=$rt.GetMethod('Review',$flags).Invoke($review,[object[]]@($copy,[Threading.CancellationToken]::None,$null))
 $out=Read-ReviewTask $job
 Assert-Design ($rt.GetProperty('BaselineRuns',$flags).GetValue($review) -eq 0) 'Weighted rerun reuses the failed baseline' 
 $out.GetType().GetField('Summary',$flags).GetValue($out)
 $report=$rt.GetProperty('Report',$flags).GetValue($review)
 if($report){$report['result']['status'].ToString()}
 $approved=$rt.GetProperty('Approved',$flags).GetValue($review)
 Assert-Design ($approved -eq $trial.Fingerprint) 'Approved selection matches exact adjusted geometry'
 $again=Invoke-Internal $session 'Trial' (,$proposal.Edits)
 $rt.GetMethod('RequireDraft',$flags).Invoke($review,[object[]]@($approved,$again.Source))
 Assert-Design ($intact -ceq [Newtonsoft.Json.JsonConvert]::SerializeObject($p)) 'Weighted calculation runs on detached geometry'
 $mismatch=$again.Source.DeepClone()
 $mismatch['slab_support_snapshots']=[Newtonsoft.Json.Linq.JObject]::new()
 $rejected=$false
 try{$rt.GetMethod('RequireDraft',$flags).Invoke($review,[object[]]@($approved,$mismatch))}catch{$rejected=$_.Exception.GetBaseException().Message -match '支承'}
 Assert-Design $rejected 'Modified support records cannot use the approved geometry fingerprint'
 $rejected=$false
 try{$rt.GetMethod('RequireReviewed',$flags).Invoke($review,[object[]]@($approved,$again.Source))}catch{$rejected=$true}
 Assert-Design $rejected 'The verified draft does not grant live write permission'


 if($Window){
  $wt.GetField('Calculation',$flags).SetValue($dialog,$review)
  Invoke-Internal $dialog 'Reviewed' (,$out)
  Save-View $dialog 'adjust-verified' 1160 712
  Assert-Design ((Read-Field $dialog 'accept').IsEnabled) 'Only a reviewed result can produce a draft'
  if ($Manual){
    $location.Text='2620'
    Assert-Design ((Read-Field $dialog 'accept').IsEnabled -and !$($wt.GetField('approved',$flags).GetValue($dialog))) 'Editing a value clears the approval and allows a new checked draft'
    $altered=Invoke-Internal $session 'Trial' (,$proposal.Edits)
    $rejected=$false
    try{$rt.GetMethod('RequireDraft',$flags).Invoke($review,[object[]]@($approved,$altered.Source))}catch{$rejected=$true}
    Assert-Design $rejected 'Changed dimensions cannot reuse any prior approval'
    $location.Text='2630'
    Invoke-Internal $dialog 'Reviewed' (,$out)
  }
  $dt.Items[0].Chosen=$false
  Assert-Design ((Read-Field $dialog 'accept').IsEnabled -and !$($wt.GetField('approved',$flags).GetValue($dialog))) 'Changing one selection invalidates the ready draft'
  $dt.Items[0].Chosen=$true
  Invoke-Internal $dialog 'Reviewed' (,$out)
  Invoke-Internal $dialog 'Accept'
  $created=$wt.GetProperty('AcceptedDraft',$flags).GetValue($dialog)
  if(!$created){throw ('Draft was not returned. '+(Read-Field $dialog 'progress').Text)}
  Assert-Design ($null -ne $created -and $created.Id -ne $model.Scheme.Id) 'Approval creates a separate editable scheme'
  $expected=[Axisnetextr.ArrangementEngine]::Stamp($created)
  $p.Structure.Schemes.Add($created)
  $p.Structure.SelectedId=$created.Id
  $saved=[Newtonsoft.Json.JsonConvert]::SerializeObject($p)
  $roundtrip=[Newtonsoft.Json.JsonConvert]::DeserializeObject($saved,[Axisnetextr.ArchitecturalProject])
  $last=$roundtrip.Structure.Schemes[$roundtrip.Structure.Schemes.Count-1]
  Assert-Design ($expected -eq [Axisnetextr.ArrangementEngine]::Stamp($last)) 'Opening adjustments survive save and reopen'
  $editor=[Axisnetextr.ArrangementWorkbench]::new($null,$roundtrip)
  Save-View $editor 'draft' 1312 794
  $seen=0
  foreach($m in $last.Members){
   if(!$m.OpeningOffsets){continue}
   $seen+=$m.OpeningOffsets.Count
   $o=[Axisnetextr.ArrangementEngine]::Openings($roundtrip,$m)
   foreach($h in $o){
    if(!$m.OpeningOffsets.ContainsKey($h.Id)){continue}
    $baseHole=$roundtrip.Items | Where-Object Id -eq $h.Id
    if($baseHole.Coordinates -eq $h.Coordinates -or $baseHole.Width -ne $h.Width -or $baseHole.Height -ne $h.Height -or $baseHole.Sill -ne $h.Sill){throw "Incorrect adjusted hole"}
   }
  }
  Assert-Design ($seen -eq @($proposal.Edits|Where-Object Kind -eq 'opening').Count) 'Draft uses adjusted openings with unchanged width, height and sill'
 }

}
