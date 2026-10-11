$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$p=[Axisnetextr.RebarProject]::new();$p.Model.Fingerprint='drawing-test'
$m=[Axisnetextr.RebarMember]::new();$m.Uid='wall';$m.Kind='wall';$m.Floor='1F';$m.FloorId='floor1';$m.Width=3000;$m.Height=2800;$m.Thickness=200;$m.Material='C30';$m.Geometry=@(0,0,0,3000,0,0)
$m.Openings.Add([double[]]@(1000,800,2000,2000))
foreach($face in @('A','B')){foreach($direction in @('水平','竖向')){$g=[Axisnetextr.RebarGroup]::new();$g.Face=$face;$g.Direction=$direction;$g.Diameter=12;$g.Spacing=200;$m.ExistingGroups.Add($g)}}
$p.Model.Members.Add($m)
$draft=[Axisnetextr.RebarWorkflow]::EditDraft($p,$m);$draft.Cover=25;$draft.SteelGrade='HRB400';[Axisnetextr.RebarWorkflow]::SaveDraft($p,$draft)
$slab=[Axisnetextr.RebarMember]::new();$slab.Uid='slab';$slab.Kind='slab';$slab.Floor='2F';$slab.FloorId='floor2';$slab.Width=3000;$slab.Height=2000;$slab.Thickness=120;$slab.Geometry=@(0,0,3000,3000,0,3000,3000,2000,3000,0,2000,3000);$p.Model.Members.Add($slab)
$c=[Axisnetextr.RebarConnection]::new();$c.Uid='plate1';$c.Floor='1F';$c.FloorId='floor1';$c.Geometry=@(0,0,1000);$c.Type='test slab plate';$c.Parameters='{"BaseWidth":190,"BaseHeight":190,"CenterGap":20,"BoltDiameter":20,"EdgeDist":50,"BoltNumPerSide":4,"PlateThickness":6}';$p.Model.Connections.Add($c)
$result=[Axisnetextr.RebarNativeDrawings]::Build($p,$null)
if($result.Count -ne 2){throw 'Missing floor sheets'}
$sheet=$result[0]
if(@($sheet.Items|Where-Object Kind -eq 'circle').Count -ne 9){throw 'Expected eight plate holes and one location marker'}
if([Axisnetextr.RebarNativeDrawings]::Build($p,'2F').Count -ne 1){throw 'Floor filter incorrect'}
if(@($sheet.Items|Where-Object {$_.Kind -notin @('line','text','circle')}).Count){throw 'Unexpected drawing entity type'}
'PASS two floor plans, floor filter, eight slab plate holes and standard primitive descriptors; native construction requires host project'
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new()
$method=[Axisnetextr.RebarNativeDrawings].GetMethod('DrawBars',[Reflection.BindingFlags]'NonPublic,Static')
$method.Invoke($null,@($s,$m,$m.ExistingGroups[1],25.0,0.0,0.0))|Out-Null
foreach($line in $s.Items){if($line.X -gt 969 -and $line.X -lt 2031 -and $line.Y -lt 2031 -and $line.Y2 -gt 769){throw 'Rebar centerline crosses opening clearance'}}
'PASS rebar segments stop before opening clearance'
$before=[Newtonsoft.Json.JsonConvert]::SerializeObject($p.Drafts)
$draft.ModelFingerprint='stale';$p.Drafts.Clear();$p.Drafts.Add($draft)
$stale=[Axisnetextr.RebarNativeDrawings]::Build($p,'1F')
if(-not ($stale[0].Items|Where-Object {$_.Text -like '*已过期*'})){throw 'Stale draft used without warning'}
$c.Parameters='{"PlateWidth":80,"LegLength":80,"BoltDiameter":20,"EdgeDist":5}'
$rejected=$false;try{[Axisnetextr.RebarNativeDrawings]::Build($p,'1F')|Out-Null}catch{$rejected=$true}
if(-not $rejected){throw 'Out of plate holes accepted'}
'PASS stale draft omitted and out-of-bounds holes rejected before host write'
# Render actual drawing primitives for visual review (not a CAD host integration test).
$canvas=[Windows.Controls.Canvas]::new();$canvas.Background=[Windows.Media.Brushes]::White
$all=$sheet.Items
$minX=($all|ForEach-Object {$_.X; if($_.Kind -eq 'line'){$_.X2}}|Measure-Object -Minimum).Minimum
$maxX=($all|ForEach-Object {$_.X; if($_.Kind -eq 'line'){$_.X2}}|Measure-Object -Maximum).Maximum+8000
$minY=($all|ForEach-Object {$_.Y; if($_.Kind -eq 'line'){$_.Y2}}|Measure-Object -Minimum).Minimum-500
$maxY=($all|ForEach-Object {$_.Y; if($_.Kind -eq 'line'){$_.Y2}}|Measure-Object -Maximum).Maximum+500
$scale=[Math]::Min(1600/($maxX-$minX),2000/($maxY-$minY))
foreach($item in $all){
 if($item.Kind -eq 'line'){$e=[Windows.Shapes.Line]::new();$e.X1=($item.X-$minX)*$scale;$e.Y1=($maxY-$item.Y)*$scale;$e.X2=($item.X2-$minX)*$scale;$e.Y2=($maxY-$item.Y2)*$scale;$e.Stroke=[Windows.Media.Brushes]::Black;$e.StrokeThickness=1}
 elseif($item.Kind -eq 'text'){$e=[Windows.Controls.TextBlock]::new();$e.Text=$item.Text;$e.FontSize=[Math]::Max(7,$item.Size*$scale);[Windows.Controls.Canvas]::SetLeft($e,($item.X-$minX)*$scale);[Windows.Controls.Canvas]::SetTop($e,($maxY-$item.Y)*$scale)}
 else{$e=[Windows.Shapes.Ellipse]::new();$e.Width=$item.Size*$scale;$e.Height=$item.Size*$scale;$e.Stroke=[Windows.Media.Brushes]::Blue;[Windows.Controls.Canvas]::SetLeft($e,($item.X-$minX-$item.Size/2)*$scale);[Windows.Controls.Canvas]::SetTop($e,($maxY-$item.Y-$item.Size/2)*$scale)}
 $canvas.Children.Add($e)|Out-Null
}
$canvas.Measure([Windows.Size]::new(1800,2200));$canvas.Arrange([Windows.Rect]::new(0,0,1800,2200));$canvas.UpdateLayout()
$bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(1800,2200,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($canvas)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap));$stream=[IO.File]::Create('F:\EasyBIM\tests\native-drawing-preview.png');try{$encoder.Save($stream)}finally{$stream.Dispose()}
'PASS rendered generated drawing primitives'
foreach($sc in @(20,50,100,200)){
 $h=[Axisnetextr.RebarNativeDrawings]::NativeTextHeight(100,$sc)
 if([Math]::Abs($h*$sc*1.5-100) -gt 0.001){throw 'View-scale text size incorrect'}
}
$layout=[Axisnetextr.RebarNativeDrawings+Sheet]::new()
for($i=0;$i -lt 12;$i++){$layout.BeginBlock();$layout.Rect(0,0,10000,2000)}
$layout.ArrangeBlocks()
for($i=0;$i -lt 12;$i++){for($j=$i+1;$j -lt 12;$j++){
 $a=$layout.Items[$i*4];$b=$layout.Items[$j*4]
 if([Math]::Abs($a.X-$b.X) -lt 10000 -and [Math]::Abs($a.Y-$b.Y) -lt 2000){throw 'Drawing blocks overlap'}
}}
if(($layout.Items | Measure-Object Y -Minimum).Minimum -lt -20000){throw 'Blocks still arranged as long single column'}
'PASS 20/50/100/200 text scale conversion and 12 detail blocks wrap without overlap'
