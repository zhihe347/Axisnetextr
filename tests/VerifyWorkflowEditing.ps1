$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$env:EASYBIM_TEST_ARTIFACTS='F:\EasyBIM\Axisnetextr\tests\workflow-20261017'
. "$PSScriptRoot\VerifyArrangementWorkbench.ps1"
function Render-Workflow($window,$width,$height,$name) {
 $root=$window.Content
 $root.Measure([Windows.Size]::new($width,$height));$root.Arrange([Windows.Rect]::new(0,0,$width,$height));$root.UpdateLayout()
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
 $stream=[IO.File]::Create((Join-Path $env:EASYBIM_TEST_ARTIFACTS $name));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$fixture=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText((Join-Path $taskOut 'fixture.json')),[Axisnetextr.ArchitecturalProject])
$wizard=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$fixture,2)
Render-Workflow $wizard 1100 720 'architecture-1100.png'
$inventory=$wizard.GetType().GetMethod('BuildInventoryWindow',$taskFlags).Invoke($wizard,@())
Render-Workflow $inventory 700 640 'inventory.png'
$footer=$inventory.Content.Children[0];$rows=$inventory.Content.Children[1].Content
# Incomplete confirmation must leave the checklist open and preserve the source.
$fixture.Sources[0].InventoryReviewed=$false
$finish=$footer.Children[1].Children[1]
$finish.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($fixture.Sources[0].InventoryReviewed -or -not $footer.Children[0].Text){throw 'Incomplete inventory was accepted'}
foreach($child in $rows.Children){if($child -is [Windows.Controls.ComboBox]){$child.SelectedItem='已核对'};if($child -is [Windows.Controls.TextBox]){$child.Text='图纸核对，特殊约束交接记录'}}
$finish.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if(-not $fixture.Sources[0].InventoryReviewed -or $fixture.Sources[0].Inventory.Count -ne 7){throw 'Inventory UI did not persist complete entries'}
'PASS inventory UI rejects incomplete entries and persists seven categories'
$wizard.Close()
$savePath=Join-Path $taskOut 'save-roundtrip.json'
[Axisnetextr.WorkflowProjectFiles]::Save($fixture,$savePath)
$fixture.Sources[0].Inventory[0].Note='修改后的依据'
[Axisnetextr.WorkflowProjectFiles]::Save($fixture,$savePath)
$previous=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($savePath+'.previous.json'),[Axisnetextr.ArchitecturalProject])
if($previous.Sources[0].Inventory[0].Note -eq $fixture.Sources[0].Inventory[0].Note){throw 'Previous save was not retained'}
if([Axisnetextr.WorkflowProjectFiles]::PathFor($fixture) -ne $savePath){throw 'Shared project location was lost'}
$wizard=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$fixture,2)
if($wizard.GetType().GetField('projectPath',$taskFlags).GetValue($wizard) -ne $savePath){throw 'Wizard did not inherit project path'}
$wizard.Close()
$workbench=[Axisnetextr.ArrangementWorkbench]::new($null,$fixture)
if($workbench.GetType().GetField('projectPath',$taskFlags).GetValue($workbench) -ne $savePath){throw 'Workbench did not inherit project path'}
$memberList=$workbench.GetType().GetField('members',$taskFlags).GetValue($workbench)
$memberList.SelectedIndex=0
$scheme=$fixture.Structure.Schemes[0];$before=$scheme.Members[0].Thickness
$thickness=$workbench.GetType().GetField('thickness',$taskFlags).GetValue($workbench);$thickness.Text='225'
$editor=$workbench.GetType().GetField('editorActions',$taskFlags).GetValue($workbench)
$apply=@($editor.Children|Where-Object {$_ -is [Windows.Controls.Button] -and $_.Content -eq '应用修改并检查'})[0]
$apply.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($scheme.Members[0].Thickness -ne 225){throw 'Editor did not apply thickness'}
$workbench.GetType().GetMethod('UndoScheme',$taskFlags).Invoke($workbench,@())|Out-Null
if($fixture.Structure.Schemes[0].Members[0].Thickness -ne $before -or $fixture.Structure.Schemes[0].ConfirmedStamp){throw 'Undo did not restore thickness and invalidate confirmation'}
$workbench.Close()
'PASS atomic save, previous version, shared path and scheme edit undo'
