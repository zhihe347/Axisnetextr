param([string]$PluginDll,[string]$Artifacts,[string]$Archive,[string]$Application,[string]$Parameters)
. (Join-Path $PSScriptRoot 'VerifyConnectionGeometry.ps1') -PluginDll $PluginDll -Artifacts $Artifacts -Archive $Archive -Application $Application -Parameters $Parameters -LayoutOnly
$owners=[Collections.Generic.Dictionary[string,string[]]]::new()
$ps=[Activator]::CreateInstance($listType)
foreach($plate in $plates){
 $ids=[string[]]@($model.NodeOwnerIds($plate))
 $owners.Add($plate.UniqueId,$ids)
 $ps.Add($plate)
}
$paired=[Axisnetextr.AnalysisIfcExporter].GetMethod('ThroughBoltPairCount',$static)
$count=$paired.Invoke($null,[object[]]@($ps,$owners));"Count=$count"
Assert-Design ($count -eq 560) 'Runtime through bolt count agrees with the native meshes'
foreach($plate in $plates){
 if(!$plate.LayoutAssemblyId) {
  $o=$owners[$plate.UniqueId];if($o.Length -gt 0){[Axisnetextr.CompleteConnectionOwnership]::Stamp($plate,$o)}
 }
}
$engine=[Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($model)
$result=$engine.RepairConnectionSolids()
$result
Assert-Design ($result.Contains('560') -and !$result.Contains('失败')) 'Existing assembly check matches layout'
