. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$db=[EBCore.EBDB]::Instance
if(!$db){$db=[EBCore.EBDB]::new();[EBCore.EBDB]::Instance=$db}
$db.listBox=[Windows.Controls.ListBox]::new()
[EBCore.EBDB].GetField('_gProject',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($db,[GuiDB.Project]::new())
$layers=[GuiDB.LayerManage]::new()
[GuiDB.Project].GetField('_layerManage',[Reflection.BindingFlags]'NonPublic,Public,Instance').SetValue($db.GProject,$layers)

$dict=[GuiDB.LayerManage].GetField('_keyIdLayers',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($layers)
$dict[0]=[GuiDB.Layer]::new()
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$s.FloorId='fixture';$s.PlotScale=25
for($i=0;$i -lt 2000;$i++){$s.Line($i,-100,$i+1,200);$s.Items[$i].Hidden=($i%2 -eq 0)}
$native=[Axisnetextr.RebarNativeDrawings]::ToNative($s,15000,-5000,100,$null,4)
if($native.Count -ne $s.Items.Count){throw 'Missing geometry'}
for($i=0;$i -lt $native.Count;$i++){
 $e=$native[$i];$p=$s.Items[$i]
 if($e -isnot [GuiDB.Line]){throw 'Geometry unexpectedly wrapped or changed type'}
 if([Math]::Abs($e.ConPts[0].X-($p.X*4+15000)) -gt 0.001 -or [Math]::Abs($e.ConPts[1].Y-($p.Y2*4-5000)) -gt 0.001){throw 'Coordinate/scale changed'}
 if($p.Hidden -and $e.StyleIndex -ne 4){throw 'Hidden style lost'}
 if(!$e.EleArea.IsValid){throw 'Invalid native geometry bounds'}
}
'PASS 2000 independent SDK line entities: no blocks, exact scaled/translated coordinates, hidden styles, valid bounds'