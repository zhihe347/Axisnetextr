param([string]$PluginDll,[string]$Artifacts,[string]$Archive,[string]$Application,[string]$Parameters)
# Compare the actual single-sided roof connection in all three native cutting paths.
. (Join-Path $PSScriptRoot 'VerifyConnectionGeometry.ps1') -PluginDll $PluginDll -Artifacts $Artifacts -Archive $Archive -Application $Application -Parameters $Parameters -LayoutOnly
$ref=$plates|Where-Object {$_ -is [Axisnetextr.EbCoverPlate] -and [math]::Abs($_.ConPts[0].X-9100) -lt .01 -and [math]::Abs($_.ConPts[0].Y-2472.5) -lt .01}|Select-Object -First 1
if(!$ref){throw 'Roof assembly missing'}
$group=[Activator]::CreateInstance($listType)
foreach($part in $plates){
 if($part.LayoutAssemblyId -eq $ref.LayoutAssemblyId){
  $part.LightweightMode=$false
  $group.Add($part)
 }
}
Assert-Design ($group.Count -eq 3) 'Actual roof assembly contains two covers and one angle'
$cut=[Axisnetextr.CompleteNativeQuantityEvaluator].GetMethod('CutModelPanel',$static)
$quantity=[Axisnetextr.CompleteNativeQuantityEvaluator].GetMethods($static)|Where-Object {$_.Name -eq 'EvaluateWithSolid' -and $_.GetParameters().Length -eq 7}|Select-Object -First 1
$meshes=[Newtonsoft.Json.Linq.JObject]::new()
function Export-Surface($id,$solid){
 $meshes.Add($id,[Newtonsoft.Json.Linq.JArray]::FromObject([Axisnetextr.RebarNativeDrawings]::ReadSurfaceTriangles($solid)))
}
foreach($id in $model.NodeOwnerIds($ref)){
 $hostPanel=$items|Where-Object UniqueId -eq $id|Select-Object -First 1
 $partType=$hostPanel.GetType().Name
 $v0=$null
 foreach($way in @('forward','reverse')){
  if($way -eq 'reverse'){$group.Reverse()}
  $stock=$hostPanel.BuildUncutSolid()
  $modelBody=$cut.Invoke($null,@($hostPanel.PSObject.BaseObject,$stock.PSObject.BaseObject,$group.PSObject.BaseObject))
  $net=[math]::Abs($modelBody.Volume())
  if($null -eq $v0){$v0=$net}
  Assert-Design ([math]::Abs($net-$v0) -lt 1.0) "$partType net volume stable in $way order"
  Export-Surface "$partType-$way-model" $modelBody
  foreach($recover in @($true,$false)){
   $call=[object[]]@($hostPanel.PSObject.BaseObject,$id,$group.PSObject.BaseObject,$true,$null,$recover,$null)
   $q=$quantity.Invoke($null,$call)
   $value=[double]$q.GetValue('native_net_volume_m3').ToString()*1e9
   "volume mm3 $partType / $way / $recover model $net measurement $value"
   Export-Surface "$partType-$way-$recover" $call[4]
   Assert-Design ([math]::Abs($value-$net) -lt 1.0) "$partType measurements match native cut geometry ($way, $recover)"
  }
 }
}
[IO.File]::WriteAllText((Join-Path $Artifacts 'samples.json'),$meshes.ToString([Newtonsoft.Json.Formatting]::None))
