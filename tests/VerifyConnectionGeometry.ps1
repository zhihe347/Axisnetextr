param([string]$PluginDll,[string]$Artifacts,[string]$Archive,[string]$Application,[string]$Parameters,[switch]$Baseline,[switch]$Solids,[switch]$LayoutOnly)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$env:EASYBIM_TEST_ARTIFACTS=$Artifacts
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
[void][IO.Directory]::CreateDirectory($Artifacts)

$static=[Reflection.BindingFlags]'Static,Public,NonPublic'
$source=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'input.json'))).GetValue('source')
$receipt=Get-Content -LiteralPath $Application -Raw -Encoding UTF8|ConvertFrom-Json
$p=(Get-Content -LiteralPath $Parameters -Raw -Encoding UTF8|ConvertFrom-Json).Nodes
$read=[Axisnetextr.ConstraintModelApplication].GetMethod('RebuildDetachedSource',$static)
$build=[Axisnetextr.ConstraintModelApplication].GetMethod('BuildFirstPartitionPreviewPlan',$static)
$map=@{}
foreach($unit in $receipt.components){$map[$unit.segment_id]=$unit.native_id}
foreach($path in (Get-ChildItem -LiteralPath (Join-Path $Archive 'native') -Filter '*.request.json')){
 $request=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($path.FullName)).GetValue('request')
 $ids=$request.GetValue('panel_inventory')
 if($ids.Count -eq $map.Count -and !@($ids|Where-Object {!$map.ContainsKey($_.ToString())}).Count){$match=$request; break}
}
if(!$match){throw 'No matching panel set'}
$plan=$build.Invoke($null,@($source,$match.GetValue('advisory_partition')))
if($plan.SchemeId -ne $receipt.scheme_id){throw 'Mismatched scheme'}
$listType=[System.Collections.Generic.List[object]].GetGenericTypeDefinition().MakeGenericType($read.ReturnType)
$items=[Activator]::CreateInstance($listType)
$orig=@{}
foreach($src in $source.GetValue('source_elements')){
 $elem=$read.Invoke($null,(,$src))
 $orig[$elem.UniqueId]=$elem
 if($elem -is [Axisnetextr.EbWallHole]){$items.Add($elem)}
}
foreach($spec in $plan.Panels){
 $elem=[Axisnetextr.ConstraintModelApplication]::CreateDetachedPanel($spec,$orig[$spec.SourceIds[0]],$plan.SchemeId)
 $elem.UniqueId=$map[$spec.Key]
 $items.Add($elem)
}
$view=[Activator]::CreateInstance([Axisnetextr.ConnectionModelAccess].GetProperty('ActiveView2D').PropertyType)
$model=[Axisnetextr.ConnectionModelAccess]::new($view,$items)
[Axisnetextr.Cmd_08_LBoltLayout+LBoltEngine]::new($model).ExecuteLayout($p.CornerLeg,$p.VerticalHeight,$p.PlateThickness,$p.BoltDiameter,$p.GrooveExtension,$p.GrooveDepth)
[Axisnetextr.Cmd_07_BoltLayout+BoltEngine]::new($model).ExecuteLayout($p.VerticalWidth,$p.VerticalHeight,$p.PlateThickness,$p.GrooveExtension,$p.GrooveDepth,$p.BoltDiameter)
[Axisnetextr.Cmd_09_SlabBoltLayout+SlabBoltEngine]::new($model).ExecuteLayout($p.SlabWidth,$p.SlabHeight,$p.PlateThickness,$p.BoltDiameter,$p.EdgeDistance,$p.SlabBoltCount,$p.SlabGap,$p.GrooveExtension,$p.GrooveDepth,$true)
[Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($model).ExecuteLayout($p.CompositeStraightWidth,$p.CompositeStraightHeight,$p.CompositeLWidth,$p.CompositeLeg,$p.PlateThickness,$p.BoltDiameter,$p.EdgeDistance,$p.GrooveExtension,$p.GrooveDepth,$p.HoleDepth,$false,$false)
$plates=@($model.Elements|Where-Object {$_.GetType().Name.EndsWith("Plate")})
if($LayoutOnly){return}
$bolts=[Axisnetextr.AnalysisIfcExporter].GetMethod('GetBoltRecords',$static)
function Get-XYZ($v){return ,@([double]$v.X,[double]$v.Y,[double]$v.Z)}
$list=foreach($plate in $plates){
 $holes=foreach($b in $bolts.Invoke($null,(,$plate.PSObject.BaseObject))){[ordered]@{P=Get-XYZ $b.Position;N=Get-XYZ $b.Axis;Type=$b.Type}}
 $pts=foreach($q in $plate.ConPts){Get-XYZ $q}
 [ordered]@{id=$plate.UniqueId;owners=@($model.NodeOwnerIds($plate));group=$plate.LayoutAssemblyId;kind=$plate.GetType().Name;points=@($pts);holes=@($holes);diameter=$plate.BoltDiameter;depth=$plate.GrooveDepth;width=$plate.PlateWidth;height=$plate.PlateHeight}
}
[IO.File]::WriteAllText((Join-Path $Artifacts 'plates.json'),($list|ConvertTo-Json -Depth 8 -Compress))
"Scheme $($plan.SchemeId.Substring(0,8)) $($plan.Panels.Count) panels, $($plates.Count) plates"

$vcuts=foreach($cp in $plates){
 if($cp -isnot [Axisnetextr.EbCoverPlate]){continue}
 $cp.LightweightMode=$false
 $cp.CalSolid()
 $loc=$cp.ConPts[0]
 $ns=$cp.ConPts[2]
 $isWall=[math]::Abs($ns.Z-$loc.Z) -lt .01
 $cuts=$cp.GetDrawingCutSolids3D()
 foreach($ownerId in $model.NodeOwnerIds($cp)){
  $owner=$items|Where-Object UniqueId -eq $ownerId|Select-Object -First 1
  if(($owner -is [Axisnetextr.EbWallPanel]) -ne $isWall){continue}
  $body=$owner.BuildUncutSolid()
  $before=[math]::Abs($body.Volume())
  $res=[EB3DMath.TDMath]::GetSubSolid($body,$cuts[0])
  $diff=$before-[math]::Abs($res.Volume())
  $expected=($cp.PlateWidth+2*$cp.GrooveExt)*($cp.LegLength+2*$cp.GrooveExt)*$cp.GrooveDepth
  $bounds=$backend.GetType('Axisnetextr.CompleteNativeDetailGateway').GetMethod('Bounds',$static)
  $bbox=$bounds.Invoke($null,(,$cp._solid))
  [ordered]@{id=$cp.UniqueId;owner=$ownerId;wall=$isWall;p=Get-XYZ $loc;depth=$cp.GrooveDepth;box=$bbox;cutVolume=$diff;expected=$expected;actualPlate=[math]::Abs($cp._solid.Volume())}
 }
}
[IO.File]::WriteAllText((Join-Path $Artifacts 'cover.json'),($vcuts|ConvertTo-Json -Depth 6 -Compress))
"Cover tests $($vcuts.Count)"
if ($Solids) {
 $method=[Axisnetextr.CompleteNativeQuantityEvaluator].GetMethod("CutModelPanel",$static)
 $bodies=[Newtonsoft.Json.Linq.JObject]::new()
 $stock=[Newtonsoft.Json.Linq.JObject]::new()
 $steel=[Newtonsoft.Json.Linq.JObject]::new()
 function Add-Mesh($target,$uid,$solid) {
  if ($null -eq $solid -or $solid.IsEmpty()) { throw "Empty solid $uid" }
  $target.Add($uid,[Newtonsoft.Json.Linq.JArray]::FromObject([Axisnetextr.RebarNativeDrawings]::ReadSurfaceTriangles($solid)))
 }
 $cutters=[Activator]::CreateInstance($listType)
 foreach ($plate in $plates) {
  if($null -ne $plate.PSObject.Properties['LightweightMode']){$plate.LightweightMode=$false}
  $plate.CalSolid()
  Add-Mesh $steel $plate.UniqueId $plate._solid
  if ($null -ne $method) {
    # Same owner mask used by the model command. Wall-slab parts are filtered by their stored wall id.
    if(!$plate.LayoutAssemblyId){
      [Axisnetextr.CompleteConnectionOwnership]::Stamp($plate,[string[]]@($model.NodeOwnerIds($plate)))
    }
  }
  $cutters.Add($plate)
  $cutters.Add($plate)
 }
 foreach ($hole in $items) { if ($hole -is [Axisnetextr.EbWallHole]){$cutters.Add($hole)} }
 foreach($elem in $items){
   if($elem -is [Axisnetextr.EbWallHole]){continue}
   $uncut=$elem.BuildUncutSolid()
   Add-Mesh $stock $elem.UniqueId $uncut
   if($null -ne $method) {
     $cut=$method.Invoke($null,@($elem.PSObject.BaseObject,$uncut.PSObject.BaseObject,$cutters.PSObject.BaseObject))
   } else {
     $cut=$uncut
     foreach($part in $cutters){
       if ($part -is [Axisnetextr.EbWallHole]) {
         if ($elem -isnot [Axisnetextr.EbWallPanel]){continue}
         $shapes=@($part.GetCutSolid3D())
       } else {
         if(!($model.NodeBelongsTo($part,$elem.UniqueId))){continue}
         if($elem -is [Axisnetextr.EbWallPanel] -and $part -is [Axisnetextr.EbSlabPlate]){continue}
         $shapes=$part.GetCutSolids3D()
       }
       foreach($shape in $shapes){
         $new=[EB3DMath.TDMath]::GetSubSolid($cut,$shape)
         if($null -ne $new -and !$new.IsEmpty()){$cut=$new}
       }
     }
   }
   Add-Mesh $bodies $elem.UniqueId $cut
 }
 foreach ($k in 'bodies','stock','steel'){
   $obj=Get-Variable -Name $k -ValueOnly
   [IO.File]::WriteAllText((Join-Path $Artifacts "$k.json"),$obj.ToString([Newtonsoft.Json.Formatting]::None))
 }
 "Measured $($plan.Panels.Count) concrete panels and $($plates.Count) drilled plates."
}
