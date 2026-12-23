param([string]$PluginDll,[string]$Artifacts,[string]$Drawing,[string]$Archive,[switch]$Baseline)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
function Read-Project([string]$path){
 return [Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($path),[Axisnetextr.ArchitecturalProject])
}
function Invoke-Internal($obj,[string]$name,[object[]]$items=@()){
 $m=$obj.GetType().GetMethod($name,$flags)
 if(!$m){throw "Missing method $name"}
 return $m.Invoke($obj,$items)
}

function Get-CanvasDigest($view){
 $width=[int]$view.ActualWidth
 $height=[int]$view.ActualHeight
 $img=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $img.Render($view)
 $buf=[byte[]]::new($width*$height*4)
 $img.CopyPixels($buf,$width*4,0)
 $hash=[Security.Cryptography.SHA256]::Create()
 try { return [BitConverter]::ToString($hash.ComputeHash($buf)) } finally { $hash.Dispose() }
}
function Get-Controls($root){
 if($root -isnot [Windows.DependencyObject]){return}
 $root
 foreach($child in [Windows.LogicalTreeHelper]::GetChildren($root)){Get-Controls $child}
}
$p=Read-Project $Drawing
if(!$Baseline) {
 # Match the import screen before the first floor has been drawn.
 $blank=[Axisnetextr.ArchitecturalProject]::new()
 $blank.Drawings.Add($p.Drawings[0])
 $first=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$blank,0)
 $firstCanvas=Read-Field $first 'canvas'
 $check=Read-Field $first 'showText'
 Save-View $first 'import' 1336 804
 Invoke-Internal $first 'Fit' @($false)
 Save-View $first 'before-first-floor' 1336 804
 $initial=Get-CanvasDigest $firstCanvas
 $visible=Read-Field $first 'visibleDrawingLabels'
 $check.IsChecked=$false
 Save-View $first 'before-first-floor-off' 1336 804
 Assert-Design ($blank.Sources.Count -eq 0 -and $visible -gt 0 -and $initial -ne (Get-CanvasDigest $firstCanvas)) "Before any floor selection $visible labels can be toggled"
 $check.IsChecked=$true
 Save-View $first 'before-first-floor-on' 1336 804
 Assert-Design ($initial -eq (Get-CanvasDigest $firstCanvas)) 'Switching text back on restores the original import view'
}
$w=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$p,0)
$canvas=Read-Field $w 'canvas'
$toggle=Read-Field $w 'showText'
Save-View $w "focus" 1336 804
Invoke-Internal $w 'Fit' @($false)
Save-View $w 'sheet-on' 1336 804
"Labels $($p.Drawings[0].Labels.Count), children $($canvas.Children.Count), scale $(Read-Field $w 'scale')"
$on=Get-CanvasDigest $canvas
if(!$Baseline){$sheetCount=Read-Field $w 'visibleDrawingLabels'}
$toggle.IsChecked=$false
Save-View $w 'sheet-off' 1336 804
"Hidden children $($canvas.Children.Count)"
$off=Get-CanvasDigest $canvas
if(!$Baseline){
 Assert-Design ($sheetCount -gt 0 -and (Read-Field $w 'visibleDrawingLabels') -eq 0) "Full drawing labels $sheetCount, off 0"
 Assert-Design ($on -ne $off) 'Toggling annotations changes plan pixels independent of the toolbar and status'
}
$toggle.IsChecked=$true
Save-View $w 'sheet-restored' 1336 804
if(!$Baseline){Assert-Design ((Get-CanvasDigest $canvas) -eq $on) 'Restoring annotations gives the same pixels without zooming'}
Invoke-Internal $w 'Fit' @($true)
Save-View $w 'floor-on' 1336 804
"Floor children $($canvas.Children.Count), scale $(Read-Field $w 'scale')"
if(!$Baseline){
 $n=Read-Field $w 'visibleDrawingLabels'
 Assert-Design ($n -gt 0) "Floor drawing labels $n"
}
$panel=[Axisnetextr.ArrangementWorkbench]::new($null,$p)
$conditions=Invoke-Internal $panel 'BuildConditionsWindow'
Save-View $conditions 'conditions' 646 ([int]$conditions.Height-36)
$src=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'input.json')))['source']
$rep=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'result.json')))['result']
$source=[Axisnetextr.LayoutFeedbackSource]::Read($p,$src,$rep)
"Actual scheme live=$($source.Live) blocked=$($source.Blocked) issues=$($source.Conflicts.Count) built=$($p.Structure.BuiltStamp) model=$($p.Structure.ModelStamp)"
$assessment=$source.Analyze([Axisnetextr.FeedbackLimits]::new())
foreach($i in $assessment.Options){"option: $($i.Kind), $($i.MemberId), $($i.Reason)"}

$copy=Read-Project $Drawing
$built=$copy.Structure.Schemes[0]
$actual=[Axisnetextr.ArrangementEngine]::Stamp($built)
foreach($m in $built.Members){if(!$m.Reviewed -and !$m.Note){$m.Reviewed=$true;$m.Note='随方案确认生成模型。'}}
$restored=[Axisnetextr.ArrangementEngine]::Stamp($built)
"Metadata only? $($restored -eq $copy.Structure.BuiltStamp) $actual $restored"

if($Baseline){return}
Assert-Design ($restored -eq $copy.Structure.BuiltStamp) 'The previous approval metadata alone explains the saved discrepancy'
Assert-Design (!$source.Live -and !$source.Blocked) 'The exact built source stays editable for testing'
$drift=Read-Project $Drawing
$wall=$drift.Structure.Schemes[0].Members | Where-Object Kind -eq 'wall' | Select-Object -First 1
$wall.Thickness=$wall.Thickness+2
$wrong=[Axisnetextr.LayoutFeedbackSource]::Read($drift,$src,$rep)
Assert-Design ($wrong.Live -or !!$wrong.Blocked) 'A real wall thickness edit must not match the old model'
$fields=@(Get-Controls $conditions.Content)
$captions=($fields|Where-Object {$_ -is [Windows.Controls.TextBlock]} | ForEach-Object {$_.Text}) -join ' '
Assert-Design ($captions -notmatch '核定依据|运输控制|吊装控制|材料密度|设计说明|校对记录|底部边界|几何调整记录' -and @($fields|Where-Object {$_ -is [Windows.Controls.Expander]}).Count -eq 0) 'Conditions omit evidence, estimates and optional logs'
$sch=Read-Field $panel 'scheme'
$sch.SystemBasis='preserve system'
$sch.FoundationNote='preserve foundation'
$sch.EngineeringNote='preserve engineering'
$sch.DiaphragmNote='preserve diaphragm'
$sch.AdjustmentNote='preserve adjustment'
$sch.TransportWidthLimit=3399
$sch.TransportMassLimitKg=6200
$sch.DensityKgM3=2430
$prior=[Axisnetextr.ArrangementEngine]::Stamp($sch)
$save=$fields|Where-Object {$_ -is [Windows.Controls.Button] -and $_.Content -eq '仅保存条件，暂不同步'}|Select-Object -First 1
$save.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
Assert-Design ($sch.SystemBasis -eq 'preserve system' -and $sch.FoundationNote -eq 'preserve foundation' -and $sch.EngineeringNote -eq 'preserve engineering' -and $sch.DiaphragmNote -eq 'preserve diaphragm' -and $sch.AdjustmentNote -eq 'preserve adjustment' -and $sch.TransportWidthLimit -eq 3399 -and $sch.TransportMassLimitKg -eq 6200 -and $sch.DensityKgM3 -eq 2430) 'Fields hidden from conditions survive a save'
Assert-Design ($prior -eq [Axisnetextr.ArrangementEngine]::Stamp($sch)) 'Opening and saving unchanged conditions preserves the scheme fingerprint'

# Exercise actual WPF ownership and Close events on hidden test windows.
function Set-TestWindow($view){
 $view.WindowStartupLocation=[Windows.WindowStartupLocation]::Manual
 $view.ShowInTaskbar=$false
 $view.ShowActivated=$false
 $view.Left=-30000
 $view.Top=-30000
 $view.Opacity=0
}
$windowApi=$backend.GetType('Axisnetextr.WorkflowWindows')
$static=[Reflection.BindingFlags]'NonPublic,Static'
$hostTest=[Windows.Window]::new()
$root=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$edit=[Windows.Window]::new()
$edit.Content=[Windows.Controls.Grid]::new()
$settings=[Windows.Window]::new()
$settings.Content=[Windows.Controls.Grid]::new()
foreach($view in $hostTest,$root,$edit,$settings){ Set-TestWindow $view }
try {
 $hostTest.Show()
 $root.Owner=$hostTest
 $root.Show()
 $show=$windowApi.GetMethod('ShowChild',$static)
 $show.Invoke($null,[object[]]@($root,$edit,$null))
 $show.Invoke($null,[object[]]@($edit,$settings,$null))
 Assert-Design (!$root.Content.IsEnabled -and !$edit.Content.IsEnabled -and $hostTest.IsEnabled -and $settings.IsEnabled) 'Only the two parent editors are locked during nested editing'
 $windowApi.GetMethod('ViewModel',$static).Invoke($null,(,$settings))
 Assert-Design ($root.WindowState -eq 'Minimized' -and $hostTest.IsEnabled -and $hostTest.IsVisible -and $hostTest.WindowState -ne 'Minimized') 'View model minimizes plug-in stack and leaves the host enabled'
 $windowApi.GetMethod('Restore',$static).Invoke($null,(,$root))
 Assert-Design ($root.WindowState -ne 'Minimized' -and $settings.IsVisible) 'Restoring the command reuses the existing nested window'
 $settings.Close()
 Assert-Design ($edit.Content.IsEnabled -and !$root.Content.IsEnabled) 'Closing a sub-window returns to the current editor'
 $root.Close()
 Assert-Design (!$edit.IsVisible -and !$root.IsVisible -and $null -eq [Axisnetextr.PlugIn_SlicingPanel]::_inst) 'Closing the plug-in dismisses its child and clears the retained instance'
} finally {
 foreach($view in $settings,$edit,$root,$hostTest){if($view.IsVisible){$view.Close()}}
}

$commands=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
Set-TestWindow $commands
$commands.Show()
try {
 $script:appliedCount=0
 $callback=[Action]{$script:appliedCount++}
 foreach($ok in @($false,$true)){
  $form=[Axisnetextr.SlicingCostSettingsWindow]::new([Axisnetextr.SlicingCostProfile]::CreateReferenceProfile())
  Set-TestWindow $form
  $windowApi.GetMethod('ShowEditor',$static).Invoke($null,[object[]]@($commands,$form,$callback))
  if($ok){$windowApi.GetMethod('Accept',$static).Invoke($null,(,$form))}
  else{$form.Close()}
  Assert-Design ($script:appliedCount -eq ([int]$ok) -and $commands.Content.IsEnabled) "Modeless cost editor applies changes only on acceptance ($ok)"
 }
 Invoke-Internal $commands 'SetIntegerBusy' @($true)
 $commands.Close()
 Assert-Design ($commands.WindowState -eq 'Minimized' -and (Read-Field $commands '_closeAfterWork') -and (Read-Field $commands '_stopAfterCurrent')) 'Close while partitioning immediately releases the screen and requests a stop'
 Invoke-Internal $commands 'SetIntegerBusy' @($false)
 $commands.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
 Assert-Design (!$commands.IsVisible -and $null -eq [Axisnetextr.PlugIn_SlicingPanel]::_inst) 'After a cancelled solve the window closes and can be reopened'
} finally {
 if($commands.IsVisible){Invoke-Internal $commands 'SetIntegerBusy' @($false);$commands.Close()}
}
