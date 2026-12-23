param([string]$PluginDll,[string]$Artifacts,[string]$Archive,[string]$Application,[string]$Parameters,[string]$LegacyPlates)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
# Replay only the creation phase, preserving the live layout scheme and all plate owners.
. (Join-Path $PSScriptRoot 'VerifyConnectionGeometry.ps1') -PluginDll $PluginDll -Artifacts $Artifacts -Archive $Archive -Application $Application -Parameters $Parameters -LayoutOnly
function Ids {return ($model.Elements|ForEach-Object {$_.UniqueId}|Sort-Object) -join ','}
$reference=Ids
$engine=[Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($model)
$denied=$false
try{$engine.ExecuteLayout(190,200,190,200,6,20,50,20,20,55,$true,$false)|Out-Null}catch{$denied=$_.Exception.ToString().Contains('孔深不足')}
Assert-Design ($denied -and (Ids) -eq $reference) 'Insufficient depth leaves all previous assemblies intact'
$denied=$false
try{$engine.ExecuteLayout(190,200,190,200,25,20,50,20,20,150,$true,$false)|Out-Null}catch{$denied=$_.Exception.ToString().Contains('槽深')}
Assert-Design ($denied -and (Ids) -eq $reference) 'The groove cannot be shallower than the plate'
$group=$plates|Where-Object {$_ -is [Axisnetextr.EbCoverPlate] -and [Math]::Abs($_.ConPts[0].Z-$_.ConPts[2].Z) -lt .01}|Select-Object -First 1
if(!$group){throw 'No vertical cover plate'}
$q=$group.EleCopy($true)
$q.IsInitializing=$true
$q.EdgeDist+=.5
$q.IsInitializing=$false
$test=[Activator]::CreateInstance($listType)
$test.Add($q)
foreach($part in $plates){if($part.LayoutAssemblyId -eq $group.LayoutAssemblyId -and $part.UniqueId -ne $group.UniqueId){$test.Add($part)}}
$denied=$false
try{[Axisnetextr.AnalysisIfcExporter].GetMethod('RequirePairs',$static).Invoke($null,[object[]]@($test,$null,$false))}catch{$denied=$_.Exception.ToString().Contains('没有同轴对孔')}
Assert-Design $denied 'A 0.5 mm shift in one cover hole column is rejected'
$wall=$model.Elements|Where-Object UniqueId -eq $group.LayoutSourceWallUid|Select-Object -First 1
$verifyFace=[Axisnetextr.AnalysisIfcExporter].GetMethod('CheckWallSeat',$static)
$verifyFace.Invoke($null,[object[]]@($group.PSObject.BaseObject,$wall.PSObject.BaseObject))
$out=$group.EleCopy($true)
$nx=$out.ConPts[2].X-$out.ConPts[0].X
$ny=$out.ConPts[2].Y-$out.ConPts[0].Y
foreach($pt in $out.ConPts){$pt.X-=$nx;$pt.Y-=$ny}
$denied=$false
try{$verifyFace.Invoke($null,[object[]]@($out,$wall.PSObject.BaseObject))}catch{$denied=$_.Exception.ToString().Contains('未贴合墙面')}
Assert-Design $denied 'A cover plate 1 mm off its wall face is rejected'
[Axisnetextr.Cmd_08_LBoltLayout+LBoltEngine]::new($model).ExecuteLayout($p.CornerLeg,$p.VerticalHeight,$p.PlateThickness,$p.BoltDiameter,$p.GrooveExtension,$p.GrooveDepth)
[Axisnetextr.Cmd_07_BoltLayout+BoltEngine]::new($model).ExecuteLayout($p.VerticalWidth,$p.VerticalHeight,$p.PlateThickness,$p.GrooveExtension,$p.GrooveDepth,$p.BoltDiameter)
Assert-Design ((Ids) -eq $reference) 'Repeated corner and backing placement does not add plates'
if($LegacyPlates){
 $old=Get-Content -LiteralPath $LegacyPlates -Raw -Encoding UTF8|ConvertFrom-Json
 $duplicates=@($old|Where-Object {$_.kind -eq 'EbStraightPlate' -and [Math]::Abs($_.points[0][0]-3600) -le 100.01 -and [Math]::Abs($_.points[0][1]-7800) -le 100.01})
 "Legacy rows $($old.Count) duplicate candidates $($duplicates.Count)"
 Assert-Design ($duplicates.Count -eq 6) 'Six old backing plates at the same cross junction'
 function P3($v){[GuiDB.DbPt]::new($v[0],$v[1],$v[2])}
 foreach($copy in $duplicates){
  $sp=[Axisnetextr.EbStraightPlate]::new((P3 $copy.points[0]),(P3 $copy.points[1]),(P3 $copy.points[2]),$true)
  $sp.IsInitializing=$true
  $sp.PlateWidth=$copy.width;$sp.PlateHeight=$copy.height;$sp.PlateThickness=$p.PlateThickness
  $sp.LeftBolt=180;$sp.RightBolt=180;$sp.ThroughWallThickness=200
  $sp.CustomZOffsets=[Collections.Generic.List[double]]@(-47.5,47.5)
  $sp.CustomRightZOffsets=[Collections.Generic.List[double]]@(-47.5,47.5)
  $sp.IsInitializing=$false
  if(!$manual){$manual=$sp.EleCopy($true);$model.AddElement($manual,$view)}
  [Axisnetextr.CompleteConnectionOwnership]::Stamp($sp,[string[]]@($copy.owners))
  $model.AddElement($sp,$view)
 }
 $repair=$engine.RepairConnectionSolids()
 $repair
 Assert-Design ($repair.Contains("清理 6") -and $model.Elements.Contains($manual)) 'Clean all matching automatic duplicates and retain an untagged hand-placed plate'
 $model.RemoveElement($manual)
 Assert-Design ((Ids) -eq $reference) 'No other panel, opening or plate was modified or removed by identity'
 $repair=$engine.RepairConnectionSolids()
 Assert-Design (!$repair.Contains('失败') -and (Ids) -eq $reference) 'Repeating repair is stable'
}

# Reopen a project from before corner, straight and slab joints persisted host ids.
# The old installer stamped only custom tee backing plates.
$reopened=[Axisnetextr.ConnectionModelAccess]::new($view,$items)
foreach($item in $model.Elements){
 if($item -is [Axisnetextr.EbStraightPlate] -and $item.CustomRightZOffsets.Count -eq 2 -and !$item.LayoutAssemblyId){
  [Axisnetextr.CompleteConnectionOwnership]::Stamp($item,[string[]]@($model.NodeOwnerIds($item)))
 } elseif(!$item.LayoutAssemblyId -and $item.GetType().Name.EndsWith('Plate')) {
  $item.LayoutSignature=''
 }
 if($item.GetType().Name.EndsWith('Plate')){ $reopened.AddElement($item,$view) }
}
$legacyEngine=[Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($reopened)
$summary=$legacyEngine.RepairConnectionSolids()
$summary
Assert-Design ($summary.Contains('560') -and !$summary.Contains('失败')) 'Older untagged plate rows still pair on the same wall and slab'

# Two slab seams at identical XY on different floors. Missing the local bottom plate
# must never let a remote floor complete the pair.
$stack=[Axisnetextr.ConnectionModelAccess]::new($view,[Activator]::CreateInstance($listType))
$stackEngine=[Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($stack)
foreach($z in @(3000,6200)){
 foreach($x0 in @(-995,5)){
  $profile=[Collections.Generic.List[GuiDB.DbPt]]::new()
  foreach($v in @(@($x0,-500),@(($x0+990),-500),@(($x0+990),500),@($x0,500))){
   $profile.Add([GuiDB.DbPt]::new($v[0],$v[1],$z))
  }
  $slab=[Axisnetextr.EbSlab]::new()
  $slab.IsInitializing=$true
  $slab.Elevation=$z
  $slab.Thickness=150
  foreach($pt in $profile){$slab.ConPts.Add($pt)}
  $slab.ConPts.Add([GuiDB.DbPt]::new(($x0+495),0,$z))
  $slab.IsInitializing=$false
  $stack.AddElement($slab,$view)
 }
 foreach($sign in @(1,-1)){
  $face=$z
  if($sign -lt 0){$face-=150}
  $plate=[Axisnetextr.EbSlabPlate]::new([GuiDB.DbPt]::new(0,0,$face),[GuiDB.DbPt]::new(0,1,$face),[GuiDB.DbPt]::new(0,0,($face+$sign)),$true)
  $plate.IsInitializing=$true
  $plate.BaseWidth=190
  $plate.BaseHeight=200
  $plate.CenterGap=10
  $plate.EdgeDist=50
  $plate.BoltNumPerSide=4
  $plate.IsInitializing=$false
  $stack.AddElement($plate,$view)
 }
}
$stackResult=$stackEngine.RepairConnectionSolids()
$stackResult
Assert-Design ($stackResult.Contains('16 对')) 'Two identical seams pair independently at two elevations'
$stack.RemoveElement($plate)
$stackResult=$stackEngine.RepairConnectionSolids()
Assert-Design ($stackResult.Contains('没有同轴对孔')) 'A missing bottom plate cannot use a plate on a different floor'
