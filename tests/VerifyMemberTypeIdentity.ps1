param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,[Parameter(Mandatory=$true)][string]$Artifacts)
if(!$PluginDll){throw 'Provide a plugin DLL path.'}
[IO.Directory]::CreateDirectory($Artifacts)|Out-Null
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$ErrorActionPreference='Stop'
$resolver=[ResolveEventHandler]{param($s,$e) $p=Join-Path 'D:\EasyBIM\CSWADI EasyBIM' (([Reflection.AssemblyName]::new($e.Name)).Name+'.dll'); if(Test-Path $p){return [Reflection.Assembly]::LoadFrom($p)}; return $null}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
foreach($name in @('GuiDB','EBAPI','EB3D','EB3DCore')){[Reflection.Assembly]::LoadFrom(('D:\EasyBIM\CSWADI EasyBIM\'+$name+'.dll')) | Out-Null}
[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginDll).Path) | Out-Null
$items=[System.Collections.Generic.List[GuiDB.DbElement]]::new()
$expected=[System.Collections.Generic.List[object]]::new()
$field=[GuiDB.DbElement].GetField('_solid',[Reflection.BindingFlags]'Instance,Public,NonPublic')
function Make-Solid($profile,$x,$length){
    $pts=[System.Collections.Generic.List[GuiDB.DbPt]]::new()
    foreach($yz in $profile){$pts.Add([GuiDB.DbPt]::new($x,$yz[0],$yz[1]))}
    return [EB3DDB.Solid]::new($pts,$length,[GuiDB.DbPt]::new(1,0,0))
}


[IO.Directory]::CreateDirectory($Artifacts) | Out-Null
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Test-Section($key) { return $Sections -eq "All" -or ($Sections.Split(',') -contains $key) }
function Read-Field($obj,$key) {
    $field=$obj.GetType().GetField($key,$flags)
    if(!$field){throw "Could not find $key"}
    return ,$field.GetValue($obj)
}
function Assert-Design([bool]$test,[string]$message) {
    if(!$test) {throw $message}
    "PASS $message"
}
function Save-View($w,[string]$name,[int]$width=1160,[int]$height=690) {
    $root=$w.Content
    $root.Measure([Windows.Size]::new($width,$height))
    $root.Arrange([Windows.Rect]::new(0,0,$width,$height))
    $root.UpdateLayout()
    $img=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $paper=[Windows.Media.DrawingVisual]::new()
    $dc=$paper.RenderOpen()
    $dc.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$width,$height))
    $dc.Close()
    $img.Render($paper)
    $img.Render($root)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($img))
    $file=[IO.File]::Create((Join-Path $Artifacts "$name.png"))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
$backend=[Axisnetextr.LayoutAssessment].Assembly
$spec=@(@(-100,0),@(-100,2800),@(100,2800),@(100,0))
function New-WallForAudit([string]$name,[double]$x,[bool]$recess,[double]$slot=900,[bool]$reverse=$false){
  $m=[Axisnetextr.RebarMember]::new()
  $m.Uid=$name; $m.Floor='1F'; $m.FloorId='F1'; $m.Kind='wall'; $m.Name=$name
  $m.Width=3000;$m.Thickness=200;$m.Height=2800;$m.Material='C30';$m.DetailParameters='{"Thickness":200}'
  $m.Geometry=[double[]]@($x,0,0,($x+3000),0,0)
  $native=Make-Solid $spec $x 3000
  if($recess){
     $opening=if($reverse){@(@(-200,800),@(-200,1100),@(-40,1100),@(-40,800))}else{@(@(40,800),@(40,1100),@(200,1100),@(200,800))}
     $cut=Make-Solid $opening ($x+$slot) 400
     $native=[EB3DMath.TDMath]::GetSubSolid($native,$cut)
  }
  $m.SurfaceTriangles=[Axisnetextr.RebarNativeDrawings]::ReadSurfaceTriangles($native)
  return [PSCustomObject]@{model=$m; volume=[Math]::Abs($native.Volume()); triangles=$m.SurfaceTriangles.Count}
}
$a=New-WallForAudit 'plainA' 0 $false
$b=New-WallForAudit 'recessB' 6000 $true
$c=New-WallForAudit 'plainC' 12000 $false
function Measure-Detail([string]$group,[object[]]$testSet){
  $p=[Axisnetextr.RebarProject]::new();$p.Model.Fingerprint='isolated-drawing-probe'
  foreach($t in $testSet){$p.Model.Members.Add($t.model)}
  $keys=@(foreach($m in $p.Model.Members){[Axisnetextr.RebarNativeDrawings]::MemberTypeKey($p,$m)})
  $pages=[Axisnetextr.RebarNativeDrawings]::Preview($p,$null)
  $detail=@($pages|Where-Object {$_.Title -eq '墙板详图'})
  if($group -in @("AB","BA")){
     $preview=[Axisnetextr.DrawingPreviewWindow]::new($pages,$false)
     $catalog=Read-Field $preview 'catalog'
     foreach ($i in 1..$detail.Count) {
        $catalog.SelectedIndex=$i
        Save-View $preview "drawing-$group-$i" 1220 700
     }
     $preview.Close()
  }
  $ink=@($detail[0].Items|Where-Object {$_.Kind -eq 'line' -and $_.Role -ne '图框'})
  $marks=@($detail|ForEach-Object {
    $lines=@($_.Items|Where-Object {$_.Kind -eq 'line' -and $_.Role -ne '图框'})
    [PSCustomObject]@{code=$_.Code;id=$_.TargetIds[0];qty=$_.Quantity;lines=$lines.Count}
  })
  [PSCustomObject]@{case=$group;marks=$marks;volume=@($testSet|ForEach-Object volume);triangles=@($testSet|ForEach-Object triangles);distinctKeys=@($keys|Sort-Object -Unique).Count;detailCount=$detail.Count;quantity=$detail[0].Quantity;targetIds=$detail[0].TargetIds;firstDetailInk=$ink.Count;code=$detail[0].Code}
}
$d=New-WallForAudit 'movedSlot' 18000 $true 1600
$e=New-WallForAudit 'backFace' 24000 $true 900 $true
$rotated=New-WallForAudit 'rotated' 0 $true
$rotated.model.Geometry=[double[]]@(24000,5000,3300,24000,8000,3300)
$rotated.model.DetailParameters='{"Thickness":200,"BotBaseElev":3300,"TopBaseElev":6100}'
foreach($tri in $rotated.model.SurfaceTriangles){
  for($j=0;$j -lt 9;$j+=3){$x=$tri[$j];$tri[$j]=24000-$tri[$j+1];$tri[$j+1]=5000+$x;$tri[$j+2]+=3300}
}
$rotated.model.SurfaceTriangles.Reverse()
$split=New-WallForAudit 'remesh' 0 $true
$old=@($split.model.SurfaceTriangles)
$split.model.SurfaceTriangles.Clear()
foreach($tri in $old){
  [double[]]$mid=for($j=0;$j -lt 3;$j++){($tri[$j]+$tri[$j+3])/2}
  $split.model.SurfaceTriangles.Add([double[]]($tri[6..8]+$mid+$tri[0..2]))
  $split.model.SurfaceTriangles.Add([double[]]($tri[6..8]+$tri[3..5]+$mid))
}
$split.triangles=$split.model.SurfaceTriangles.Count
$rows=@(
 Measure-Detail 'A' @($a)
 Measure-Detail 'B' @($b)
 Measure-Detail 'AC' @($a,$c)
 Measure-Detail 'AB' @($a,$b)
 Measure-Detail 'BA' @($b,$a)
 Measure-Detail 'BD' @($b,$d)
 Measure-Detail 'BE' @($b,$e)
 Measure-Detail 'BR' @($b,$rotated)
 Measure-Detail 'BS' @($b,$split)
)
$rows|ConvertTo-Json -Depth 4|Set-Content -LiteralPath "$Artifacts\drawing-results.json" -Encoding utf8
$rows|Format-Table case,volume,triangles,distinctKeys,detailCount,quantity,firstDetailInk,code


foreach($row in $rows) {
  $different=$row.case -in @('AB','BA','BD','BE')
  $count=if($different){2}else{1}
  if($row.detailCount -ne $count -or $row.distinctKeys -ne $count){ throw "Type identity mismatch in $($row.case)" }
  if(($row.marks|Measure-Object -Property qty -Sum).Sum -ne $row.volume.Count){throw 'Drawing count mismatch'}
}
$pair=$rows|Where-Object case -eq 'AB'
$reverse=$rows|Where-Object case -eq 'BA'
foreach($mark in $pair.marks) {
  $other=$reverse.marks|Where-Object id -eq $mark.id
  if($mark.qty -ne 1 -or $mark.code -ne $other.code -or $mark.lines -ne $other.lines){throw 'The input order changes a mark'}
}
$unchanged=[Axisnetextr.RebarNativeDrawings].GetMethod('SameDrawingModel',[Reflection.BindingFlags]'Static,NonPublic')
$expected=[Axisnetextr.RebarModelSnapshot]::new()
$actual=[Axisnetextr.RebarModelSnapshot]::new()
$actual.Fingerprint=$expected.Fingerprint='same-control-points'
$expected.Members.Add($a.model)
$actual.Members.Add($a.model)
if(!$unchanged.Invoke($null,@($expected,$actual))){throw 'Baseline not stable'}
$cut=New-WallForAudit $a.model.Uid 0 $true
$actual.Members[0]=$cut.model
if($unchanged.Invoke($null,@($expected,$actual))){throw 'Native cut changed after preview'}
'PASS member type, orientation, face, same-volume inequivalence, remesh, count, marks, stale drawing protection'

$static=[Reflection.BindingFlags]'Static,NonPublic'
$draw=[Axisnetextr.RebarNativeDrawings]
$local=$draw.GetMethod('LocalSurface',$static)
$pockets=$draw.GetMethod('NativePockets',$static)
$empty=[Collections.Generic.List[Axisnetextr.RebarNativeDrawings+GrooveRegion]]::new()
function Read-LocalPockets($m,$known=$empty) {
    $coords=$local.Invoke($null,[object[]]@($m,$m.SurfaceTriangles))
    return ,$pockets.Invoke($null,[object[]]@($m,$coords,$known))
}
function Measure-Pocket($wall,[string]$face,[double]$left) {
    $feature=Read-LocalPockets $wall.model
    if($feature.Count -ne 1 -or $feature[0].Face -ne $face -or [math]::Abs($feature[0].Depth-60) -gt 0.001){
        throw "Unexpected pocket on $($wall.model.Uid) $($feature.Count) $($feature[0].Face) $($feature[0].Depth)"
    }
    $box=$feature[0].Points
    if([math]::Abs($box[0][0]-$left) -gt 0.001 -or [math]::Abs($box[0][1]-800) -gt 0.001 -or
        [math]::Abs($box[2][0]-$left-400) -gt 0.001 -or [math]::Abs($box[2][1]-1100) -gt 0.001){throw 'Pocket bounds changed'}
    if((Read-LocalPockets $wall.model $feature).Count -ne 0){throw 'Linked groove was duplicated'}
    $q=[Axisnetextr.RebarProject]::new()
    $q.Model.Fingerprint='raw-pocket'
    $q.Model.Members.Add($wall.model)
    $page=[Axisnetextr.RebarNativeDrawings]::Preview($q,$null)|Where-Object Title -eq '墙板详图'|Select-Object -First 1
    $dims=@($page.Items|Where-Object { $_.Kind -eq 'text' -and $_.Role -eq '尺寸' }|ForEach-Object Text)
    foreach($v in '300','400','60','140','800',$left.ToString()){if($v -notin $dims){throw "Omitted dimension $v on $face - $dims"}}
    $table=@($page.Items|Where-Object {$_.Kind -eq 'text' -and $_.Text -eq $face})
    if($table.Count -ne 1){throw 'Unclear opening face in drawing schedule'}
}
if((Read-LocalPockets $a.model).Count){throw 'False pocket on solid wall'}
Measure-Pocket $b '面 A' 900
Measure-Pocket $d '面 A' 1600
Measure-Pocket $e '面 B' 900
Measure-Pocket $rotated '面 A' 900
Measure-Pocket $split '面 A' 900
foreach ($mode in 'through','internal','slope','two'){
    $m=(New-WallForAudit $mode 0 $false).model
    $temp=Make-Solid $spec 0 3000
    $outline=switch($mode){
        'through'{,@(@(-200,800),@(-200,1100),@(200,1100),@(200,800))}
        'internal'{,@(@(-40,800),@(-40,1100),@(40,1100),@(40,800))}
        'slope'{,@(@(20,800),@(50,1100),@(200,1100),@(200,800))}
        'two'{,@(@(40,800),@(40,1100),@(200,1100),@(200,800))}
    }
    $cut=Make-Solid $outline 900 400
    $temp=[EB3DMath.TDMath]::GetSubSolid($temp,$cut)
    if($mode -eq 'two'){$temp=[EB3DMath.TDMath]::GetSubSolid($temp,(Make-Solid $outline 1900 400))}
    $m.SurfaceTriangles=[Axisnetextr.RebarNativeDrawings]::ReadSurfaceTriangles($temp)
    $n=if($mode -eq 'two'){2}else{0}
    if((Read-LocalPockets $m).Count -ne $n){throw "$mode counted incorrectly"}
}
$oldKey=$draw.GetMethod('MemberParametersKey',$static)
$allocate=$draw.GetMethod('AssignMemberMarks',$static)
foreach ($conflicted in $false,$true) {
    $q=[Axisnetextr.RebarProject]::new()
    $q.Model.Members.Add($a.model)
    if($conflicted){$q.Model.Members.Add($b.model)}
    $key='Q'+$oldKey.Invoke($null,[object[]]@($q,$a.model))
    $q.DrawingTypeNumbers=[Collections.Generic.Dictionary[string,string]]::new()
    $q.DrawingTypeNumbers[$key]='Q-001'
    $codes=$allocate.Invoke($null,[object[]]@($q))
    if($conflicted -and $codes.Values.Contains('Q-001')){throw 'Ambiguous legacy mark reassigned'}
    if(!$conflicted -and $codes[$a.model.Uid] -ne 'Q-001'){throw 'Unique legacy mark lost'}
    $repeat=$allocate.Invoke($null,[object[]]@($q))
    if($codes[$a.model.Uid] -ne $repeat[$a.model.Uid]){throw 'Number changed on repeat'}
}
'PASS native pocket dimensions and face, remeshing, two slots, through opening, void, slope, connector deduplication, old mark migration'
