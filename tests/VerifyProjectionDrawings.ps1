$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
function Pt($x,$y,$z){[GuiDB.DbPt]::new($x,$y,$z)}
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$s.AlignedDimension(0,0,300,400,250)
$text=@($s.Items | Where-Object Kind -eq 'text')[0]
if($text.Text -ne '500' -or [Math]::Abs($text.Size-62.5) -gt .001 -or [Math]::Abs($text.Angle-[Math]::Atan2(400,300)) -gt 1e-6){throw 'Dimension value, paper height or rotation wrong'}
foreach($scale in @(20,25,50)){$q=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$q.PlotScale=$scale;$q.AlignedDimension(0,0,1000,0,10*$scale);$t=@($q.Items|Where-Object Kind -eq 'text')[0];if($t.Size/$scale -ne 2.5){throw 'Inconsistent paper text height'}}
$profile=[Collections.Generic.List[GuiDB.DbPt]]@((Pt 0 0 0),(Pt 1000 0 0),(Pt 1000 2000 0),(Pt 0 2000 0))
$mesh=[Axisnetextr.RebarNativeDrawings]::ReadSurfaceTriangles([EB3DDB.Solid]::new($profile,200,(Pt 0 0 1)))
$section=[Axisnetextr.RebarNativeDrawings+Sheet]::new();[Axisnetextr.RebarNativeDrawings]::DrawMeshSection($section,$mesh,0,500,0,0)
$xs=@($section.Items|ForEach-Object {$_.X;$_.X2});$ys=@($section.Items|ForEach-Object {$_.Y;$_.Y2})
if(($xs|Measure-Object -Maximum).Maximum -ne 200 -or ($ys|Measure-Object -Maximum).Maximum -ne 2000){throw 'Section axes or true dimensions incorrect'}
$projection=[Axisnetextr.RebarNativeDrawings+Sheet]::new();[Axisnetextr.RebarNativeDrawings]::ProjectSurface($projection,$mesh,0,0,0,$false)
if($projection.Items | Where-Object {[Math]::Abs($_.X2-$_.X) -gt .01 -and [Math]::Abs($_.Y2-$_.Y) -gt .01}){throw 'Triangulation diagonals leaked into orthographic view'}
$hidden=[Axisnetextr.RebarNativeDrawings+Sheet]::new();[Axisnetextr.RebarNativeDrawings]::ProjectSurface($hidden,$mesh,0,0,0,$true)
if($hidden.Items.Count -eq 0 -or @($hidden.Items|Where-Object {-not $_.Hidden}).Count){throw 'Hidden edges lost native dash flag'}
$p=[Axisnetextr.RebarProject]::new();$p.Model.Fingerprint='projection'
$m=[Axisnetextr.RebarMember]::new();$m.Uid='w';$m.Kind='wall';$m.IsExterior=$true;$m.Floor='1F';$m.FloorId='f';$m.Width=1000;$m.Height=2000;$m.Thickness=200;$m.Geometry=@(0,0,0,1000,0,0)
$wallProfile=[Collections.Generic.List[GuiDB.DbPt]]@((Pt 0 -100 0),(Pt 1000 -100 0),(Pt 1000 100 0),(Pt 0 100 0))
$m.SurfaceTriangles=[Axisnetextr.RebarNativeDrawings]::ReadSurfaceTriangles([EB3DDB.Solid]::new($wallProfile,2000,(Pt 0 0 1)));$p.Model.Members.Add($m)
$views=[Axisnetextr.RebarNativeDrawings]::Build($p,$null)[1]
foreach($title in @('主视图','俯视图','左视图','1—1 剖面图','2—2 剖面图')){if(-not ($views.Items|Where-Object {$_.Text -like "*$title*"})){throw "Missing $title"}}
if($views.Items|Where-Object {$_.X -eq [double]::NaN}){throw 'Nonfinite primitives'}
'PASS dimension value/angle/paper scale, true mesh sections, triangulation edge removal, dashed hidden edges and orthographic view set'
$d=[Axisnetextr.RebarDraft]::new();$d.MemberUid=$m.Uid;$d.ModelFingerprint=$p.Model.Fingerprint;$d.Cover=25;$d.SteelGrade='HRB400'
foreach($face in @('面 A','面 B')){foreach($direction in @('水平','竖向')){$g=[Axisnetextr.RebarGroup]::new();$g.Face=$face;$g.Direction=$direction;$g.Diameter=12;$g.Spacing=200;$g.CentreDepth=31;if($direction -eq '竖向'){$g.CentreDepth=43};$d.Groups.Add($g)}}
$p.Drafts.Add($d)
$sec=[Axisnetextr.RebarNativeDrawings+Sheet]::new();[Axisnetextr.RebarNativeDrawings]::DrawReinforcementSection($sec,$m,$d,1,1000,0,0)
if(@($sec.Items|Where-Object Kind -eq 'circle').Count -ne 10){throw 'Expected five vertical bars on each face'}
if(@($sec.Items|Where-Object {$_.Kind -eq 'circle' -and $_.Y -notin @(43,157)}).Count){throw 'Back face depth reversed incorrectly'}
$d.Groups[1].CentreDepth=31;$rejected=$false;try{[Axisnetextr.RebarNativeDrawings]::DrawReinforcementSection($sec,$m,$d,1,1000,0,0)}catch{$rejected=$true};if(-not $rejected){throw 'Overlapping crossed layers accepted'};$d.Groups[1].CentreDepth=43
$views=[Axisnetextr.RebarNativeDrawings]::Build($p,$null)[1]
foreach($title in @('3—3 配筋剖面图','4—4 配筋剖面图')){if(-not ($views.Items|Where-Object {$_.Text -like "*$title*"})){throw "Missing $title"}}
'PASS reinforcement sections use explicit face depths, reject crossed layers and produce both section directions'
$canvas=[Windows.Controls.Canvas]::new();$canvas.Background=[Windows.Media.Brushes]::White
$all=$views.Items
$minX=($all|ForEach-Object {$_.X;if($_.Kind -eq 'line'){$_.X2}}|Measure-Object -Minimum).Minimum-200
$maxX=($all|ForEach-Object {$_.X;if($_.Kind -eq 'line'){$_.X2}}|Measure-Object -Maximum).Maximum+1000
$minY=($all|ForEach-Object {$_.Y;if($_.Kind -eq 'line'){$_.Y2}}|Measure-Object -Minimum).Minimum-500
$maxY=($all|ForEach-Object {$_.Y;if($_.Kind -eq 'line'){$_.Y2}}|Measure-Object -Maximum).Maximum+500
$scale=[Math]::Min(2200/($maxX-$minX),1400/($maxY-$minY))
foreach($item in $all){
 $brush=[Windows.Media.Brushes]::Black;if($item.Role -eq '尺寸'){$brush=[Windows.Media.Brushes]::ForestGreen};if($item.Role -eq '钢筋'){$brush=[Windows.Media.Brushes]::Red}
 if($item.Kind -eq 'line'){$e=[Windows.Shapes.Line]::new();$e.X1=($item.X-$minX)*$scale;$e.Y1=($maxY-$item.Y)*$scale;$e.X2=($item.X2-$minX)*$scale;$e.Y2=($maxY-$item.Y2)*$scale;$e.Stroke=$brush;$e.StrokeThickness=.7}
 elseif($item.Kind -eq 'text'){$e=[Windows.Controls.TextBlock]::new();$e.Text=$item.Text;$e.FontSize=$item.Size*$scale;$e.Foreground=$brush;$e.RenderTransform=[Windows.Media.RotateTransform]::new(-$item.Angle*180/[Math]::PI);[Windows.Controls.Canvas]::SetLeft($e,($item.X-$minX)*$scale);[Windows.Controls.Canvas]::SetTop($e,($maxY-$item.Y)*$scale-$e.FontSize)}
 else{$e=[Windows.Shapes.Ellipse]::new();$e.Width=$item.Size*$scale;$e.Height=$item.Size*$scale;$e.Stroke=$brush;[Windows.Controls.Canvas]::SetLeft($e,($item.X-$minX-$item.Size/2)*$scale);[Windows.Controls.Canvas]::SetTop($e,($maxY-$item.Y-$item.Size/2)*$scale)}
 $canvas.Children.Add($e)|Out-Null
}
$canvas.Measure([Windows.Size]::new(2300,1500));$canvas.Arrange([Windows.Rect]::new(0,0,2300,1500));$canvas.UpdateLayout()
$bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(2300,1500,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($canvas)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap));$file=[IO.File]::Create((Join-Path (Get-Location) 'tests/projection-drawing-preview.png'));try{$encoder.Save($file)}finally{$file.Dispose()}