$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$w=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
function SetField($name,$value){$w.GetType().GetField($name,$flags).SetValue($w,$value)}
function Call($name){$w.GetType().GetMethod($name,$flags).Invoke($w,@())}
if($w.FindName('cmbTransportMode').SelectedIndex -ne 2 -or $w.FindName('chkEconomic').IsEnabled){throw 'Automatic default must require economic comparison'}
$w.FindName('cmbTransportMode').SelectedIndex=0
if(-not $w.FindName('chkEconomic').IsEnabled){throw 'Manual mode unavailable'}
$w.FindName('cmbTransportMode').SelectedIndex=2
$p=$w.GetType().GetField('_costProfile',$flags).GetValue($w)
$p.DensityTonM3=2.5;$p.RiggingTon=0;$p.LiftFactor=1;$p.WorkingRadiusM=10;$p.WorkingHeightM=10
foreach($mode in @('常规运输','超宽运输')){$t=[Axisnetextr.SlicingTruck]::new();$t.Name=$mode;$t.TransportMode=$mode;$t.RouteStatus='已确认可用';$t.RouteBasis='测试路线与装载姿态';$t.Source='测试全包车价';$t.LongMm=6000;$t.ShortMm=4200;$t.ThickMm=400;$t.PayloadTon=20;$t.Slots=10;$t.TripPrice=if($mode -eq '常规运输'){100}else{200};$p.Trucks.Add($t)}
$c=[Axisnetextr.SlicingCrane]::new();$c.Name='test';$c.Source='test';$c.RadiusM=10;$c.HeightM=10;$c.AllowableTon=10;$c.PanelsPerShift=10;$c.ShiftPrice=100;$c.MobilizationPrice=0;$p.Cranes.Add($c)
$pending=$w.GetType().GetField('_pendingSchemes',$flags).GetValue($w)
foreach($mode in @('常规运输','超宽运输')){$r=[Axisnetextr.SlicingCandidatePreview]::new();$r.Name=if($mode -eq '常规运输'){'方案一'}else{'方案二'};$r.TransportMode=$mode;$r.SchemeId='same-geometry';$r.Walls=1;$r.Quantities=[Axisnetextr.SlicingQuantitySnapshot]::new();$r.Quantities.Add('wall-work',1,'test');$cargo=[Axisnetextr.SlicingCargo]::new();$cargo.LongSideMm=3000;$cargo.ShortSideMm=2000;$cargo.ThicknessMm=200;$cargo.EnvelopeVolumeM3=1;$r.Quantities.Cargo.Add($cargo);$pending.Add($r)}
SetField '_economicModeForRun' $true;SetField '_autoTransportForRun' $true
Call 'RefreshCostComparison' | Out-Null
if((Call 'TransportRecommendation') -notmatch '暂不推荐'){throw 'Premature recommendation'}
SetField '_transportRunComplete' $true
Call 'RefreshCostComparison' | Out-Null
if($pending[0].Rank -ne 1 -or $pending[1].Rank -ne 2 -or (Call 'TransportRecommendation') -notmatch '100.00'){throw 'Mode cost comparison wrong'}
$pending[0].OpeningCrossingSeamCount=1
Call 'RefreshCostComparison' | Out-Null
if($pending[1].Rank -ne 1 -or (Call 'TransportRecommendation') -notmatch '优先保护洞口完整'){throw 'Opening integrity priority lost'}
$pending[0].OpeningCrossingSeamCount=0;$p.Trucks[1].RouteStatus='待确认'
Call 'RefreshCostComparison' | Out-Null
if($pending[1].Rank -ne 0 -or (Call 'TransportRecommendation') -notmatch '尚不能判断'){throw 'Unconfirmed mode incorrectly recommended'}
$w.FindName('gridCostSchemes').SelectedItem=$pending[1]
if($w.FindName('btnApplyScheme').IsEnabled){throw 'Unconfirmed route application enabled'}
$p.Trucks[0].RouteStatus='不可用';Call 'RefreshCostComparison' | Out-Null
if((Call 'TransportRecommendation') -notmatch '暂不能推荐'){throw 'No viable mode must block recommendation'}
$clone=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($p),[Axisnetextr.SlicingCostProfile])
if($clone.Trucks[1].TransportMode -ne '超宽运输' -or $clone.Trucks[0].RouteBasis -ne '测试路线与装载姿态'){throw 'Transport evidence persistence lost'}
$w.Close()
'PASS auto/manual controls, completion gate, identical geometry separate modes, price ranking, opening priority, unknown route gate, application gate and profile round trip'
