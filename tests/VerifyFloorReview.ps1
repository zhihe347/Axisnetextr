param([Parameter(Mandatory=$true)][string]$PluginDll,[Parameter(Mandatory=$true)][string]$Artifacts,[Parameter(Mandatory=$true)][string]$Drawing)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$env:TEMP=$env:TMP=[IO.Directory]::CreateDirectory((Join-Path $Artifacts 'scratch')).FullName
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
function Invoke-Review($obj,[string]$method,[object[]]$values=@()){
    $obj.GetType().GetMethod($method,$flags).Invoke($obj,$values)
}
function Invoke-Button($button) {
    if (!$button -or !$button.IsEnabled){throw "Disabled or missing command"}
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
function Find-Buttons($view) {
    if($view -is [Windows.Controls.Button]){return $view}
    if($view -is [Windows.Controls.Panel]){foreach($child in $view.Children){Find-Buttons $child}}
    elseif($view -is [Windows.Controls.Border]){Find-Buttons $view.Child}
    elseif($view -is [Windows.Controls.ScrollViewer]){Find-Buttons $view.Content}
}
$before=(Get-FileHash -LiteralPath $Drawing).Hash
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($Drawing),[Axisnetextr.ArchitecturalProject])
# Reopen an actual excluded short trace on the private in-memory copy.
$line=@($p.Items|Where-Object {$_.Kind -eq '待核墙线' -and $_.Excluded})[0]
if(!$line){throw 'This test requires a plan with an excluded unresolved trace'}
$line.Excluded=$false
$line.Reviewed=$false
$line.RecognitionIssue='短段双线间距较少见，请核对类别。'
$lineId=$line.Id
$floor=$p.Sources|Where-Object Id -eq $line.SourceId
$floor.InventoryReviewed=$false
$wizard=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$p,2)
$right=Read-Field $wizard 'right'
$primary=Read-Field $wizard 'primary'
try {
    Save-View $wizard 'review' 1336 800
    $scroll=Read-Field $wizard 'reviewScroll'
    "Sidebar height $($scroll.ExtentHeight) / $($scroll.ViewportHeight)"
    Assert-Design ($scroll.ScrollableHeight -lt 1) 'Primary review tools fit the reference window'
    Assert-Design (!@($right.Children|Where-Object {$_ -is [Windows.Controls.Expander]}).Count) 'No hidden task groups'
    Assert-Design ($primary.Content -eq '定位待核项') 'Primary command names the next task'
    $buttons=@(Find-Buttons $right)
    $menus=@($buttons|Where-Object ContextMenu)
    Assert-Design ($menus.Count -eq 3 -and $menus[0].ContextMenu.Items.Count -ge 8 -and $menus[1].ContextMenu.Items.Count -eq 3) 'Drawing, repair and floor management are accessible without expanding the sidebar'
    Save-View $wizard 'review-small' 940 530
    Assert-Design ($primary.TranslatePoint([Windows.Point]::new($primary.ActualWidth,$primary.ActualHeight),$wizard.Content).X -le 941) 'Primary command is visible at minimum width'
    Save-View $wizard 'review' 1336 800
    $locate=@($buttons|Where-Object {$_.Content -is [Windows.Controls.TextBlock] -and $_.Content.Text -like '定位*'})[0]
    Invoke-Button $locate
    $selected=Read-Field $wizard 'selected'
    Assert-Design ($selected.Id -eq $line.Id -and $primary.Content -eq '保留为墙并继续') 'Directly locate one wall and expose the correct decision'
    Save-View $wizard 'wall' 1336 800
    $marks=@((Read-Field $wizard 'canvas').Children | Where-Object {$_ -is [Windows.Shapes.Ellipse] -and $_.Tag -eq $line})
    Assert-Design ($marks.Count -eq 2) 'Both ends of a short trace stay visible above overlapping walls and openings'
    $exclude=@(Find-Buttons $right|Where-Object Content -eq '排除这段辅助线')[0]
    Invoke-Button $exclude
    Assert-Design ($line.Excluded -and $line.Reviewed -and $primary.Content -eq '进入结构布置') 'Exclude an auxiliary line in one action'
    Save-View $wizard 'checked' 1336 800
    Invoke-Review $wizard 'UndoArchitecture' @($false)
    $line=@($p.Items|Where-Object Id -eq $lineId)[0]
    Assert-Design (!$line.Excluded -and $line.Kind -eq '待核墙线') 'Undo restores the trace and the pending state'
    if(!$((Read-Field $wizard 'selected'))){Invoke-Button $primary}
    Invoke-Button $primary
    Assert-Design ($line.Kind -eq '墙体' -and !$line.Excluded -and $line.Reviewed) 'Retain the trace as a wall without adding free-form notes'
    Invoke-Review $wizard 'UndoArchitecture' @($false)
    Invoke-Review $wizard 'UndoArchitecture' @($true)
    Assert-Design ((@($p.Items|Where-Object Id -eq $lineId)[0]).Kind -eq '墙体') 'Redo restores the wall'
    Invoke-Review $wizard 'SelectItem' (,$null)
    $menus=@(Find-Buttons $right|Where-Object ContextMenu)
    $menus[0].ContextMenu.Items[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent))
    Assert-Design ((Read-Field $wizard 'drawKind') -eq '墙体' -and (Read-Field $wizard 'mode') -eq 'line') 'Drawing a wall expects two endpoints'
    Invoke-Review $wizard 'SelectItem' (,$null)
    $door=@($p.Items|Where-Object {$_.Kind -eq '门窗洞口' -and !$_.Excluded})[0]
    Invoke-Review $wizard 'SelectItem' (,$door.PSObject.BaseObject)
    Save-View $wizard 'opening' 1336 800
    Assert-Design ((Read-Field $wizard 'height') -and (Read-Field $wizard 'evidence')) 'Opening dimensions and source record remain editable'
}finally{ $wizard.Close() }
Assert-Design ((Get-FileHash -LiteralPath $Drawing).Hash -eq $before) 'The user file is unchanged'
