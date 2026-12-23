$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
function Walk($x){$x;for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($x);$i++){Walk ([Windows.Media.VisualTreeHelper]::GetChild($x,$i))}}
$out=Join-Path $PSScriptRoot 'ui-artifacts/usability';[IO.Directory]::CreateDirectory($out)|Out-Null
function Render($w,$name,$width=1300,$height=850){$r=$w.Content;$r.Measure([Windows.Size]::new($width,$height));$r.Arrange([Windows.Rect]::new(0,0,$width,$height));$r.UpdateLayout();$bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($r);$enc=[Windows.Media.Imaging.PngBitmapEncoder]::new();$enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create((Join-Path $out $name));try{$enc.Save($stream)}finally{$stream.Dispose()}}
$w=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$wall=[Axisnetextr.EbWallPanel]::new([GuiDB.DbPt]::new(0,0,0),[GuiDB.DbPt]::new(3000,0,0),0,3000,$false)
if($wall.ConPts.Count -ne 3){throw 'Fixture must use real wall auxiliary midpoint'}
$data=[Axisnetextr.Cmd_06_ModularSlicing+SchemeData]::new()
$data.ElementsWithView.Add([Tuple[GuiDB.DbElement,string]]::new($wall,'floor1'))
$geometry=$w.GetType().GetMethod('CaptureCandidateGeometry',$flags).Invoke($w,@($data,$false))
if($geometry[0].Points.Length -ne 4 -or -not $w.GetType().GetMethod('HasVolume',$static).Invoke($null,@($geometry[0]))){throw 'Real wall still filtered'}
$legacy=[Axisnetextr.SlicingGeometryRow]::new();$legacy.Kind='墙板';$legacy.Points=[double[]]@(0,0,3000,0,1500,0);$legacy.Bottom=[double[]]@(0,0);$legacy.Top=[double[]]@(3000,3000);$legacy.Thickness=200
if(-not $w.GetType().GetMethod('HasVolume',$static).Invoke($null,@($legacy))){throw 'Legacy wall midpoint not supported'}
$pending=$w.GetType().GetField('_pendingSchemes',$flags).GetValue($w)
foreach($i in 1..8){$row=[Axisnetextr.SlicingCandidatePreview]::new();$row.Name="方案$i";$row.TransportMode=if($i%2){'常规运输'}else{'超宽运输'};$row.Amount=(10000+$i*300).ToString();$row.Walls=1;$row.Geometry.Add($geometry[0]);$pending.Add($row)}
$comparison=$w.GetType().GetMethod('BuildThreeDimensionalComparison',$flags).Invoke($w,@());Render $comparison 'all-schemes.png'
$views=@(Walk $comparison.Content | Where-Object {$_ -is [Windows.Controls.Viewport3D]})
$firstSelectors=@(Walk $comparison.Content|Where-Object {$_ -is [Windows.Controls.ComboBox] -and $_.DisplayMemberPath -eq 'Name'})
if($views.Count -ne 2 -or $firstSelectors.Count -ne 2 -or @($firstSelectors | Where-Object {$_.Items.Count -ne 8}).Count){throw 'Eight candidates must be available in both comparison panes'}
foreach($view in $views){if(@($view.Children[0].Content.Children | Where-Object {$_ -is [Windows.Media.Media3D.GeometryModel3D]}).Count -lt 1){throw 'Wall not drawn'}}
foreach($i in 9..16){$row=[Axisnetextr.SlicingCandidatePreview]::new();$row.Name="方案$i";$row.TransportMode='超宽运输';$row.Amount='123456.78';$row.Geometry.Add($geometry[0]);$pending.Add($row)}
$full=$w.GetType().GetMethod('BuildThreeDimensionalComparison',$flags).Invoke($w,@());Render $full 'sixteen-schemes.png' 1000 650
$fullViews=@(Walk $full.Content|Where-Object {$_ -is [Windows.Controls.Viewport3D]})
if($fullViews.Count -ne 2 -or @($fullViews|Where-Object {$_.ActualHeight -lt 20}).Count -gt 0){throw 'Sixteen-scheme layout hides geometry'}
$selectors=@(Walk $full.Content|Where-Object {$_ -is [Windows.Controls.ComboBox] -and $_.DisplayMemberPath -eq 'Name'})
if($selectors.Count -ne 2 -or @($selectors|Where-Object {$_.Items.Count -ne 16}).Count){throw 'Missing comparison choices'}
foreach($i in 0..15){
 $selectors[0].SelectedIndex=$i
 $full.Content.UpdateLayout()
 $pair=@(Walk $full.Content|Where-Object {$_ -is [Windows.Controls.Viewport3D]})
 if($pair.Count -ne 2 -or -not [object]::ReferenceEquals($selectors[0].SelectedItem,$pending[$i]) -or $selectors[0].SelectedIndex -eq $selectors[1].SelectedIndex){throw "Cannot compare candidate $i"}
 if($pair[0].Camera.Width -ne $pair[1].Camera.Width){throw "Comparison scale not synchronized at $i"}
 foreach($view in $pair){if(@($view.Children[0].Content.Children|Where-Object {$_ -is [Windows.Media.Media3D.GeometryModel3D]}).Count -lt 1){throw "Missing wall in pair $i"}}
}
$selectors[0].SelectedIndex=$selectors[1].SelectedIndex
if($selectors[0].SelectedIndex -eq $selectors[1].SelectedIndex){throw 'Comparison selected same scheme twice'}
$full.Close()
'PASS sixteen schemes at minimum window size and distinct focus selections'
$floor=[Axisnetextr.SlicingFloorConstruction]::new();$floor.Label='二层';$floor.IsGround=$false
$construction=[Axisnetextr.SlicingConstructionWindow]::new([Axisnetextr.SlicingFloorConstruction[]]@($floor))
$fields=$construction.GetType().GetField('rabbetFields',$flags).GetValue($construction)
if(-not $fields['RabbetTopWidth'].IsEnabled){throw 'Rabbet field disabled'}
$fields['RabbetTopWidth'].Text='45';$fields['BottomRabbetTopWidth'].Text='55'
if(-not $construction.Floors[0].OverrideRabbets -or $construction.Floors[0].RabbetTopWidth -ne 45 -or $construction.Floors[0].BottomRabbetTopWidth -ne 55){throw 'Independent rabbet editing failed'}
$expander=@(Walk $construction.Content | Where-Object {$_ -is [Windows.Controls.Expander]})
Render $construction 'rabbets.png' 1000 820
foreach($e in @(Walk $construction.Content | Where-Object {$_ -is [Windows.Controls.Expander]})){$e.IsExpanded=$true}
Render $construction 'rabbets.png' 1000 820
$settings=[Axisnetextr.SlicingCostSettingsWindow]::new([Axisnetextr.SlicingCostProfile]::new())
$choices=$settings.GetType().GetField('choiceFields',$flags).GetValue($settings)
$density=@($choices|Where-Object {$_.GetBindingExpression([Windows.Controls.ComboBox]::TextProperty).ParentBinding.Path.Path -eq 'DensityTonM3'})[0]
$density.Text='2.55'
if(-not $settings.GetType().GetMethod('Commit',$flags).Invoke($settings,@()) -or $settings.Profile.DensityTonM3 -ne 2.55){throw 'Editable choices lose decimals'}
$density.Text='invalid'
if($settings.GetType().GetMethod('Commit',$flags).Invoke($settings,@())){throw 'Invalid dropdown text accepted'}
$hiddenTabs=$settings.Content.Children|Where-Object {$_ -is [Windows.Controls.TabControl]}
$hiddenTabs.SelectedIndex=4;Render $settings 'hidden-invalid.png' 1080 780
if($settings.GetType().GetMethod('Commit',$flags).Invoke($settings,@())){throw 'Invalid hidden dropdown accepted'}
'PASS hidden-tab dropdown validation'
$density.Text='2.5'
$settings.GetType().GetMethod('Commit',$flags).Invoke($settings,@()) | Out-Null
$tabs=$settings.Content.Children|Where-Object {$_ -is [Windows.Controls.TabControl]}
foreach($tab in $tabs.Items){$tab.IsSelected=$true;Render $settings ($tab.Header+'.png') 1080 780}
foreach($pair in @(@('运输资源','添加车型'),@('吊装资源','添加工况'),@('工期与场地','填入情景'))){
    $tab=@($tabs.Items|Where-Object {$_.Header -eq $pair[0]})[0];$tab.IsSelected=$true;Render $settings ($pair[0]+'.png') 1080 780
    if($pair[0] -eq '工期与场地'){@(Walk $settings.Content|Where-Object {$_ -is [Windows.Controls.CheckBox] -and $_.Content -eq '计入工期相关场地费用'})[0].IsChecked=$true}
    $button=@(Walk $settings.Content|Where-Object {$_ -is [Windows.Controls.Button] -and $_.Content -eq $pair[1]})[0]
    if($null -eq $button -or -not $button.IsEnabled){throw ('Preset unavailable: '+$pair[1])}
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Render $settings ($pair[0]+'.png') 1080 780
}
if($settings.Profile.Trucks.Count -lt 1 -or $settings.Profile.Cranes.Count -lt 1 -or $settings.Profile.WallPanelsPerProductionDay -ne 20){throw 'Preset did not populate profile'}
if($settings.Profile.Cranes[$settings.Profile.Cranes.Count-1].AllowableTon -ne 6){throw 'Manufacturer configuration mismatch'}
'PASS vehicle, crane and schedule preset actions'
$w.FindName('LoadingOverlay').Visibility='Visible';Render $w 'running.png'
$comparison.Close();$construction.Close();$settings.Close();$w.Close()
'PASS actual wall capture, old record recovery, eight selectable 3D schemes, separate editable rabbets, dropdown decimals and invalid values'
