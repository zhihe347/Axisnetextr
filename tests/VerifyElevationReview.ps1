$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$outDir='F:\EasyBIM\Axisnetextr\tests\elevations-20261018'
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
Add-Type -ReferencedAssemblies $env:EASYBIM_TEST_PLUGIN_DLL -TypeDefinition 'using System;using System.Collections.Generic;using Axisnetextr;public static class ElevationCapture {public static List<ElevationFloorEdit> Values;public static readonly Action<List<ElevationFloorEdit>> Callback=v=>Values=v;}'
$sheet=[Axisnetextr.DrawingSheet]::new();$sheet.Path='立面测试.dwg';$sheet.FileHash='test-version'
foreach($v in @(@('一层 结构底标高 ±0.000',500,1000),@('一层 结构顶标高 +3.600',500,4600),@('二层 结构底标高 +3.600',2800,4600),@('二层 结构顶标高 +7.200',2800,8200),@('二层 建筑标高 +7.250',5000,8200),@('尺寸 3600',5000,1000))){$l=[Axisnetextr.DrawingLabel]::new();$l.Text=$v[0];$l.X=$v[1];$l.Y=$v[2];$l.Height=140;$l.Width=1800;$sheet.Labels.Add($l)}
foreach($y in @(1000,4600,8200)){$l=[Axisnetextr.DrawingStroke]::new();$l.X1=-500;$l.X2=6500;$l.Y1=$y-150;$l.Y2=$y-150;$sheet.Lines.Add($l)}
$f1=[Axisnetextr.ElevationFloorEdit]::new();$f1.Id='a';$f1.Name='一层';$f1.Bottom=-100;$f1.Top=3500
$f2=[Axisnetextr.ElevationFloorEdit]::new();$f2.Id='b';$f2.Name='二层';$f2.Bottom=3500;$f2.Top=7100
$import=[Func[Axisnetextr.DrawingSheet]]{return $null}
function Window {
 $w=[Axisnetextr.ElevationReviewWindow]::new([Axisnetextr.DrawingSheet[]]@($sheet),$sheet,[Axisnetextr.ElevationFloorEdit[]]@($f1,$f2),$import,[ElevationCapture]::Callback)
 Render $w 1320 800 'initial.png'
 SetField $w 'scope' ([double[]]@(-1000,0,7000,9000));Call $w 'Recognize' @()|Out-Null
 return $w
}
$w=Window;$rows=Field $w 'rows';$found=Field $w 'found'
if($found.Count -ne 5){throw 'Unrelated dimension entered candidates'}
if($rows[0].Bottom.SelectedItem.Value -ne 0 -or $rows[0].Top.SelectedItem.Value -ne 3600 -or $rows[1].Top.SelectedItem.Value -ne 7200){throw 'Explicit per-floor pair not suggested'}
if($rows[0].Reviewed.IsChecked -or $rows[1].Reviewed.IsChecked){throw 'Auto confirmed'}
if($f1.Bottom -ne -100 -or $f2.Top -ne 7100){throw 'Recognition changed original values'}
'PASS region recognition, explicit floor pair suggestions and original values preserved'
$blocked=$false;try{Call $w 'Commit' @()|Out-Null}catch{$blocked=$true}
if(-not $blocked -or $null -ne [ElevationCapture]::Values){throw 'Unreviewed batch applied'}
'PASS unreviewed batch blocked'
$rows[0].Reviewed.IsChecked=$true;$rows[1].Reviewed.IsChecked=$true
$rows[1].Top.SelectedItem=@($found|Where-Object Nature -eq '建筑完成面')[0];$rows[1].Reviewed.IsChecked=$true
$blocked=$false;try{Call $w 'Commit' @()|Out-Null}catch{$blocked=$true}
if(-not $blocked -or $null -ne [ElevationCapture]::Values){throw 'Architectural elevation not blocked atomically'}
'PASS building finish elevation rejected before any batch callback'
$rows[1].Top.SelectedItem=@($found|Where-Object {$_.Floor -eq '二层' -and $_.Role -eq '顶'})[0];$rows[1].Reviewed.IsChecked=$true
Render $w 1320 800 'review.png'
Call $w 'Commit' @()|Out-Null
if([ElevationCapture]::Values.Count -ne 2 -or [ElevationCapture]::Values[1].Top -ne 7200 -or [ElevationCapture]::Values[0].Evidence -notmatch 'test-version'){throw 'Batch values or provenance failed'}
'PASS two floors applied with source version and annotation evidence'
[ElevationCapture]::Values=$null;$w=Window;$rows=Field $w 'rows'
$rows[0].Reviewed.IsChecked=$true;$rows[1].Use.IsChecked=$false
Call $w 'Commit' @()|Out-Null
if([ElevationCapture]::Values.Count -ne 1){throw 'Unchecked floor included'}
'PASS unchecked floor excluded'
$w=Window;$rows=Field $w 'rows';$rows[0].Reviewed.IsChecked=$true;(Field $w 'unit').SelectedIndex=1
if((Field $w 'found').Count -ne 0 -or $rows[0].Reviewed.IsChecked -or $rows[0].Use.IsChecked){throw 'Unit change retained stale candidates or review'}
Render $w 1028 608 'compact.png';$w.Close()
'PASS unit change invalidates candidates and review; compact layout rendered'
