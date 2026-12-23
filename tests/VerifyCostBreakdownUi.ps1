$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$out=Join-Path $PSScriptRoot 'ui-artifacts/cost-breakdown';[IO.Directory]::CreateDirectory($out)|Out-Null
function Render($window,$name,$width,$height){
 $root=$window.Content;$root.Measure([Windows.Size]::new($width,$height));$root.Arrange([Windows.Rect]::new(0,0,$width,$height));$root.UpdateLayout()
 $image=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32);$image.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image));$stream=[IO.File]::Create((Join-Path $out ($name+'.png')));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$settings=[Axisnetextr.SlicingCostSettingsWindow]::new([Axisnetextr.SlicingCostProfile]::CreateReferenceProfile())
$profile=$settings.Profile;$quote=$profile.Quotes[0];$quote.UseBreakdown=$true
$part=[Axisnetextr.SlicingCostComponent]::new();$part.Name='生产人工';$part.Unit='工时';$part.Consumption=1.25;$part.UnitPrice=40.5;$part.Source='试验工时与报价';$quote.Components.Add($part)
$editor=$settings.GetType().GetMethod('CreateBreakdownWindow',$flags).Invoke($settings,@($quote))
Render $editor 'detail-1180' 1180 720;Render $editor 'detail-880' 880 560
$grid=$editor.Content.Children|Where-Object {$_ -is [Windows.Controls.DataGrid]}
$grid.ItemsSource[0].UnitPrice=99
if($quote.Components[0].UnitPrice -ne 40.5){throw 'Cancelled detail draft changed original price'}
$footer=$editor.Content.Children[1].Children[1]
foreach($button in $footer.Children){$pt=$button.TranslatePoint([Windows.Point]::new(0,0),$editor.Content);if($pt.Y+$button.ActualHeight -gt 560 -or $pt.X+$button.ActualWidth -gt 880){throw 'Detail footer action clipped'}}
$editor.Close()
$profile.UseScheduleCosts=$true;$profile.WallPanelsPerProductionDay=4;$profile.SlabPanelsPerProductionDay=3;$profile.FactoryDailyCost=100;$profile.SiteDailyCost=200;$profile.ScheduleSource='测试项目产能及计租';
$commit=$settings.GetType().GetMethod('Commit',$flags)
if(-not $commit.Invoke($settings,@()) -or $profile.Schema -ne 'easybim-difference-cost-v2'){throw 'Extended pricing did not export with protected v2 schema'}
$tabs=$settings.Content.Children|Where-Object {$_ -is [Windows.Controls.TabControl]}
foreach($tab in $tabs.Items){$tab.IsSelected=$true;Render $settings ('settings-'+$tab.Header) 1080 780}
$import=$settings.GetType().GetMethod('PrepareImport',[Reflection.BindingFlags]'Static,NonPublic')
$copy=$import.Invoke($null,@([Axisnetextr.SlicingCostProfile]::new(),$profile))
if(-not $copy.Quotes[0].UseBreakdown -or $copy.Quotes[0].Components[0].UnitPrice -ne 40.5 -or -not $copy.UseScheduleCosts){throw 'Import lost detailed pricing or schedule'}
$copy.Quotes[0].Components[0].UnitPrice=88
if($profile.Quotes[0].Components[0].UnitPrice -ne 40.5){throw 'Import aliases detail components'}
$window=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$p=$window.GetType().GetField('_costProfile',$flags).GetValue($window)
$p.WallTransportOrientation='平放'
$p.DensityTonM3=2.5;$p.RiggingTon=.1;$p.LiftFactor=1.1;$p.WorkingRadiusM=10;$p.WorkingHeightM=10
$truck=[Axisnetextr.SlicingTruck]::new();$truck.Name='测试车';$truck.LongMm=5000;$truck.ShortMm=4000;$truck.ThickMm=300;$truck.PayloadTon=20;$truck.Slots=10;$truck.TripPrice=100;$truck.Source='测试';$p.Trucks.Add($truck)
$crane=[Axisnetextr.SlicingCrane]::new();$crane.Name='测试设备';$crane.RadiusM=10;$crane.HeightM=10;$crane.AllowableTon=10;$crane.PanelsPerShift=10;$crane.ShiftPrice=100;$crane.MobilizationPrice=0;$crane.Source='测试';$p.Cranes.Add($crane)
$q=$p.Quotes[0];$q.UseBreakdown=$true;$q.Price=999
$component=[Axisnetextr.SlicingCostComponent]::new();$component.Name='人工';$component.Unit='工时';$component.Consumption=1;$component.UnitPrice=10;$component.Source='试验';$q.Components.Add($component)
$p.UseScheduleCosts=$true;$p.WallPanelsPerProductionDay=4;$p.FactoryDailyCost=100;$p.SiteDailyCost=200;$p.ScheduleSource='试验'
$row=[Axisnetextr.SlicingCandidatePreview]::new();$row.Name='计价测试';$row.SchemeId='breakdown-ui';$row.Walls=2;$row.Quantities=[Axisnetextr.SlicingQuantitySnapshot]::new();$row.Quantities.Add('wall-work',2,'模型数量')
foreach($i in 1..2){$cargo=[Axisnetextr.SlicingCargo]::new();$cargo.LongSideMm=3000;$cargo.ShortSideMm=2000;$cargo.ThicknessMm=200;$cargo.EnvelopeVolumeM3=1;$row.Quantities.Cargo.Add($cargo)}
$pending=$window.GetType().GetField('_pendingSchemes',$flags).GetValue($window);$pending.Add($row)
$window.GetType().GetField('_economicModeForRun',$flags).SetValue($window,$true)
$refresh=$window.GetType().GetMethod('RefreshCostComparison',$flags);$refresh.Invoke($window,@())|Out-Null
if($row.Estimate.Total -ne 520 -or -not $window.FindName('btnApplyScheme').IsEnabled){throw ('Detailed cost plus schedule integration failed: '+$row.Estimate.Total)}
if($window.GetType().GetField('_selectedTechnicalDetails',$flags).GetValue($window) -notmatch '明细计算（替代综合报价）'){throw 'Detailed formula missing from review'}
if($window.FindName('txtCostDetails').Text -match '划分校验：|候选生成记录：'){throw 'Technical log leaked into simple summary'}
$window.FindName('tabEconomics').IsSelected=$true;Render $window 'result' 1260 860
$history='{"schema":"easybim-economic-comparison-v1","candidates":['+[Newtonsoft.Json.JsonConvert]::SerializeObject($row)+']}'
$component.UnitPrice=$null;$refresh.Invoke($window,@())|Out-Null
if($row.Estimate.CanRank -or $window.FindName('btnApplyScheme').IsEnabled){throw 'Incomplete detail fell back to old quotation or allowed application'}
$window.GetType().GetMethod('LoadComparisonRecord',$flags).Invoke($window,@($history))|Out-Null
if($pending[0].Estimate.Total -ne 520 -or -not $pending[0].Estimate.CanRank -or $window.FindName('btnApplyScheme').IsEnabled){throw 'Historical estimate lost its total or became applicable after JSON round trip'}
$malformed='{"schema":"easybim-economic-comparison-v1","candidates":[{"Estimate":{"Items":[null]}}]}'
$rejected=$false
try{$window.GetType().GetMethod('LoadComparisonRecord',$flags).Invoke($window,@($malformed))|Out-Null}catch{$rejected=$true}
if(-not $rejected -or $pending[0].Estimate.Total -ne 520){throw 'Malformed import replaced an existing valid review'}
$window.Close();$settings.Close()
'PASS detail draft isolation, responsive footer, v2 export schema, import isolation, all settings tabs, integrated costs without duplication, missing price application guard, historical totals and malformed import retention'
