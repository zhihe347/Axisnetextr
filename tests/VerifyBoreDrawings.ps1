param([string]$PluginDll,[string]$Artifacts,[string]$Nodes,[switch]$Baseline)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$env:EASYBIM_TEST_ARTIFACTS=$Artifacts
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
[void][IO.Directory]::CreateDirectory($Artifacts)

$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$api=[Axisnetextr.RebarNativeDrawings]
$detect=$api.GetMethod("NativeBores",$static)
$find=$api.GetMethod("BoreSectionPoint",$static)
$dict=[Collections.Generic.Dictionary[string,Collections.Generic.List[double[]]]]
$stock=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText((Join-Path $Nodes "stock.json")),$dict)
$shapes=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText((Join-Path $Nodes "bodies.json")),$dict)
$uid=$stock.Keys|Where-Object {
  $x=$stock[$_]|ForEach-Object {$_[0];$_[3];$_[6]}
  $y=$stock[$_]|ForEach-Object {$_[1];$_[4];$_[7]}
  [Math]::Abs(($x|Measure-Object -Minimum).Minimum-110) -lt .01 -and [Math]::Abs(($x|Measure-Object -Maximum).Maximum-3495) -lt .01 -and [Math]::Abs(($y|Measure-Object -Maximum).Maximum-100) -lt .01
}|Select-Object -First 1
if(!$uid){throw 'Fixture panel not found.'}
$mesh=[Collections.Generic.List[double[]]]::new()
$local=[Collections.Generic.List[double[][]]]::new()
foreach($t in $shapes[$uid]){
  $triangle=[double[][]]::new(3)
  for($i=0;$i -lt 9;$i+=3){
    $a=$t[$i];$b=$t[$i+1];$h=$t[$i+2]
    $t[$i]=$a-110;$t[$i+1]=$h+50;$t[$i+2]=100-$b
    $triangle[$i/3]=[double[]]@($t[$i],$t[$i+1],$t[$i+2])
  }
  $mesh.Add($t)
  $local.Add($triangle)
}
$cut=@(90,1216.6666667)
if(!$Baseline){
  $holes=$detect.Invoke($null,(,$local))
  $cut=$find.Invoke($null,[object[]]@($local,90.0,1216.6666667))
  Assert-Design ($holes.Count -eq 8) 'Two hole columns and four rows recovered from the cut wall'
  Assert-Design ([Math]::Abs($cut[0]-70) -lt .001 -and [Math]::Abs([Math]::Abs($cut[1]-1216.6666667)-47.5) -lt .001) 'Both section lines cross a bore axis'
}
$side=[Axisnetextr.RebarNativeDrawings+Sheet]::new()
$sec=[Axisnetextr.RebarNativeDrawings+Sheet]::new()
[Axisnetextr.RebarNativeDrawings]::ProjectSurface($side,$mesh,2,0,0,$false)
[Axisnetextr.RebarNativeDrawings]::DrawMeshSection($sec,$mesh,0,$cut[0],0,0)
$stats=@{}
foreach($key in @("side","section")){
 $sheet=if($key -eq "side"){$side}else{$sec}
 [IO.File]::WriteAllText((Join-Path $Artifacts "$key.json"),[Newtonsoft.Json.JsonConvert]::SerializeObject($sheet.Items))
 $band=@($sheet.Items|Where-Object { [Math]::Abs($_.X-100)+[Math]::Abs($_.X2-100) -ge 1 -and ($_.X-100)*($_.X2-100) -le 0 -and $_.Y -gt 1150 -and $_.Y -lt 1188 })
 $levels=@($band|ForEach-Object {[Math]::Round($_.Y,3)}|Sort-Object -Unique)
 $stats[$key]=$levels
 "$key at mid-thickness $($levels -join ', ')"
}
if(!$Baseline){
 foreach($k in $stats.Keys){
  $val=$stats[$k]
  Assert-Design ($val.Count -eq 2 -and [Math]::Abs($val[0]-1159.166667) -lt .001 -and [Math]::Abs($val[1]-1179.166667) -lt .001) "Only two true bore edges in $k"
 }
 Assert-Design (@($side.Items|Where-Object {$_.Y -gt 1150 -and $_.Y -lt 1188 -and ($_.X-100)*($_.X2-100) -lt 0 -and $_.Hidden}).Count -eq 2) 'The covered bore carries dashed hidden lines'
}
