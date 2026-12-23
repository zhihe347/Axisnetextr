param([string]$PluginDll='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll',[string]$Artifacts)
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$outDir='F:\EasyBIM\Axisnetextr\tests\drawing-20261018'
if($Artifacts){$outDir=$Artifacts}
[IO.Directory]::CreateDirectory($outDir)|Out-Null
$env:TEMP=$env:TMP=[IO.Directory]::CreateDirectory((Join-Path $outDir 'scratch')).FullName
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
$floor=$p.Sources[0];$floor.Scope=[double[]]@(-500,-500,4500,6500);$floor.AxisLayer='A-GRID';$floor.WallLayer='A-WALL'
foreach($item in $p.Items|Where-Object SourceId -eq $floor.Id){$item.SourceRevision=[Axisnetextr.ArchitecturalWorkflow]::SourceRevision($floor)}
$sheet=[Axisnetextr.DrawingSheet]::new();$sheet.Path=$floor.Path;$sheet.FileHash=$floor.FileHash;$sheet.MillimetresConfirmed=$true
foreach($item in $p.Items|Where-Object { $_.SourceId -eq $floor.Id -and $_.Kind -eq '墙体'}){$g=[Axisnetextr.ArchitecturalWorkflow]::Points($item.Coordinates);$line=[Axisnetextr.DrawingStroke]::new();$line.X1=$g[0];$line.Y1=$g[1];$line.X2=$g[2];$line.Y2=$g[3];$line.Layer='A-WALL';$sheet.Lines.Add($line)}
foreach($value in @(@('C1518 洞高1800 窗台900',2000,3300),@('首层 ±0.000',2000,1500),@('二层 +3.600',2000,5500))){$label=[Axisnetextr.DrawingLabel]::new();$label.Text=$value[0];$label.X=$value[1];$label.Y=$value[2];$label.Height=150;$label.Width=1800;$sheet.Labels.Add($label)}
$p.Drawings.Add($sheet)
$wizard=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$p,2)
Render $wizard 1180 760 'drawing-initial.png'
if((Field $wizard 'showText').IsChecked -ne $true){throw 'Text not enabled initially'}
$canvas=Field $wizard 'canvas';$text=@($canvas.Children|Where-Object {$_ -is [Windows.Controls.Viewbox] -and $_.Tag -eq $sheet.Labels[0]})[0]
$width=$text.Width;$zoom=Field $wizard 'scale';SetField $wizard 'scale' ([double]($zoom*1.2));Call $wizard 'Draw' @()|Out-Null
$text=@($canvas.Children|Where-Object {$_ -is [Windows.Controls.Viewbox] -and $_.Tag -eq $sheet.Labels[0]})[0]
if([Math]::Abs($text.Width-$width*1.2) -gt 0.001){throw 'Drawing text does not scale with geometry'}
'PASS default visible text and proportional zoom'
Call $wizard 'BeginAdd' @('楼板区域')|Out-Null
$poly=Field $wizard 'polygon';$poly.Add([Windows.Point]::new(0,0));$poly.Add([Windows.Point]::new(2000,0))
$before=$p.Items.Count
Call $wizard 'NavigateStep' @(1)|Out-Null
if(-not (Call $wizard 'CurrentScopeUnchanged' @())){throw 'Unchanged floor incorrectly requires recognition'}
Call $wizard 'Next' @()|Out-Null
if($p.Items.Count -ne $before -or (Field $wizard 'polygon').Count -ne 2 -or (Field $wizard 'mode') -ne 'polygon'){throw 'Back/next lost polygon or re-recognized floor'}
'PASS backward navigation resumes unfinished drawing without recognition'
$poly=Field $wizard 'polygon';$poly.Add([Windows.Point]::new(2000,2500));$poly.Add([Windows.Point]::new(0,2500));Call $wizard 'FinishDrawing' @()|Out-Null
Call $wizard 'BeginRectangle' @()|Out-Null
Call $wizard 'Draw' @()|Out-Null
$filled=@($canvas.Children|Where-Object {$_ -is [Windows.Shapes.Polyline] -and $_.Fill -ne $null})
if($filled.Count -lt 2){throw 'Existing slab areas not visible during second drawing'}
Render $wizard 1180 760 'second-slab.png'
Call $wizard 'SelectItem' @($null)|Out-Null
$right=Field $wizard 'right'
Call $wizard 'BuildReviewTools' @()|Out-Null
if(@($right.Children | Where-Object {$_ -is [Windows.Controls.Expander]}).Count){throw 'Review actions require expansion'}
if(!@($right.Children|Where-Object {$_.Content -eq '拾取闭合板区'}).Count){throw 'Region command missing after rebuild'}
'PASS completed slab regions remain filled and primary tools stay visible after rebuilding'
$wizard.Close()
$import=[Func[Axisnetextr.DrawingSheet]]{return $null}

Add-Type -TypeDefinition 'using System; public static class AnnotationCapture { public static double[] Values; public static string Evidence; public static readonly Action<double[],string> Callback=(values,evidence)=>{Values=values;Evidence=evidence;}; }'
$apply=[AnnotationCapture]::Callback
$picker=[Axisnetextr.DrawingAnnotationWindow]::new($p.Drawings,$sheet,'门窗标注拾取测试','C1518',$false,[string[]]@('洞高 mm','窗台高 mm'),[Nullable[double][]]@($null,$null),$import,$apply)
Render $picker 1160 760 'opening-picker.png'
$fields=Field $picker 'fields'
if($fields[0].Text -ne '1800' -or $fields[1].Text -ne '900'){throw 'Explicit same-code annotation suggestions failed'}
$blocked=$false;try{Call $picker 'Commit' @()|Out-Null}catch{$blocked=$true}
if(-not $blocked -or $null -ne [AnnotationCapture]::Values){throw 'Picker committed without confirmation'}
(Field $picker 'confirmed').IsChecked=$true;Call $picker 'Commit' @()|Out-Null
if([AnnotationCapture]::Values[0] -ne 1800 -or [AnnotationCapture]::Values[1] -ne 900){throw 'Opening values not applied'}
'PASS explicit opening annotation suggestions and confirmed application'
$picker=[Axisnetextr.DrawingAnnotationWindow]::new($p.Drawings,$sheet,'立面标高拾取测试','层',$true,[string[]]@('底标高 mm','顶标高 mm'),[Nullable[double][]]@($null,$null),$import,$apply)
Render $picker 1160 760 'level-picker.png'
SetField $picker 'selected' $sheet.Labels[1];Call $picker 'ReadNumbers' @()|Out-Null;Call $picker 'AssignNumber' @()|Out-Null
(Field $picker 'target').SelectedIndex=1;SetField $picker 'selected' $sheet.Labels[2];Call $picker 'ReadNumbers' @()|Out-Null;Call $picker 'AssignNumber' @()|Out-Null
if((Field $picker 'fields')[1].Text -ne '3600' -or (Field $picker 'difference').Text -notmatch '3600'){throw 'Elevation unit conversion or floor height failed'}
(Field $picker 'confirmed').IsChecked=$true;Call $picker 'Commit' @()|Out-Null
if([AnnotationCapture]::Values[1] -ne 3600 -or [AnnotationCapture]::Evidence -notmatch '版本'){throw 'Elevation provenance not recorded'}
'PASS elevation text selection, metre conversion, derived height and provenance'
$picker=[Axisnetextr.DrawingAnnotationWindow]::new($p.Drawings,$sheet,'层高推算测试','层',$true,[string[]]@('底标高 mm','顶标高 mm'),[Nullable[double][]]@(-450,$null),$import,$apply)
SetField $picker 'selected' $sheet.Labels[2];Call $picker 'ReadNumbers' @()|Out-Null;(Field $picker 'target').SelectedIndex=2;Call $picker 'AssignNumber' @()|Out-Null
if((Field $picker 'fields')[1].Text -ne '3150'){throw 'Height-to-top calculation failed'}
$picker.Close()
'PASS floor height dimension can derive top elevation from bottom'
