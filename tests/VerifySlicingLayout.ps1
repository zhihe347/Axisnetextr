$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$outDir=Join-Path $PSScriptRoot 'ui-artifacts/slicing-layout';[IO.Directory]::CreateDirectory($outDir)|Out-Null
function Render($window,$width,$height,$name){
 $root=$window.Content;$root.Measure([Windows.Size]::new($width,$height));$root.Arrange([Windows.Rect]::new(0,0,$width,$height));$root.UpdateLayout()
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap));$stream=[IO.File]::Create((Join-Path $outDir ($name+'.png')));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$window=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
if($window.FontSize -ne 14 -or $window.Background.ToString() -ne '#FFFFFFFF'){throw 'Main window does not use workflow theme'}
if((-not [object]::ReferenceEquals($window.FindName('cmbAlgorithmMode').SelectedItem,$window.GetType().GetField('_integerMode',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($window))) -or $window.FindName('btnFirstPartitionPreview').Visibility -ne 'Visible' -or $window.FindName('txtCandidateCount').IsEnabled -or $window.FindName('txtCandidateCount').Text -ne '2' -or $window.FindName('btnApplyScheme').IsEnabled){throw 'Slicing defaults or apply gate changed'}
foreach($tab in @('tabConstruction','tabEconomics','tabResult')){
 $window.FindName($tab).IsSelected=$true
 foreach($size in @(@(900,650),@(1260,860))){
  Render $window $size[0] $size[1] ($tab+'-'+$size[0])
  if($window.FindName('btnClear').Visibility -ne 'Collapsed'){throw 'Remove command shown before applying the current session selection'}
  foreach($name in @('btnGenerate','btnApplyScheme','btnExport','btnClose')){
   $b=$window.FindName($name);$pos=$b.TranslatePoint([Windows.Point]::new(0,0),$window.Content)
   if($b.ActualHeight -lt 30 -or $pos.X -lt 0 -or $pos.Y -lt 0 -or $pos.X+$b.ActualWidth -gt $size[0] -or $pos.Y+$b.ActualHeight -gt $size[1]){throw ('Action clipped: '+$name)}
  }
 }
}
'PASS main tabs preserve accessible footer actions at both window sizes'
$floor=[Axisnetextr.SlicingFloorConstruction]::new();$floor.Label='1F';$floor.IsGround=$true
$floors=[Collections.Generic.List[Axisnetextr.SlicingFloorConstruction]]::new();$floors.Add($floor)
$construction=[Axisnetextr.SlicingConstructionWindow]::new($floors)
if($construction.FontSize -ne 14 -or $construction.Background.ToString() -ne '#FFFFFFFF'){throw 'Construction window theme differs'}
Render $construction 960 670 'construction';Render $construction 820 600 'construction-compact'
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$field=$construction.GetType().GetField('width',$flags).GetValue($construction);$field.Text='120'
if($construction.Floors[0].LapWidthMm -ne 120 -or $floor.LapWidthMm -ne 100){throw 'Construction draft edit or source isolation changed'}
$construction.Close();$window.Close()
'PASS construction theme and isolated editable draft'
