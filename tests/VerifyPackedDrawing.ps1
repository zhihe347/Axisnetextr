param([int]$GeometryCount=2000)
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$db=[EBCore.EBDB]::Instance
if(!$db){$db=[EBCore.EBDB]::new();[EBCore.EBDB]::Instance=$db}
$db.listBox=[Windows.Controls.ListBox]::new()
[EBCore.EBDB].GetField('_gProject',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($db,[GuiDB.Project]::new())
$layers=[GuiDB.LayerManage]::new()
[GuiDB.Project].GetField('_layerManage',[Reflection.BindingFlags]'NonPublic,Public,Instance').SetValue($db.GProject,$layers)

$dict=[GuiDB.LayerManage].GetField('_keyIdLayers',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($layers)
$dict[0]=[GuiDB.Layer]::new()
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$s.FloorId='test';$s.PlotScale=25
for($i=0;$i -lt $GeometryCount;$i++){$s.Line($i,0,$i,100);if($i%2 -eq 0){$s.Items[$i].Hidden=$true}}
$s.Text(0,200,'GB-005',70);$s.Dimension(0,0,2000,0,-200)
$original=$s.Items.Count
$batches=[Axisnetextr.RebarNativeDrawings]::NativeGeometryBatches($s)
if(($batches|ForEach-Object {$_.Items.Count}|Measure-Object -Sum).Sum -ne $original){throw 'Batch lost primitives'}
if(@($batches[0].Items|Where-Object {$_.Role -eq '尺寸'}).Count -eq 0){throw 'Dimension moved into block'}
# Native text needs the host font registry; annotation independence was checked above.
$s.Items.RemoveAll([Predicate[Axisnetextr.RebarNativeDrawings+Primitive]]{param($p) $p.Kind -eq 'text'})|Out-Null
$original=$s.Items.Count
$map=[Collections.Generic.Dictionary[string,int]]::new();foreach($p in $s.Items){$map[$p.Role]=0}
$method=[Axisnetextr.RebarNativeDrawings].GetMethod('ToNativePacked',[Reflection.BindingFlags]'NonPublic,Static')
$timer=[Diagnostics.Stopwatch]::StartNew()
try {$native=$method.Invoke($null,@($s,[double]0,[double]0,$view,$map,[int]4))}catch{$ex=$_.Exception;while($ex.InnerException){$ex=$ex.InnerException};$ex.ToString();exit 1}
$flat=[Collections.Generic.List[GuiDB.DbElement]]::new();$blockCount=0
foreach($e in $native){if($e -is [GuiDB.ElementBlock]){$blockCount++;$flat.AddRange($e.GetEles($false,$false,$view))}else{$flat.Add($e)}}
if($flat.Count -ne $original){throw "Native child count $($flat.Count) != $original"}
if(@($flat|Where-Object {$_.StyleIndex -eq 4}).Count -ne [Math]::Ceiling($GeometryCount/2.0)){throw 'Hidden style lost'}
if($native.Count -ge $original/10){throw 'Object count not reduced'}

$geometry=@($flat|Where-Object {($_.CustomParam -split ':')[-1] -eq '轮廓'})
if($geometry.Count -ne $GeometryCount){throw 'Geometry roles lost'}
foreach($g in $geometry){if($g.ColorIndex -ne 4 -or $g.LayerId -ne 0){throw 'Child styling changed'}}
$names=[GuiDB.BlockData]::GetAllBlockNames($true,$false)
foreach($block in @($native|Where-Object {$_ -is [GuiDB.ElementBlock]})){
 if($names -notcontains $block.Name -or $null -eq [GuiDB.BlockData]::Get($block.Name)){throw 'Definition lookup used by rollback failed'}
}
$e=$native|Where-Object {$_ -is [GuiDB.ElementBlock]}|Select-Object -First 1
$stream=[IO.MemoryStream]::new();$writer=[IO.BinaryWriter]::new($stream)
$e.DataSave($writer);$writer.Flush();$stream.Position=0
$loaded=[GuiDB.ElementBlock]::new();$reader=[IO.BinaryReader]::new($stream);$null=$reader.ReadString();$loaded.DataLoad($reader);$loaded.LoadBlock()
if($loaded.GetEles($false,$false,$view).Count -ne $e.GetEles($false,$false,$view).Count){throw 'Block serialization lost children'}
# Persist project block definitions, remove them, then reload through SDK APIs.
$definitionsStream=[IO.MemoryStream]::new();$definitionsWriter=[IO.BinaryWriter]::new($definitionsStream)
[GuiDB.BlockData]::ProSave($definitionsWriter,$db.GProject);$definitionsWriter.Flush()
foreach($name in [GuiDB.BlockData]::GetAllBlockNames($true,$false)){[GuiDB.BlockData]::DelData([GuiDB.BlockData]::Get($name))}
$definitionsStream.Position=0
[GuiDB.BlockData]::ProLoad([IO.BinaryReader]::new($definitionsStream),$db.GProject)
foreach($name in $names){if($null -eq [GuiDB.BlockData]::Get($name)){throw 'Project definition save/load failed'}}
$loaded.LoadBlock()
if($loaded.GetEles($false,$false,$view).Count -ne $e.GetEles($false,$false,$view).Count){throw 'Project reload lost child geometry'}
$s.AtModelCoordinates=$true
$plan=[Axisnetextr.RebarNativeDrawings]::NativeGeometryBatches($s)
if($plan.Count -ne 1 -or $plan[0].Items.Count -ne $original){throw 'Plan must stay independent'}
"PASS native SDK fixture: $original primitives -> $($native.Count) top-level objects, $blockCount editable blocks; hidden styles, standalone annotations, block save/load, unchanged plan; $($timer.ElapsedMilliseconds)ms (not host timing)"
