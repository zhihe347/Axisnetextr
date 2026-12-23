$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$w=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Call($name,$arguments){$w.GetType().GetMethod($name,$flags).Invoke($w,$arguments)}
$w.FindName('cmbAlgorithmMode').SelectedIndex=0
$w.FindName('chkEconomic').IsChecked=$false
if($w.FindName('txtCandidateCount').IsEnabled){throw 'Unused candidate count remains enabled'}
$w.FindName('chkEconomic').IsChecked=$true
if(-not $w.FindName('txtCandidateCount').IsEnabled){throw 'Economic candidate count cannot be edited'}
$json='{"schema":"easybim-economic-comparison-v1","project_profile":{"fixture":"historical"},"candidates":[{"Name":"A","Walls":1,"Slabs":0,"Amount":"123","Geometry":[{"Id":"a","Floor":"1","FloorName":"1F","Kind":"wall","Points":[0,0,1000,1000]}]},{"Name":"B","Walls":1,"Slabs":0,"Amount":"456","Geometry":[{"Id":"b","Floor":"1","FloorName":"1F","Kind":"wall","Points":[0,1000,1000,0]}]}]}'
$profile=$w.GetType().GetField('_costProfile',$flags).GetValue($w)
Call 'LoadComparisonRecord' @($json)|Out-Null
Call 'RefreshCostComparison' @()|Out-Null
$pending=$w.GetType().GetField('_pendingSchemes',$flags).GetValue($w)
if($pending.Count -ne 2 -or $pending[0].Amount -ne '123' -or $w.FindName('btnApplyScheme').IsEnabled){throw 'Historical data changed or became applicable'}
if(-not [object]::ReferenceEquals($profile,$w.GetType().GetField('_costProfile',$flags).GetValue($w))){throw 'Import replaced current project profile'}
$record=$w.GetType().GetField('_importedComparison',$flags).GetValue($w)
if($record.ToString() -notmatch 'historical'){throw 'Imported export metadata was lost'}
try{Call 'LoadComparisonRecord' @('{"schema":"invalid"}')|Out-Null;throw 'Accepted wrong schema'}catch{if($_.Exception.Message -eq 'Accepted wrong schema'){throw}}
if($pending.Count -ne 2){throw 'Failed import destroyed existing review'}
$compare=Call 'BuildGeometryComparison' @($pending[0],$pending[1],'1',$false)
$root=$compare.Content;$root.Measure([Windows.Size]::new(1050,700));$root.Arrange([Windows.Rect]::new(0,0,1050,700));$root.UpdateLayout()
$canvas=$root.Children|Where-Object {$_ -is [Windows.Controls.Canvas]}
if($canvas.Children.Count -ne 2){throw 'Comparison did not render both candidates in common coordinates'}
$bar=$root.Children[0].Children[1];$showB=$bar.Children|Where-Object {$_ -is [Windows.Controls.CheckBox] -and $_.Content -eq '显示 B'}
$showB.IsChecked=$false;$showB.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
if($canvas.Children.Count -ne 1){throw 'Candidate visibility toggle failed'}
$out=Join-Path $PSScriptRoot 'ui-artifacts/slicing-layout/comparison.png'
$bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(1050,700,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($root)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap));$stream=[IO.File]::Create($out);try{$encoder.Save($stream)}finally{$stream.Dispose()}
$w.GetType().GetField('_isGenerating',$flags).SetValue($w,$true)
Call 'StopCandidates_Click' @($null,$null)|Out-Null
if(-not $w.GetType().GetField('_stopAfterCurrent',$flags).GetValue($w) -or $w.FindName('txtState').Text -notmatch '正在停止'){throw 'Stop misrepresented service cancellation'}
$w.GetType().GetField('_isGenerating',$flags).SetValue($w,$false)
Call 'InvalidateCandidates' @()|Out-Null
if($w.GetType().GetField('_reviewOnly',$flags).GetValue($w)){throw 'Review-only state did not clear when inputs changed'}
$compare.Close();$w.Close()
'PASS historical import isolation, invalid import retention, read-only gate, geometry comparison and visibility, stop semantics, economic field state'
