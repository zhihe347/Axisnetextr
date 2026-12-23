$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class QuantityResolver {
 public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
  string p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");
  return File.Exists(p)?Assembly.LoadFrom(p):null;
 }; }
}
"@
[QuantityResolver]::Install()
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\Newtonsoft.Json.dll') | Out-Null
$pluginTestDll=if($env:EASYBIM_TEST_PLUGIN_DLL){$env:EASYBIM_TEST_PLUGIN_DLL}else{'F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll'}
[Reflection.Assembly]::LoadFrom($pluginTestDll) | Out-Null
$viewType=[Axisnetextr.ConnectionModelAccess].GetProperty('ActiveView2D').PropertyType
$view=[Activator]::CreateInstance($viewType)
$elements=[Collections.Generic.List[GuiDB.DbElement]]::new()
function Wall($x1,$y1,$x2,$y2,$parent) {
 $w=[Axisnetextr.EbWallPanel]::new([GuiDB.DbPt]::new($x1,$y1,0),[GuiDB.DbPt]::new($x2,$y2,0),0,3000,$false)
 $w.Thickness=200;$w.ParentElementUid=$parent;return $w
}
$first=Wall 0 0 1990 0 'source-wall'
$second=Wall 2010 0 4000 0 'source-wall'
$elements.Add($first);$elements.Add($second)
$profile=[Axisnetextr.SlicingCostProfile]::new()
$preview=[Axisnetextr.ConnectionModelAccess]::new($view,$elements)
if([Object]::ReferenceEquals($preview.Elements[0],$first)){throw 'Preview reused source entity'}
$result=[Axisnetextr.SlicingQuantityCollector]::Collect($preview,$profile,20,10)
$joint=$result.Quantities | Where-Object {$_.Key -eq 'wall-joint'}
if([Math]::Abs($result.WallGrossAreaM2-11.94) -gt 0.000001 -or $result.SlabGrossAreaM2 -ne 0){throw 'Gross working area incorrect'}
$straight=$result.Quantities | Where-Object {$_.Key -eq 'node-straight'}
if($joint.Quantity -ne 3){throw "Expected 3m wall joint, got $($joint.Quantity)"}
if($straight.Quantity -ne 4){throw "Expected four actual straight plates, got $($straight.Quantity)"}
if($elements.Count -ne 2 -or $first.WallLength -ne 1990){throw 'Source elements mutated'}
if($result.Cargo.Count -ne 2 -or [Math]::Abs($result.Cargo[0].EnvelopeVolumeM3-1.194) -gt 0.000001){throw 'Envelope volume incorrect'}
$hole=[Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(1500,0,0),[GuiDB.DbPt]::new(2500,0,0),0)
$elements.Add($hole)
$withDoor=[Axisnetextr.SlicingQuantityCollector]::Collect([Axisnetextr.ConnectionModelAccess]::new($view,$elements),$profile,20,10)
if($withDoor.WallGrossAreaM2 -ne $result.WallGrossAreaM2){throw 'Gross area incorrectly changed to net opening area'}
if([Math]::Abs(($withDoor.Quantities | Where-Object {$_.Key -eq 'wall-joint'}).Quantity-0.9) -gt 0.000001){throw 'Opening was not deducted from seam length'}
if(($withDoor.Quantities | Where-Object {$_.Key -eq 'node-straight'}).Quantity -ne 2){throw 'Node rules did not avoid opening'}
if($hole.ConPts[0].X -ne 1500 -or $hole.ConPts[1].X -ne 2500){throw 'Hole copy mutated source geometry'}
$elements.Remove($hole) | Out-Null
$second.HasRabbet=$true
$updated=[Axisnetextr.SlicingQuantityCollector]::Collect([Axisnetextr.ConnectionModelAccess]::new($view,$elements),$profile,20,10)
if(($updated.Quantities | Where-Object {$_.Key -eq 'wall-type'}).Quantity -ne 2){throw 'Construction distinction merged types'}
$third=Wall 4000 110 4000 4000 'perpendicular-wall'
$elements.Add($third)
function Slab($x1,$x2) {
 $pts=[Collections.Generic.List[GuiDB.DbPt]]::new()
 $pts.Add([GuiDB.DbPt]::new($x1,0,3000));$pts.Add([GuiDB.DbPt]::new($x2,0,3000));$pts.Add([GuiDB.DbPt]::new($x2,4000,3000));$pts.Add([GuiDB.DbPt]::new($x1,4000,3000))
 $slab=[Axisnetextr.EbSlab]::new();$slab.IsInitializing=$true;foreach($pt in $pts){$slab.ConPts.Add($pt)};$slab.Elevation=3000;$slab.Thickness=200;$slab.ParentElementUid='source-slab';$slab.IsInitializing=$false;return $slab
}
$elements.Add((Slab 0 1995));$elements.Add((Slab 2005 4000))
$combined=[Axisnetextr.SlicingQuantityCollector]::Collect([Axisnetextr.ConnectionModelAccess]::new($view,$elements),$profile,20,10)
if([Math]::Abs($combined.SlabGrossAreaM2-15.96) -gt 0.000001){throw 'Slab polygon working area incorrect'}
$areaMethod=[Axisnetextr.SlicingQuantityCollector].GetMethod('PolygonArea',[Reflection.BindingFlags]'Static,NonPublic')
$farPoints=[Collections.Generic.List[GuiDB.DbPt]]::new()
foreach($xy in @(@(0,0),@(2000,0),@(2000,4000),@(0,4000))){$farPoints.Add([GuiDB.DbPt]::new(1000000000+$xy[0],1000000000+$xy[1],0))}
$areaArgs=[object[]]::new(1);$areaArgs[0]=$farPoints
if([Math]::Abs($areaMethod.Invoke($null,$areaArgs)-8000000) -gt 0.001){throw 'Large coordinates corrupted polygon area'}
if(($combined.Quantities | Where-Object {$_.Key -eq 'slab-joint'}).Quantity -ne 4){throw 'Slab seam should be 4m'}
if(($combined.Quantities | Where-Object {$_.Key -eq 'node-L'}).Quantity -le 0){throw 'Corner node preview missing'}
if(($combined.Quantities | Where-Object {$_.Key -eq 'node-slab'}).Quantity -le 0){throw 'Slab node preview missing'}
if(@($combined.Quantities | Where-Object {$_.Key.StartsWith('assembly:') -and $_.Quantity -gt 0}).Count -eq 0){throw 'Composite node preview missing'}
if($elements.Count -ne 5){throw 'Node rules wrote into source collection'}
$json=[Newtonsoft.Json.JsonConvert]::SerializeObject($combined)
[IO.File]::WriteAllText('F:\EasyBIM\docs\成本接入_20260928\combined-quantity-test.json',$json)
$json=[Newtonsoft.Json.JsonConvert]::SerializeObject($result)
[IO.File]::WriteAllText('F:\EasyBIM\docs\成本接入_20260928\quantity-test.json',$json)
'PASS: native node preview without Document, four actual plates, 3m joint, source immutability, envelope volume and construction types'

