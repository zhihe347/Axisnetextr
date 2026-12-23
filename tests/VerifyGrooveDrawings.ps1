$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
function Pt($x,$y,$z){[GuiDB.DbPt]::new($x,$y,$z)}
function Connection($element,$id){
 $c=[Axisnetextr.RebarConnection]::new();$c.Uid=$id;$c.FloorId='f';$c.Type=$element.GetType().Name
 $c.Geometry=@($element.ConPts | ForEach-Object {$_.X;$_.Y;$_.Z})
 $c.Parameters='{"GrooveDepth":20,"GrooveExtension":20}'
 $c.GrooveTriangles=[Axisnetextr.RebarNativeDrawings]::CaptureGrooveTriangles($element)
 if($c.GrooveTriangles.Count -lt 8){throw "Missing cutter mesh: $id count=$($c.GrooveTriangles.Count)"}
 return $c
}
$plate=[Axisnetextr.EbStraightPlate]::new((Pt 1000 100 1500),(Pt 1100 100 1500),(Pt 1000 0 1500),$true)
$plate.IsInitializing=$true;$plate.LightweightMode=$false;$plate.LeftW=100;$plate.RightW=100;$plate.PlateHeight=200;$plate.GrooveExtension=20;$plate.GrooveDepth=20
$c=Connection $plate 'c'
$m=[Axisnetextr.RebarMember]::new();$m.Uid='w';$m.Name='test';$m.Floor='1F';$m.FloorId='f';$m.Kind='wall';$m.Width=3000;$m.Height=3000;$m.Thickness=200;$m.Geometry=@(0,0,0,3000,0,0)
$r=[Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$c)
if($r.Count -ne 1 -or $r[0].Face -ne '面 A'){throw 'Wall face assignment failed'}
$min=($r[0].Points | ForEach-Object {$_[0]} | Measure-Object -Minimum).Minimum
$max=($r[0].Points | ForEach-Object {$_[0]} | Measure-Object -Maximum).Maximum
if([Math]::Abs($min-880) -gt .1 -or [Math]::Abs($max-1120) -gt .1){throw 'Groove expansion or placement incorrect'}
# A wall sharing the connection gets only its own portion, not the full cutter.
$m.Width=1000;$m.Geometry=@(0,0,0,1000,0,0)
$r=[Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$c)
if(($r[0].Points | Where-Object {$_[0] -gt 1000.01}).Count){throw 'Shared recess not clipped to member'}
$m.Geometry=@(0,1000,0,1000,1000,0)
if([Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$c).Count){throw 'Nonintersecting wall received recess'}
$m.Geometry=@(0,0,0,1000,0,0)
$sp=[Axisnetextr.EbSlabPlate]::new((Pt 500 500 3000),(Pt 600 500 3000),(Pt 500 500 3100),$true)
$sp.IsInitializing=$true;$sp.LightweightMode=$false;$sp.GrooveDepth=20;$sp.GrooveExt=20;$sp.BaseWidth=100;$sp.BaseHeight=200;$sp.CenterGap=20
$sc=Connection $sp 's'
$slab=[Axisnetextr.RebarMember]::new();$slab.Uid='sl';$slab.FloorId='f';$slab.Kind='slab';$slab.Width=1000;$slab.Height=1000;$slab.Thickness=150;$slab.Geometry=@(0,0,0,1000,0,0,1000,1000,0,0,1000,0);$slab.DetailParameters='{"Elevation":3000}'
$sr=[Axisnetextr.RebarNativeDrawings]::GrooveRegions($slab,$sc)
if($sr.Count -ne 1 -or $sr[0].Face -ne '顶面'){throw 'Slab elevation or top face failed'}
$p=[Axisnetextr.RebarProject]::new();$p.Model=[Axisnetextr.RebarModelSnapshot]::new();$p.Model.Fingerprint='f';$p.Model.Members.Add($m);$p.Model.Connections.Add($c)
$sheets=[Axisnetextr.RebarNativeDrawings]::Build($p,$null)
if(-not ($sheets[1].Items | Where-Object {$_.Role -eq '凹槽'})){throw 'No recess outlines'}
if(-not ($sheets[1].Items | Where-Object {$_.Text -match 'GB-.*深20'})){throw 'No plate-linked recess depth label'}
$key=[Axisnetextr.RebarNativeDrawings]::MemberTypeKey($p,$m)
$c.GrooveTriangles.Clear()
if($key -eq [Axisnetextr.RebarNativeDrawings]::MemberTypeKey($p,$m)){throw 'Recess change did not separate member type'}
'PASS actual cutter mesh, wall face, dimensions, shared-edge clipping, no false neighbour, slab elevation/top face, groove layer/depth labels and type identity'
# Corner L: one cutter intersects both perpendicular wall faces.
$lp=[Axisnetextr.EbLShapedPlate]::new((Pt 0 100 1500),(Pt 100 100 1500),(Pt 0 0 1500),(Pt 0 200 1500),(Pt -100 100 1500),$true)
$lp.IsInitializing=$true;$lp.Leg1Length=200;$lp.Leg2Length=200;$lp.PlateHeight=200;$lp.GrooveExtension=20;$lp.GrooveDepth=20
$lc=Connection $lp 'corner'
$m.Width=1000;$m.Geometry=@(0,0,0,1000,0,0)
if(-not [Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$lc).Count){throw 'Corner recess missing on first wall'}
$m.Geometry=@(-100,100,0,-100,1100,0)
if(-not [Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$lc).Count){throw 'Corner recess missing on perpendicular wall'}
# Wall-slab L: horizontal cutter leg belongs to slab top, vertical leg to wall face.
$vl=[Axisnetextr.EbVerticalLPlate]::new((Pt 500 100 3000),(Pt 600 100 3000),(Pt 500 0 3000),(Pt 500 100 2900),$true)
$vl.IsInitializing=$true;$vl.PlateWidth=200;$vl.WallLegLength=200;$vl.SlabLegLength=200;$vl.GrooveExt=20;$vl.GrooveDepth=20
$vc=Connection $vl 'wall-slab'
$slab.Geometry=@(0,100,0,1000,100,0,1000,1100,0,0,1100,0)
if(-not [Axisnetextr.RebarNativeDrawings]::GrooveRegions($slab,$vc).Count){throw 'Wall-slab L missing slab recess'}
$m.Geometry=@(0,0,3000,1000,0,3000)
if(-not [Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$vc).Count){throw 'Wall-slab L missing wall recess'}
$cp=[Axisnetextr.EbCoverPlate]::new((Pt 500 100 4500),(Pt 600 100 4500),(Pt 500 0 4500),$true)
$cp.IsInitializing=$true;$cp.PlateWidth=200;$cp.LegLength=300;$cp.GrooveExt=20;$cp.GrooveDepth=20
$cc=Connection $cp 'cover'
if(-not [Axisnetextr.RebarNativeDrawings]::GrooveRegions($m,$cc).Count){throw 'Cover plate recess missing'}
'PASS corner L both wall directions, wall-slab L both members, cover plate recess'

foreach($item in @($plate,$sp,$vl,$cp)){
 $item.LightweightMode=$false
 $full=[Axisnetextr.RebarNativeDrawings]::CaptureGrooveTriangles($item)
 $item.LightweightMode=$true
 if($item.GetCutSolids3D().Count -ne 0){throw 'Normal lightweight rendering changed'}
 $light=[Axisnetextr.RebarNativeDrawings]::CaptureGrooveTriangles($item)
 if($full.Count -ne $light.Count -or $light.Count -eq 0 -or -not $item.LightweightMode){throw 'Lightweight drawing extraction failed or changed source flag'}
}
'PASS lightweight display retained; full recess extracted for all four lightweight connection classes'