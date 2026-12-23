param([string]$PluginDll,[string]$Artifacts,[string]$Archive,[int]$Limit=2,[switch]$Solve)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$env:EASYBIM_TEST_ARTIFACTS=$Artifacts
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
[void][IO.Directory]::CreateDirectory($Artifacts)

$rr=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyPartitionReview.ps1'))
Invoke-Expression $rr.Substring($rr.IndexOf('$dispatch='),$rr.IndexOf('function New-ReviewFixture')-$rr.IndexOf('$dispatch='))
$static=[Reflection.BindingFlags]'Static,Public,NonPublic'
$src=$request['source']
$profile=$src['project_conditions'].ToObject([Axisnetextr.SlicingCostProfile])
function Descendants($element){
 if($element -isnot [Windows.DependencyObject]){return}
 if($element -is [Windows.Controls.ComboBox]){$element;return}
 foreach($c in [Windows.LogicalTreeHelper]::GetChildren($element)){ Descendants $c }
}
$ctor=[Axisnetextr.SlicingCostSettingsWindow].GetConstructors($flags)|Where-Object {$_.GetParameters().Length -eq 4}|Select-Object -First 1
foreach($op in @("weighted_partition","weight_grid")){
 $w=$ctor.Invoke([object[]]@($profile,$true,$src,$op))
 $box=Descendants $w.Content|Where-Object Name -eq wallRemainderLimit|Select-Object -First 1
 Assert-Design ($box -and $box.SelectedItem -eq 4) "$op retains the old default"
 $box.SelectedItem=$Limit
 $change=$w.Profile.PartitionTargets
 Assert-Design ($change.WallRemainderLimit -eq $Limit -and $profile.PartitionTargets.WallRemainderLimit -eq 4) 'Choice only changes the edit copy'
 Save-View $w "$op-$Limit" 988 720
 $w.Close()
}
$profile.PartitionTargets.WallRemainderLimit=$Limit
$src['project_conditions']['PartitionTargets']['WallRemainderLimit']=[Newtonsoft.Json.Linq.JValue]::new([long]$Limit)
$param=$request["engineering_parameters"]
$panel=[Axisnetextr.PlugIn_SlicingPanel]
$panel.GetMethod('AddPartitionWeightControls',$static).Invoke($null,[object[]]@($src,$param,'weighted_partition',$true,$profile.PartitionTargets))
Assert-Design ($param['weight_grid_controls']['wall_exception_limit'].ToString() -eq [string]$Limit) 'Chosen limit reaches the weighted solver'
$old=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive "result.json")))
$validate=[Axisnetextr.ConstraintModelApplication].GetMethod('BuildFirstPartitionPreviewPlan',$static)
$denied=$false
try{$validate.Invoke($null,[object[]]@($src,$old['result']['partition_previews'][0]))|Out-Null}catch{$denied=$_.Exception.ToString().Contains('余尺板上限')}
Assert-Design $denied 'Original result with a different wall budget cannot be reused'
if(!$Solve){return}
$services=(Resolve-Path (Join-Path $PSScriptRoot '..\..\development\complete-constraints\services')).Path
$runner=$backend.GetType('Axisnetextr.CompleteConstraintRunner')
$python=$runner.GetMethod('FindPython',$static).Invoke($null,[object[]]@($services,$true))
$gateway=$backend.GetType('Axisnetextr.CompleteNativeDetailGateway').GetMethod('CreateTrialGateway',$static).Invoke($null,[object[]]@($src,$dispatch,$profile,$true,$verify))
$exec=$runner.GetMethod('RunWithBackgroundGatewayAsync',$static)
$task=$exec.Invoke($null,[object[]]@($python,$services,$Artifacts,$src,$request['generation_settings'],$param,'weight_grid',[double]1200,$gateway,[Threading.CancellationToken]::None,$null,$null,$null,$null))
Read-ReviewTask $task|Out-Null
$report=$task.GetAwaiter().GetResult()
$res=$report['result']
$status=$res['status'].ToString()
"Limit $Limit status $status"
if($Limit -eq 1){
 Assert-Design ($status -eq 'weight_grid_candidate_paths_unavailable' -and $res['preparation']['issues'].Count -eq 3) 'One per wall identifies three constrained runs'
}else{
 Assert-Design ($status -eq 'fixed_weight_available' -and $res['partition_previews'].Count -gt 0) 'Weighted result returned'
 foreach($item in $res['partition_previews']){
  $shape=$item["geometry_result"]
  $verified=$validate.Invoke($null,[object[]]@($src,$item))
  $rows=[Axisnetextr.WallWidthRow].GetMethod('Read',$static).Invoke($null,[object[]]@($src,$shape))
  $residual=@($rows|Where-Object Remainder)
  $max=($residual|Group-Object Wall|Sort-Object Count -Descending)[0].Count
  Assert-Design ($max -le $Limit -and $verified.Panels.Count -gt 0) "Read-back validated. Off module $($residual.Count), maximum $max on a continuous wall"
 }
}
