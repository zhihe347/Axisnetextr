$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Field($o,$name){return ,($o.GetType().GetField($name,$flags).GetValue($o))}
$parent=[Windows.Controls.StackPanel]::new()
$child=[Axisnetextr.WorkflowUi]::Group($parent,'parent')
$parent.Children[0].IsExpanded=$true
$inner=[Axisnetextr.WorkflowUi]::Group($child,'inner')
$child.Children[0].IsExpanded=$true;$child.Children[0].IsExpanded=$false
$parent.Children.Clear();[Axisnetextr.WorkflowUi]::Group($parent,'parent')|Out-Null
if(-not $parent.Children[0].IsExpanded){throw 'Nested group changed parent expansion state'}
'PASS nested disclosure preserves parent state'
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText("$PSScriptRoot\workflow-20261017\fixture.json"),[Axisnetextr.ArchitecturalProject])
$work=[Axisnetextr.ArrangementWorkbench]::new($null,$p)
(Field $work 'members').SelectedItem=@($p.Structure.Schemes[0].Members|Where-Object Kind -eq 'slab')[0]
$root=$work.Content
foreach($size in @(@(1100,740),@(1420,900))){
 $root.Measure([Windows.Size]::new($size[0],$size[1]));$root.Arrange([Windows.Rect]::new(0,0,$size[0],$size[1]));$root.UpdateLayout()
 $actions=Field $work 'editorActions';$point=$actions.TranslatePoint([Windows.Point]::new(0,0),$root)
 if($actions.ActualHeight -le 0 -or $point.Y+$actions.ActualHeight -gt $size[1] -or $point.X+$actions.ActualWidth -gt $size[0]){throw 'Primary property action clipped'}
 if((Field $work 'canvas').ActualHeight -lt 200){throw 'Toolbars consume drawing workspace'}
}
'PASS property apply stays visible at compact and full window sizes'
$top=$root.Children[0];$tools=@($top.Children|Where-Object {$_ -is [Windows.Controls.Expander]})[0];$tools.IsExpanded=$true
$root.Measure([Windows.Size]::new(1100,740));$root.Arrange([Windows.Rect]::new(0,0,1100,740));$root.UpdateLayout()
if((Field $work 'canvas').ActualHeight -lt 200){throw ('Expanded tools consume drawing workspace: '+(Field $work 'canvas').ActualHeight)}
'PASS expanded tools preserve drawing workspace'
$editor=Field $work 'editor';$manual=@($editor.Children|Where-Object {$_ -is [Windows.Controls.Expander] -and $_.Header -like '*手动调整*'})[0];$manual.IsExpanded=$true
$work.GetType().GetMethod('Edit',$flags).Invoke($work,@())|Out-Null
$manual=@($editor.Children|Where-Object {$_ -is [Windows.Controls.Expander] -and $_.Header -like '*手动调整*'})[0]
if(-not $manual.IsExpanded){throw 'Property refresh collapsed manual options'}
'PASS property refresh preserves expanded manual options'
$work.Close()
