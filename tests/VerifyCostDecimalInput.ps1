$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$original=[Axisnetextr.SlicingCostProfile]::CreateReferenceProfile()
$window=[Axisnetextr.SlicingCostSettingsWindow]::new($original)
$fields=$window.GetType().GetField('choiceFields',$flags).GetValue($window)
function Field($path){$fields|Where-Object {$_.GetBindingExpression([Windows.Controls.ComboBox]::TextProperty).ParentBinding.Path.Path -eq $path}}
$density=Field 'DensityTonM3'
foreach($text in @('2','2.','2.5','2.50')){
 $density.SetCurrentValue([Windows.Controls.ComboBox]::TextProperty,$text)
 if($density.Text -ne $text){throw "Intermediate decimal edit rewritten: $text"}
}
$rigging=Field 'RiggingTon';$rigging.SetCurrentValue([Windows.Controls.ComboBox]::TextProperty,'0.125')
$commit=$window.GetType().GetMethod('Commit',$flags)
if(-not $commit.Invoke($window,@()) -or $window.Profile.DensityTonM3 -ne 2.5 -or $window.Profile.RiggingTon -ne 0.125){throw 'Save did not flush fractional values without leaving the input'}
if($null -ne $original.DensityTonM3){throw 'Editing draft changed original project'}
$density.SetCurrentValue([Windows.Controls.ComboBox]::TextProperty,'2..5')
if($commit.Invoke($window,@())){throw 'Invalid decimal accepted'}
$density.SetCurrentValue([Windows.Controls.ComboBox]::TextProperty,'0')
if(-not $commit.Invoke($window,@()) -or $window.Profile.DensityTonM3 -ne 0){throw 'Explicit zero was lost'}
$density.SetCurrentValue([Windows.Controls.ComboBox]::TextProperty,'')
if(-not $commit.Invoke($window,@()) -or $null -ne $window.Profile.DensityTonM3){throw ('Blank did not clear nullable value: value='+$window.Profile.DensityTonM3+' feedback='+$window.GetType().GetField('feedback',$flags).GetValue($window).Text)}
$grids=$window.GetType().GetField('grids',$flags).GetValue($window)
# Exercise the actual column bindings used by the in-place editors.
foreach($spec in @(@(0,'Price','7.55'),@(1,'TripPrice','1800.25'),@(2,'ShiftPrice','2200.75'))){
 $grid=$grids[$spec[0]];$path=$spec[1];$value=$spec[2]
 $row=if($spec[0] -eq 0){$window.Profile.Quotes[0]}elseif($spec[0] -eq 1){[Axisnetextr.SlicingTruck]::new()}else{[Axisnetextr.SlicingCrane]::new()}
 $column=$grid.Columns|Where-Object {$_.Binding.Path.Path -eq $path}
 $editor=[Windows.Controls.TextBox]::new();$editor.DataContext=$row
 [Windows.Data.BindingOperations]::SetBinding($editor,[Windows.Controls.TextBox]::TextProperty,$column.Binding)|Out-Null
 $editor.SetCurrentValue([Windows.Controls.TextBox]::TextProperty,($value.Split('.')[0]+'.'))
 if(-not $editor.Text.EndsWith('.')){throw 'Grid editor removed decimal separator'}
 $editor.SetCurrentValue([Windows.Controls.TextBox]::TextProperty,$value);$editor.GetBindingExpression([Windows.Controls.TextBox]::TextProperty).UpdateSource()
 if($row.$path -ne [decimal]$value){throw "Fractional price not committed: $path"}
}
$serialized=[Newtonsoft.Json.JsonConvert]::SerializeObject($window.Profile)
if($serialized -notmatch '7.55'){throw 'Decimal quote lost on export'}
$window.Close()
'PASS decimal typing, pending save, invalid input, blank versus zero, isolated draft, quote/truck/crane column bindings and export precision'
