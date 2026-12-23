trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
public static class ArrangementResolver {
 public static void Install() {
  AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
   string p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");
   return File.Exists(p)?Assembly.LoadFrom(p):null;
  };
 }
}
"@
[ArrangementResolver]::Install()
$taskSdk='D:\EasyBIM\CSWADI EasyBIM'
[Reflection.Assembly]::LoadFrom((Join-Path $taskSdk 'Newtonsoft.Json.dll')) | Out-Null
$taskDll=if($env:EASYBIM_TEST_PLUGIN_DLL){$env:EASYBIM_TEST_PLUGIN_DLL}else{'F:\EasyBIM\Axisnetextr\bin\repair0923b\Axisnetextr.dll'}
[Reflection.Assembly]::LoadFrom($taskDll) | Out-Null

$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$original=[Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(120,40,0),[GuiDB.DbPt]::new(1560,40,0),0)
$original.IsInitializing=$true
$original.IsDoor=$false;$original.OpeningWidth=1440;$original.OpeningHeight=1520;$original.SillHeight=810;$original.WallThickness=180
$original.IsInitializing=$false
$copy=[Axisnetextr.Cmd_06_ModularSlicing+BimElementFactory]::SafeCloneHole($original)
if($copy.IsInitializing -or $copy.IsDoor -or $copy.OpeningWidth -ne 1440 -or $copy.OpeningHeight -ne 1520 -or $copy.SillHeight -ne 810 -or $copy.WallThickness -ne 180 -or [object]::ReferenceEquals($copy.ConPts[0],$original.ConPts[0])){throw 'Opening properties or geometry not copied'}
'PASS detached opening keeps dimensions and independent control points' 
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$null,$null)
function MakeWall($x1,$y1,$x2,$y2,$z=0) {
 $w=[Axisnetextr.EbWallPanel]::new([GuiDB.DbPt]::new($x1,$y1,$z),[GuiDB.DbPt]::new($x2,$y2,$z),$z,($z+3000),$false)
 $w.Thickness=200;$w.ArrangementSchemeId='fixture';return $w
}
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$walls.Add((MakeWall 0 0 6000 0));$walls.Add((MakeWall 6000 0 6000 6000));$walls.Add((MakeWall 6000 6000 0 6000));$walls.Add((MakeWall 0 6000 0 0));$walls.Add((MakeWall 3000 0 3000 6000))
$resolve=$pipeline.GetType().GetMethod('ResolveLayoutAxes',$flags)
$resolve.Invoke($pipeline,(,$walls)) | Out-Null
$split=$pipeline.GetType().GetMethod('PreSplitMacroWalls',$flags).Invoke($pipeline,(,$walls))
if(@($split | Where-Object {$_.Item2.UniqueId -eq $walls[0].UniqueId}).Count -ne 2){throw 'T junction did not split the through wall'}
$axisStart=$pipeline.GetType().GetMethod('GetAxisStart',$flags);$axisEnd=$pipeline.GetType().GetMethod('GetAxisEnd',$flags)
$start=$axisStart.Invoke($pipeline,@($walls[1]));if($start.X -ne 6000 -or $start.Y -ne 0){throw 'L junction was shortened by half thickness'}
'PASS T through-wall splits and L endpoints retain intersection'
$nodeGate=$pipeline.GetType().GetMethod('ValidateNodeBreaks',$flags)
$broken=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();$broken.Add($walls[0]);$caught=$false
try{$nodeGate.Invoke($pipeline,@($broken,$walls))|Out-Null}catch{$caught=$true}
if(-not $caught){throw 'Unsplit T wall passed the final node gate'}
$valid=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();foreach($row in $split){$valid.Add($row.Item1)}
$nodeGate.Invoke($pipeline,@($valid,$walls))|Out-Null
'PASS final node gate rejects unsplit through-wall and accepts pre-split walls'

$construct=$pipeline.GetType().GetMethod('ConstructionFor',$flags)
$ground=$construct.Invoke($pipeline,@($walls[0],$walls,$true,$true,$false))
$middle=$construct.Invoke($pipeline,@($walls[0],$walls,$true,$false,$false))
$roof=$construct.Invoke($pipeline,@($walls[0],$walls,$true,$false,$true))
$inner=$construct.Invoke($pipeline,@($walls[4],$walls,$false,$false,$false))
if(-not $ground.HasNotch -or -not $ground.HasRabbet -or $ground.HasBottomRabbet -or [int]$ground.NotchSide -ne 0){throw 'Ground floor construction is wrong'}
if(-not $middle.HasBottomRabbet -or -not $middle.HasRabbet){throw 'Middle floor construction is wrong'}
if(-not $roof.HasParapetWall -or $roof.HasRabbet -or -not $roof.HasBottomRabbet){throw 'Roof construction is wrong'}
if($inner.HasNotch -or $inner.HasRabbet -or $inner.HasBottomRabbet -or $inner.TopBaseElev -ne (3000-$walls[4].LapDepth)){throw 'Interior construction is wrong'}
$reverse=MakeWall 6000 0 0 0;$walls[0]=$reverse;$resolve.Invoke($pipeline,(,$walls))|Out-Null
$rev=$construct.Invoke($pipeline,@($reverse,$walls,$true,$true,$false))
if([int]$rev.NotchSide -ne 1){throw 'Reversed wall has inverted inside/outside'}
'PASS ground, middle, roof, interior and reversed-wall construction'
$pipeline.ConstructionLapWidthMm=90;$pipeline.ConstructionLapDepthMm=120;$pipeline.ConstructionParapetHeightMm=750
$custom=$construct.Invoke($pipeline,@($reverse,$walls,$true,$false,$true))
if($custom.LapWidth -ne 90 -or $custom.LapDepth -ne 120 -or $custom.ParapetWallHeight -ne 750){throw 'Slicing-stage construction parameters not applied'}
$pipeline.ConstructionLapWidthMm=$null;$pipeline.ConstructionLapDepthMm=$null;$pipeline.ConstructionParapetHeightMm=$null
'PASS slicing-stage construction dimensions applied'

$graph=Get-Content 'F:\PrecastSplitting\results\p5c1_building_graph\2026-09-23\20260923T031638962Z_building_coordination_graph.json' -Raw | ConvertFrom-Json
$actual=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
foreach($stack in $graph.wall_stacks){foreach($item in $stack.physical_walls){
 $w=MakeWall $item.axis_start_mm.x $item.axis_start_mm.y $item.axis_end_mm.x $item.axis_end_mm.y $item.bottom_elevation_mm
 $w.TopBaseElev=$item.top_elevation_mm;$w.Thickness=$item.thickness_mm;$w.UniqueId=$item.wall_uid;$actual.Add($w)
}}
$resolve.Invoke($pipeline,(,$actual))|Out-Null
$outer=$pipeline.GetType().GetMethod('DetectOuterWalls',$flags).Invoke($pipeline,(,$actual))
$roofIds=$pipeline.GetType().GetMethod('DetectParapetWalls',$flags).Invoke($pipeline,@($actual,$outer))
$bottom=($actual|Measure-Object BotBaseElev -Minimum).Minimum
foreach($w in $actual){
 $floor=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();foreach($fw in $actual){if([Math]::Abs($fw.BotBaseElev-$w.BotBaseElev) -lt 1){$floor.Add($fw)}}
 $construction=$construct.Invoke($pipeline,@($w,$floor,$outer.Contains($w.UniqueId),($w.BotBaseElev -eq $bottom),$roofIds.Contains($w.UniqueId)))
 if($construction.HasParapetWall -and $construction.HasRabbet){throw 'Actual graph has conflicting roof details'}
}
'PASS actual saved graph per-floor construction and direction checks'
$window=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$window.FindName('cmbAlgorithmMode').SelectedIndex=3
if($window.FindName('txtVerticalGap').IsEnabled){throw 'Fixed joint width is still editable'}
$window.FindName('cmbAlgorithmMode').SelectedIndex=0
if(-not $window.FindName('txtVerticalGap').IsEnabled -or -not $window.FindName('txtSlabGap').IsEnabled){throw 'Custom joint width is disabled'}
$parseGaps=$window.GetType().GetMethod('TryRuleGaps',$flags)
$window.FindName('txtVerticalGap').Text='18.5'
$window.FindName('txtSlabGap').Text='12'
$window.FindName('cmbTransportMode').SelectedIndex=1
$window.FindName('cmbAlgorithmMode').SelectedIndex=3
if($window.FindName('txtVerticalGap').Text -ne '20' -or $window.FindName('txtSlabGap').Text -ne '10'){throw 'Custom draft changed fixed gaps'}
$window.FindName('cmbAlgorithmMode').SelectedIndex=0
$values=[object[]]@([double]0,[double]0)
if(-not $parseGaps.Invoke($window,$values) -or $values[0] -ne 18.5 -or $values[1] -ne 12){throw 'Custom draft lost during mode change'}
foreach($bad in @('','0','-2','NaN','1,000','1e500')){
 $window.FindName('txtSlabGap').Text=$bad
 if($parseGaps.Invoke($window,$values)){throw "Bad joint width accepted: $bad"}
}
'PASS editable joint widths, transport switch, fixed mode isolation and invalid numbers' 
$window.FindName('cmbAlgorithmMode').SelectedIndex=3
$out='F:\EasyBIM\Axisnetextr\tests\repair0923b-artifacts';[IO.Directory]::CreateDirectory($out)|Out-Null
foreach($size in @(@(1080,800),@(900,650))) {
 $root=$window.Content;$root.Measure([Windows.Size]::new($size[0],$size[1]));$root.Arrange([Windows.Rect]::new(0,0,$size[0],$size[1]));$root.UpdateLayout()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($size[0],$size[1],96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create((Join-Path $out ('slicing-'+$size[0]+'.png')));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$window.Close()
'PASS slicing UI mode controls and responsive render'





