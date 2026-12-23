$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
function CollectNodes($items) {
 return [Axisnetextr.SlicingQuantityCollector]::Collect([Axisnetextr.ConnectionModelAccess]::new($view,$items),[Axisnetextr.SlicingCostProfile]::new(),20,10)
}
# A stairwell with no slab still has two-sided through-wall straight plates.
$stair=[Collections.Generic.List[GuiDB.DbElement]]::new()
$low=Wall 0 0 2000 0 'stair-low';$upper=Wall 0 0 2000 0 'stair-upper';$upper.BotBaseElev=3000;$upper.TopBaseElev=6000
$stair.Add($low);$stair.Add($upper)
$stairPreview=[Axisnetextr.ConnectionModelAccess]::new($view,$stair)
$stairResult=[Axisnetextr.SlicingQuantityCollector]::Collect($stairPreview,[Axisnetextr.SlicingCostProfile]::new(),20,10)
if(@($stairPreview.Elements | Where-Object {$_ -is [Axisnetextr.EbStraightPlate]}).Count -lt 2){throw 'No-slab wall connection was only marked complete without plates'}
'PASS no-slab upper wall registered after actual plates'
# Both 500 mm door limbs accommodate a 190 mm plate, with 100 mm edge clearance.
# The old gate compared the already-shrunk 305 mm center interval to 390 mm.
$doorItems=[Collections.Generic.List[GuiDB.DbElement]]::new()
$doorWall=Wall 0 0 2000 0 'door-500';$doorItems.Add($doorWall);$doorItems.Add((Slab 0 2000))
$doorUpper=Wall 0 0 2000 0 'upper-door';$doorUpper.BotBaseElev=3000;$doorUpper.TopBaseElev=6000;$doorItems.Add($doorUpper)
$door=[Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(500,0,3000),[GuiDB.DbPt]::new(1500,0,3000),3000);$door.IsDoor=$true;$doorItems.Add($door)
$doorResult=CollectNodes $doorItems
if(-not ($doorResult.Quantities|Where-Object {$_.Key.StartsWith('assembly:') -and $_.Quantity -gt 0})){throw 'Door fixture passed with no composite nodes'}
'PASS feasible 500 mm door limbs produce actual nodes'
# 300 mm limbs genuinely cannot fit the required footprint; retain the failure gate.
$door.OpeningWidth=1400
if ($door.ConPts[0].X -ne 300 -or $door.ConPts[1].X -ne 1700) { throw 'Door test geometry does not match opening width' }
$failed=$false
try{CollectNodes $doorItems|Out-Null}catch{$failed=$_.Exception.ToString().Contains('空间不足墙肢') -and $_.Exception.ToString().Contains('door-500') -and $_.Exception.ToString().Contains('300、300 mm') -and $_.Exception.ToString().Contains('upper-door')}
if(-not $failed){throw 'Unsafe narrow limbs were accepted or diagnostic lost source ID'}
'PASS genuinely narrow limbs remain blocked with source-wall diagnostics'
$floors=[Collections.Generic.List[Axisnetextr.SlicingFloorConstruction]]::new()
for($i=0;$i -lt 3;$i++){$f=[Axisnetextr.SlicingFloorConstruction]::new();$f.ElevationMm=3000*$i;$f.Label="第 $($i+1) 层`n标高 $($i*3) m";$f.IsGround=$i -eq 0;$floors.Add($f)}
$window=[Axisnetextr.SlicingConstructionWindow]::new($floors)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$list=$window.GetType().GetField('floorList',$flags).GetValue($window)
$widthBox=$window.GetType().GetField('width',$flags).GetValue($window)
$widthBox.Text='80';$list.SelectedIndex=1;$widthBox.Text='90'
if($window.Floors[0].LapWidthMm -ne 80 -or $window.Floors[1].LapWidthMm -ne 90 -or $floors[0].LapWidthMm -ne 100){throw 'Floor editing leaks or loses values'}
$widthBox.Text='NaN';$list.SelectedIndex=2
if($list.SelectedIndex -ne 1){throw 'Invalid edit silently discarded on floor change'}
$widthBox.Text='90'
$toggle=$window.GetType().GetField('overrideRabbets',$flags).GetValue($window)
$fields=$window.GetType().GetField('rabbetFields',$flags).GetValue($window)
$toggle.IsChecked=$true
$toggle.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
$fields['RabbetDepth'].Text='42'
$list.SelectedIndex=2
if($window.Floors[1].RabbetDepth -ne 42 -or -not $window.Floors[1].OverrideRabbets -or $window.Floors[2].OverrideRabbets -or $floors[1].OverrideRabbets){throw 'Per-floor rabbet editing lost values or leaked into input'}
$list.SelectedIndex=1
if($fields['RabbetDepth'].Text -ne '42'){throw 'Rabbet edit did not survive floor switch'}
'PASS rabbet edit isolation and floor switch persistence'
$out=Join-Path $PSScriptRoot 'ui-artifacts\construction';[IO.Directory]::CreateDirectory($out)|Out-Null
$kind=$window.GetType().GetField('kind',$flags).GetValue($window)
foreach($mode in @(0,1,2)){
 $kind.SelectedIndex=$mode
 $root=$window.Content;$root.Measure([Windows.Size]::new(920,610));$root.Arrange([Windows.Rect]::new(0,0,920,610));$root.UpdateLayout()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(920,610,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $back=[Windows.Media.DrawingVisual]::new();$draw=$back.RenderOpen();$draw.DrawRectangle($window.Background,$null,[Windows.Rect]::new(0,0,920,610));$draw.Close();$bmp.Render($back);$bmp.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create((Join-Path $out "construction-$mode.png"));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$window.Close()
'PASS independent floor edit, cancel isolation, invalid input retention and three 3D renders'
