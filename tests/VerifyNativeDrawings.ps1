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
if($result.Count -ne 4){throw 'Missing floor sheets'}
$sheet=@($result | Where-Object {-not $_.AtModelCoordinates -and $_.FloorId -eq "floor1"})[0]
if(@($sheet.Items|Where-Object Kind -eq 'circle').Count -ne 8){throw 'Expected eight plate holes without a duplicate layout marker'}
if([Axisnetextr.RebarNativeDrawings]::Build($p,'2F').Count -ne 2){throw 'Floor filter incorrect'}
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
if(-not ($stale[1].Items|Where-Object {$_.Text -like '*已过期*'})){throw 'Stale draft used without warning'}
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
$roles=@($sheet.Items | Select-Object -ExpandProperty Role -Unique)
if($roles.Count -ne 7 -or $roles -notcontains '图框' -or @($sheet.Items | Where-Object {[string]::IsNullOrEmpty($_.Role)}).Count){throw 'Missing drawing role classification'}
$colors=@($roles | ForEach-Object {[Axisnetextr.RebarNativeDrawings]::RoleColor($_)} | Select-Object -Unique)
if($colors.Count -ne 7 -or $colors -contains 7){throw 'Drawing roles not differentiated by color'}
'PASS seven semantic drawing roles, including borders, use distinct non-white colors'
$c.Parameters='{"BaseWidth":190,"BaseHeight":190,"CenterGap":20,"BoltDiameter":20,"EdgeDist":50,"BoltNumPerSide":4,"PlateThickness":6}'
$m.DetailParameters='{"Thickness":200,"HasNotch":true,"LapWidth":100,"LapDepth":150,"HasRabbet":true,"RabbetTopWidth":50,"RabbetBottomWidth":30,"RabbetDepth":30,"HasBottomRabbet":true,"BottomRabbetTopWidth":50,"BottomRabbetBottomWidth":30,"BottomRabbetDepth":30}'
$draft.ModelFingerprint='drawing-test';$draft.Cover=25;$draft.Groups[0].Locked=$true
$detailed=[Axisnetextr.RebarNativeDrawings]::Build($p,'1F')[1]
if(-not ($detailed.Items | Where-Object {$_.Text -like '*人工锁定*'})){throw 'Locked reinforcement not labelled'}
if(-not ($detailed.Items | Where-Object {$_.Text -like '*构造截面*'})){throw 'Construction section absent'}

$draft.Cover=$null
$missingCover=[Axisnetextr.RebarNativeDrawings]::Build($p,'1F')[1]
if(-not ($missingCover.Items | Where-Object {$_.Text -like '*保护层未填写*'})){throw 'Missing cover silently hides bars'}
if(-not ($missingCover.Items | Where-Object {$_.Text -like '*人工锁定*'})){throw 'Missing cover hides saved locked parameters'}
if($missingCover.Items | Where-Object {$_.Role -eq '钢筋'}){throw 'Invented bar positioning without cover'}
'PASS construction section and rabbet dimensions; locked parameters shown; missing cover explicit without invented reinforcement positions'
$lockProject=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($p),[Axisnetextr.RebarProject])
$secondMember=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($m),[Axisnetextr.RebarMember])
$secondMember.Uid="wall-repeat"
$lockProject.Model.Members.Add($secondMember)
$otherDraft=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($draft),[Axisnetextr.RebarDraft])
$otherDraft.MemberUid=$secondMember.Uid
$lockProject.Drafts[0].Groups[0].Locked=$false
$lockProject.Drafts.Add($otherDraft)
$lockPage=[Axisnetextr.RebarNativeDrawings]::Build($lockProject,'1F')[1]
$notes=@($lockPage.Items | Where-Object {$_.Text -like '*人工锁定*'})
if($notes.Count -ne 1 -or $notes[0].Text -notlike '*①*1/2 件*'){throw 'Type representative concealed partial lock'}
$lockProject.Model.Fingerprint="another-model"
if([Axisnetextr.RebarNativeDrawings]::Build($lockProject,'1F')[1].Items | Where-Object {$_.Text -like '*人工锁定*'}){throw 'Stale lock published'}
'PASS one shared type distinguishes one locked member out of two, excludes stale locks' 
$door=[Axisnetextr.RebarMember]::new();$door.Kind='wall';$door.Width=3000;$door.Height=2800;$door.Openings.Add([double[]]@(900,0,1900,2100))
$doorSheet=[Axisnetextr.RebarNativeDrawings+Sheet]::new()
[Axisnetextr.RebarNativeDrawings]::DrawPanelFace($doorSheet,$door,0,0,$true)
$edges=@($doorSheet.Items | Where-Object {$_.Kind -eq 'line' -and $_.Role -eq '轮廓'})
if($edges | Where-Object {$_.Y -eq 0 -and $_.Y2 -eq 0 -and [Math]::Min($_.X,$_.X2) -lt 1900 -and [Math]::Max($_.X,$_.X2) -gt 900}){throw 'Door sill incorrectly closed'}
foreach($value in @('900','1000','1100','2100','700','3000','2800')){
 if(-not ($doorSheet.Items | Where-Object {$_.Role -eq '尺寸' -and $_.Text -eq $value})){throw "Missing door dimension $value"}
}
if(-not ($edges | Where-Object {$_.Y -eq 2100 -and $_.Y2 -eq 2100 -and $_.X -eq 900 -and $_.X2 -eq 1900})){throw 'Missing opening lintel outline'}
'PASS door outline remains open at bottom; opening width, height, offsets and overall dimension chains present'
$types=[Axisnetextr.RebarProject]::new();$types.Model.Fingerprint='types-fixture'
foreach($id in @('one','two','three')){
 $v=[Axisnetextr.RebarMember]::new();$v.Uid=$id;$v.Kind='wall';$v.IsExterior=$true;$v.Width=3000;$v.Height=2800;$v.Thickness=200;$v.Material='C30';$v.Floor='1F';$v.FloorId='floor1';$v.Geometry=@(0,0,0,3000,0,0)
 if($id -eq 'two'){$v.Geometry=@(10000,0,3000,13000,0,3000);$v.Floor='2F';$v.FloorId='floor2'}
 if($id -eq 'three'){$v.Openings.Add([double[]]@(1000,0,2000,2100))}
 $types.Model.Members.Add($v)
}
$k1=[Axisnetextr.RebarNativeDrawings]::MemberTypeKey($types,$types.Model.Members[0]);$k2=[Axisnetextr.RebarNativeDrawings]::MemberTypeKey($types,$types.Model.Members[1]);$k3=[Axisnetextr.RebarNativeDrawings]::MemberTypeKey($types,$types.Model.Members[2])
if($k1 -ne $k2 -or $k1 -eq $k3){throw 'Type identity depends on placement or ignores openings'}
$typeSheets=[Axisnetextr.RebarNativeDrawings]::Build($types,$null)
$details=@($typeSheets | Where-Object {-not $_.AtModelCoordinates})
$titles=@($details | ForEach-Object {$_.Items} | Where-Object {$_.Text -match '^W(M)?Q-\d+  C30  数量'})
if($titles.Count -ne 2){throw 'Identical type drawn repeatedly across floors'}
$plans=@($typeSheets | Where-Object AtModelCoordinates)
if($plans | ForEach-Object {$_.Items} | Where-Object {$_.Role -eq '轮廓'}){throw 'Plan duplicates model outlines'}
if(-not ($plans[1].Items | Where-Object {$_.Kind -eq 'text' -and $_.X -gt 10000})){throw 'Plan labels moved away from original model coordinates'}
$again=[Axisnetextr.RebarNativeDrawings]::Build($types,'2F')
if(-not ($again[1].Items | Where-Object {$_.Text -match '^WQ-\d+  C30  数量 2'})){throw 'Selected floor does not receive required type detail'}
'PASS type identity ignores translation/floor, distinguishes openings, draws once across floors and annotates original plan without copying outlines'
$ca=[Axisnetextr.RebarConnection]::new();$ca.Uid='ca';$ca.Type='straight';$ca.Parameters='{"PlateWidth":200,"BoltDiameter":20,"LayoutSourceWallUid":"a"}'
$cb=[Axisnetextr.RebarConnection]::new();$cb.Uid='cb';$cb.Type='straight';$cb.Parameters='{"LayoutSourceWallUid":"b","BoltDiameter":20,"PlateWidth":200}'
if([Axisnetextr.RebarNativeDrawings]::PlateTypeKey($ca) -ne [Axisnetextr.RebarNativeDrawings]::PlateTypeKey($cb)){throw 'Same plate separated by UID or JSON ordering'}
$cb.Parameters='{"PlateWidth":200,"BoltDiameter":24}'
if([Axisnetextr.RebarNativeDrawings]::PlateTypeKey($ca) -eq [Axisnetextr.RebarNativeDrawings]::PlateTypeKey($cb)){throw 'Different plate holes merged'}
'PASS plate type ignores placement provenance and JSON order, preserves hole diameter distinction'
