param([string]$PluginDll,[string]$Artifacts,[string]$Archive,[string]$ArchiveEarlier)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$env:EASYBIM_TEST_ARTIFACTS=$Artifacts
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
[void][IO.Directory]::CreateDirectory($Artifacts)

$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$widthType=$backend.GetType("Axisnetextr.WallWidthRow")
$windowType=$backend.GetType("Axisnetextr.WallWidthWindow")
function Get-Dimensions($folder,[int]$index) {
  $src=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $folder 'input.json')))['source']
  $preview=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $folder 'result.json')))['result']['partition_previews'][$index]
  $geo=$preview['geometry_result']
  $scheme=[Axisnetextr.SlicingCandidatePreview]::new()
  $scheme.Name="方案 $($index+1)"
  $scheme.WallWidths=$widthType.GetMethod('Read',$static).Invoke($null,[object[]]@($src,$geo))
  $scheme.WallWidthLimit=$widthType.GetMethod('Limit',$static).Invoke($null,[object[]](,$geo))
  $summary=$backend.GetType("Axisnetextr.LayoutTrialRunner").GetMethod("Quantities",$static).Invoke($null,[object[]](,$preview))
  Write-Host $summary
  if($summary.Contains('无放宽')){throw 'Unverified relaxation claim'}
  foreach($item in $scheme.WallWidths) {
    if([Math]::Abs($item.Nominal-$item.Start-$item.End-$item.Width) -gt .000001){throw 'Incorrect deduction'}
  }
  return $scheme
}
$scheme=Get-Dimensions $Archive 0
$rows=$scheme.WallWidths
Assert-Design ($rows.Count -eq 25 -and $scheme.WallWidthLimit -eq 4) '25 walls with 4 exceptions permitted per continuous wall'
$rem=@($rows|Where-Object Remainder)
Assert-Design ($rem.Count -eq 17 -and ($rem|Group-Object Wall|Sort-Object Count -Descending)[0].Count -eq 3) '17 remainders, at most three on one wall'
Assert-Design (@($rows|Where-Object {[Math]::Abs($_.Height-3650) -lt .000001}).Count -eq 16 -and @($rows|Where-Object Width -gt 3600.000001).Count -eq 0) '3650 is height and never width'
$integer=$rows|Where-Object {[Math]::Abs($_.Width-3595) -lt .000001}|Select-Object -First 1
Assert-Design ($integer -and !$integer.Remainder) '3600 nominal is modular even when finished at 3595'
$w=$windowType.GetConstructors($flags)[0].Invoke([object[]]@($scheme))
Save-View $w 'widths' 958 608
$cb=$w.Content.Children|Where-Object {$_ -is [System.Windows.Controls.CheckBox]}
$cb.IsChecked=$true
$dt=$w.Content.Children|Where-Object {$_ -is [System.Windows.Controls.DataGrid]}
Assert-Design ($dt.Items.Count -eq 17) 'Filter uses nominal widths'
Save-View $w 'remainders' 900 516
$w.Close()
if($ArchiveEarlier) {
 $historical=Get-Dimensions $ArchiveEarlier 1
 $legacy=$historical.WallWidths|Where-Object {[Math]::Abs($_.Width-3445) -lt .000001 -and [Math]::Abs($_.Start-10) -lt .000001}|Select-Object -First 1
 Assert-Design ($legacy -and $legacy.Remainder -and [Math]::Abs($legacy.Nominal-3460) -lt .000001 -and [Math]::Abs($legacy.End-5) -lt .000001) 'Historical width 3460 - 10 - 5 = 3445'
}
