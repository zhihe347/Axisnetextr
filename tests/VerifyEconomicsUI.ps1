$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class EconomicsResolver {
 public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
  string p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");
  return File.Exists(p)?Assembly.LoadFrom(p):null;
 }; }
}
"@
[EconomicsResolver]::Install()
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\Newtonsoft.Json.dll') | Out-Null
$pluginTestDll=if($env:EASYBIM_TEST_PLUGIN_DLL){$env:EASYBIM_TEST_PLUGIN_DLL}else{'F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll'}
[Reflection.Assembly]::LoadFrom($pluginTestDll) | Out-Null
$outputDirectory='F:\EasyBIM\Axisnetextr\tests\ui-artifacts\economics'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
function Render($window,$name,$width,$height) {
 $content=$window.Content
 $content.Measure([Windows.Size]::new($width,$height));$content.Arrange([Windows.Rect]::new(0,0,$width,$height));$content.UpdateLayout()
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $background=[Windows.Media.DrawingVisual]::new();$drawing=$background.RenderOpen();$drawing.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$width,$height));$drawing.Close();$bitmap.Render($background)
 $bitmap.Render($content);$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
 $stream=[IO.File]::Create((Join-Path $outputDirectory "$name-$width.png"));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$window=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$window.FindName('tabEconomics').IsSelected=$true
if($window.FindName('btnApplyScheme').IsEnabled){throw 'Apply enabled before candidate generation'}
if(-not $window.FindName('chkEconomic').IsChecked){throw 'Economic mode not enabled'}
Render $window 'slicing' 1080 760
Render $window 'slicing' 900 610
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$pending=$window.GetType().GetField('_pendingSchemes',$flags).GetValue($window)
$costProfile=$window.GetType().GetField('_costProfile',$flags).GetValue($window)
if(@($costProfile.Quotes|Where-Object {$null -eq $_.Price -or $_.Source -notlike '参考估算*'}).Count -gt 0){throw 'New UI profile did not prefill reference prices'}
foreach($q in $costProfile.Quotes){$q.Price=$null;$q.Source=$null}
$costProfile.WallTransportOrientation='平放'
$costProfile.DensityTonM3=2.5;$costProfile.RiggingTon=0.1;$costProfile.LiftFactor=1.1;$costProfile.WorkingRadiusM=10;$costProfile.WorkingHeightM=10
$truck=[Axisnetextr.SlicingTruck]::new();$truck.Name='Fixture truck';$truck.LongMm=5000;$truck.ShortMm=4000;$truck.ThickMm=300;$truck.PayloadTon=20;$truck.Slots=10;$truck.TripPrice=100;$truck.Source='Test only';$costProfile.Trucks.Add($truck)
$crane=[Axisnetextr.SlicingCrane]::new();$crane.Name='Fixture crane';$crane.RadiusM=10;$crane.HeightM=10;$crane.AllowableTon=10;$crane.PanelsPerShift=10;$crane.ShiftPrice=100;$crane.MobilizationPrice=0;$crane.Source='Test only';$costProfile.Cranes.Add($crane)
foreach($number in @(2,1)) {
 $row=[Axisnetextr.SlicingCandidatePreview]::new();$row.Name="Fixture $number";$row.SchemeId="fixture-$number";$row.Walls=$number;$row.Quantities=[Axisnetextr.SlicingQuantitySnapshot]::new()
 $row.Quantities.Add('wall-work',$number,'Test only');$cargo=[Axisnetextr.SlicingCargo]::new();$cargo.LongSideMm=3000;$cargo.ShortSideMm=2000;$cargo.ThicknessMm=200;$cargo.EnvelopeVolumeM3=1;$row.Quantities.Cargo.Add($cargo);$pending.Add($row)
}
$window.GetType().GetField('_economicModeForRun',$flags).SetValue($window,$true)
$refresh=$window.GetType().GetMethod('RefreshCostComparison',$flags)
$refresh.Invoke($window,@())|Out-Null
if($window.FindName('btnApplyScheme').IsEnabled){throw 'Apply enabled with missing quote'}
$quote=$costProfile.Quotes | Where-Object {$_.Key -eq 'wall-work'};$quote.Price=100;$quote.Source='Test only'
$refresh.Invoke($window,@())|Out-Null
if($pending[1].Rank -ne 1 -or $pending[1].Estimate.Total -ne 300){throw 'UI did not use actual economic ranking'}
$window.FindName('gridCostSchemes').SelectedItem=$pending[1]
if(-not $window.FindName('btnApplyScheme').IsEnabled){throw 'Complete feasible estimate not enabled'}
if($window.FindName('txtCandidateCount').Text -ne '2'){throw 'Default attempt count is not two'}
$generating=$window.GetType().GetField('_isGenerating',$flags)
$generating.SetValue($window,$true);$refresh.Invoke($window,@())|Out-Null
if($window.FindName('btnApplyScheme').IsEnabled -or $window.FindName('btnExport').IsEnabled){throw 'Partial batch can be applied or exported'}
if($window.FindName('gridCostSchemes').Items.Count -ne 2){throw 'Partial batch preview hidden'}
$generating.SetValue($window,$false);$refresh.Invoke($window,@())|Out-Null
if(-not $window.FindName('btnApplyScheme').IsEnabled -or -not $window.FindName('btnExport').IsEnabled){throw 'Completed batch controls not restored'}
Render $window 'slicing-ranked' 1080 760
Render $window 'slicing-ranked' 900 610
$pending[0].Quantities.Add('slab-work',1,'Unquoted fixture item')
$refresh.Invoke($window,@())|Out-Null
if($window.FindName('txtEconomicsState').Text -notlike '*可比较方案不足两个*'){throw 'Single eligible candidate presented as a comparison'}
$window.GetType().GetMethod('InvalidateCandidates',$flags).Invoke($window,@())|Out-Null
if($pending.Count -ne 0 -or $window.FindName('btnApplyScheme').IsEnabled){throw 'Stale candidates remained applicable'}
$profile=[Axisnetextr.SlicingCostProfile]::new()
$settings=[Axisnetextr.SlicingCostSettingsWindow]::new($profile)
if($settings.Profile.Quotes.Count -ne $profile.Quotes.Count){throw 'JSON clone duplicated price rows'}
if(@($settings.Profile.Quotes | Where-Object {$null -ne $_.Price}).Count -gt 0){throw 'Missing quotes became zero'}
$oldQuote=$profile.Quotes | Where-Object {$_.Key -eq 'wall-work'}
$oldQuote.Price=777;$oldQuote.Source='Old project'
$oldAssembly=$profile.Add('assembly:fixture','Fixture assembly','组','Canonical fixture coverage')
$oldAssembly.Price=888;$oldAssembly.Source='Old assembly price'
$imported=[Axisnetextr.SlicingCostProfile]::new()
$imported.Quotes.Clear()
$incoming=$imported.Add('slab-work','Untrusted label','wrong unit','wrong coverage')
$incoming.Price=123;$incoming.Source='New project'
$prepare=[Axisnetextr.SlicingCostSettingsWindow].GetMethod('PrepareImport',[Reflection.BindingFlags]'Static,NonPublic')
$prepared=$prepare.Invoke($null,@($profile,$imported))
if($oldQuote.Price -ne 777 -or $oldAssembly.Price -ne 888){throw 'Import preview changed current project before confirmation'}
$missing=$prepared.Quotes | Where-Object {$_.Key -eq 'wall-work' -or $_.Key -eq 'assembly:fixture'}
if(@($missing | Where-Object {$null -ne $_.Price -or -not [string]::IsNullOrEmpty($_.Source)}).Count -ne 0){throw 'Import carried prices from another project'}
$newQuote=$prepared.Quotes | Where-Object {$_.Key -eq 'slab-work'}
if($newQuote.Price -ne 123 -or $newQuote.Unit -ne '块' -or $newQuote.Coverage -eq 'wrong coverage'){throw 'Imported prices or canonical definitions incorrect'}
$newQuote.Price=456
if($incoming.Price -ne 123){throw 'Import result aliases source profile'}
$tabs=$settings.Content.Children | Where-Object {$_ -is [Windows.Controls.TabControl]} | Select-Object -First 1
for($index=0;$index -lt 4;$index++){$tabs.SelectedIndex=$index;Render $settings "settings-$index" 1036 712;Render $settings "settings-$index-compact" 900 650}
$bindingFlags=[Reflection.BindingFlags]'Instance,NonPublic'
$commit=$settings.GetType().GetMethod('Commit',$bindingFlags)
if(-not $commit.Invoke($settings,@())){throw 'Valid blank-price profile could not be saved'}
$fields=$settings.GetType().GetField('nodeFields',$bindingFlags).GetValue($settings)
$fields[0].Item2.Text='NaN'
if($commit.Invoke($settings,@())){throw 'Invalid node dimension was accepted'}
$fields[0].Item2.Text='140'
if(-not $commit.Invoke($settings,@())){throw 'Valid dimensions rejected after correction'}
$settings.Close();$window.Close()
'PASS: default empty prices, non-duplicating JSON clone, application gate, node validation and twelve WPF renders'

