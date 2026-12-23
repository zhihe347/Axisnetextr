$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$outDir='F:\EasyBIM\Axisnetextr\tests\drawing-20261018'
[IO.Directory]::CreateDirectory($outDir)|Out-Null
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Field($obj,$name){return ,($obj.GetType().GetField($name,$flags).GetValue($obj))}
function Call($obj,$name,[object[]]$values){$obj.GetType().GetMethod($name,$flags).Invoke($obj,$values)}
function SetField($obj,$name,$value){$obj.GetType().GetField($name,$flags).SetValue($obj,$value)}
function Render($window,$width,$height,$name){
 $root=$window.Content;$root.Measure([Windows.Size]::new($width,$height));$root.Arrange([Windows.Rect]::new(0,0,$width,$height));$root.UpdateLayout()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create((Join-Path $outDir $name));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText("$PSScriptRoot\workflow-20261017\fixture.json"),[Axisnetextr.ArchitecturalProject])
$f=$p.Sources[0];$sheet=[Axisnetextr.DrawingSheet]::new();$sheet.Path=$f.Path;$sheet.FileHash=$f.FileHash
foreach($v in @(@(8900,9000,9100,9000,'CUSTOM-AXIS'),@(9000,8900,9000,9100,'CUSTOM-AXIS'),@(9400,9500,9600,9500,'A-WALL'),@(9500,9400,9500,9600,'A-WALL'))){$l=[Axisnetextr.DrawingStroke]::new();$l.X1=$v[0];$l.Y1=$v[1];$l.X2=$v[2];$l.Y2=$v[3];$l.Layer=$v[4];$sheet.Lines.Add($l)}
$f.AxisLayer='CUSTOM-AXIS';$f.WallLayer='A-WALL';$p.Drawings.Clear();$p.Drawings.Add($sheet)
$w=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$p,2)
Call $w 'BeginAdd' @('楼板区域')|Out-Null
SetField $w 'scale' ([double]1)
Call $w 'RebuildCapture' @()|Out-Null
$hit=Call $w 'Capture' @([Windows.Point]::new(9000,9000))
if($null -eq $hit -or $hit.Kind -ne '交点' -or $hit.X -ne 9000){throw 'Default capture misses custom axis intersection'}
'PASS default source captures calibrated axis intersection'
# Uncalibrated vendor layers and unnamed layers must work in both drawing and base-point modes.
if((Field $w 'snapSource').SelectedItem -ne '全部底图'){throw 'Default source must be all drawing lines'}
foreach($v in @(@(9900,10000,10100,10000,'设计院自定义_定位'),@(10000,9900,10000,10100,''))){$l=[Axisnetextr.DrawingStroke]::new();$l.X1=$v[0];$l.Y1=$v[1];$l.X2=$v[2];$l.Y2=$v[3];$l.Layer=$v[4];$sheet.Lines.Add($l)}
foreach($pickMode in @('polygon','base')){
 SetField $w 'mode' $pickMode
 Call $w 'RebuildCapture' @()|Out-Null
 $hit=Call $w 'Capture' @([Windows.Point]::new(10000,10000))
 if($null -eq $hit -or $hit.Kind -ne '交点' -or $hit.X -ne 10000 -or $hit.Y -ne 10000){throw "Arbitrary layers missed in $pickMode mode"}
}
'PASS arbitrary and unnamed layers captured without calibration, including base-point mode'
SetField $w 'onePickSource' '仅轴网';Call $w 'RebuildCapture' @()|Out-Null
if($null -ne (Call $w 'Capture' @([Windows.Point]::new(10000,10000)))){throw 'One-pick axis filter ignored'}
SetField $w 'onePickSource' $null
SetField $w 'mode' 'polygon'
(Field $w 'snapSource').SelectedItem='墙边与已画板边';Call $w 'RebuildCapture' @()|Out-Null
if($null -ne (Call $w 'Capture' @([Windows.Point]::new(9000,9000)))){throw 'Wall-only mode unexpectedly includes axes'}
'PASS explicit wall-only mode remains available'
(Field $w 'snapSource').SelectedItem='仅轴网';(Field $w 'allBackground').IsChecked=$true;Call $w 'RebuildCapture' @()|Out-Null
if($null -eq (Call $w 'Capture' @([Windows.Point]::new(9000,9000)))){throw 'Axis-only misses axis intersection'}
if($null -ne (Call $w 'Capture' @([Windows.Point]::new(9500,9500)))){throw 'Axis-only contaminated by background wall lines'}
'PASS axis-only source excludes wall intersections even with all-background checked'
$w.Close()
