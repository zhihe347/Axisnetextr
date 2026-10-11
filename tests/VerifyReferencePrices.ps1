$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$profile=[Axisnetextr.SlicingCostProfile]::CreateReferenceProfile()
if($profile.Quotes.Count -ne 9 -or @($profile.Quotes|Where-Object {$null -eq $_.Price -or $_.Source -notlike '参考估算*'}).Count -ne 0){throw 'Reference profile incomplete'}
if($profile.Trucks.Count -ne 0 -or $profile.Cranes.Count -ne 0 -or $null -ne $profile.WorkingRadiusM){throw 'Reference profile invented physical resources'}
$wall=$profile.Quotes.Find([Predicate[Axisnetextr.SlicingQuote]]{param($q) $q.Key -eq 'wall-work'})
$wall.Price=0;$wall.Source='Confirmed free';$profile.FillMissingReferencePrices()
if($wall.Price -ne 0 -or $wall.Source -ne 'Confirmed free'){throw 'Reference fill overwrote explicit zero'}
$assembly=$profile.Add('assembly:EbCoverPlate×2+EbVerticalLPlate×1','fixture','组','fixture')
if($assembly.Price -ne 240 -or $assembly.Source -notlike '参考估算*'){throw 'Composite reference price incorrect'}
$unknown=$profile.Add('assembly:UnknownPlate×2','unknown','组','unknown')
if($null -ne $unknown.Price){throw 'Unknown assembly silently priced'}
$settings=[Axisnetextr.SlicingCostSettingsWindow]::new($profile)
if($settings.Profile.Quotes.Count -ne $profile.Quotes.Count){throw 'Clone duplicated rows'}
$cloneWall=$settings.Profile.Quotes|Where-Object {$_.Key -eq 'wall-work'};$cloneWall.Price=999
if($wall.Price -ne 0){throw 'Cancel isolation broken'}
$grids=$settings.GetType().GetField('grids',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($settings)
$truck=$grids[1].Items.AddNew()
# Collection-view AddNew bypasses DataGrid's UI initialization event; invoke that UI hook.
$initialize=[Windows.Controls.DataGrid].GetMethod('OnInitializingNewItem',[Reflection.BindingFlags]'Instance,NonPublic')
$initialize.Invoke($grids[1],@([Windows.Controls.InitializingNewItemEventArgs]::new($truck)))|Out-Null
if($truck.TripPrice -ne 1800 -or $null -ne $truck.PayloadTon -or $null -ne $truck.LongMm){throw 'Truck defaults missing or capability invented'}
$grids[1].Items.CancelNew()
$crane=$grids[2].Items.AddNew()
$initialize.Invoke($grids[2],@([Windows.Controls.InitializingNewItemEventArgs]::new($crane)))|Out-Null
if($crane.ShiftPrice -ne 2200 -or $null -ne $crane.AllowableTon -or $null -ne $crane.RadiusM){throw 'Crane defaults missing or capability invented'}
$grids[2].Items.CancelNew()
$settings.Close();$settings=[Axisnetextr.SlicingCostSettingsWindow]::new([Axisnetextr.SlicingCostProfile]::CreateReferenceProfile())
$root=$settings.Content;$root.Measure([Windows.Size]::new(1080,760));$root.Arrange([Windows.Rect]::new(0,0,1080,760));$root.UpdateLayout()
$bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1080,760,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
$out=Join-Path $PSScriptRoot 'ui-artifacts\economics\reference-prices.png';$stream=[IO.File]::Create($out);try{$encoder.Save($stream)}finally{$stream.Dispose()}
$settings.Close()
'PASS reference defaults, explicit zero preservation, composite pricing, unknown types, clone isolation and price-only resource defaults'
