param([string]$Plugin,[string]$Output)
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=$Plugin
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Walk($node){
 if($node -isnot [Windows.DependencyObject]){return}
 if($node -is [Windows.Controls.Button] -or $node -is [Windows.Controls.CheckBox]){ $node.GetType().Name+':'+[string]$node.Content }
 if($node -is [Windows.Controls.ComboBox]){'ComboBox'}
 if($node -is [Windows.Controls.TextBox]){'TextBox'}
 foreach($child in [Windows.LogicalTreeHelper]::GetChildren($node)){Walk $child}
}
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText("$PSScriptRoot\workflow-20261017\fixture.json"),[Axisnetextr.ArchitecturalProject])
$records=[ordered]@{}
foreach($step in 0..2){$w=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$p,$step);$records['architecture'+$step]=@(Walk $w.Content|Sort-Object);$w.Close()}
$work=[Axisnetextr.ArrangementWorkbench]::new($null,$p)
$records['structure']=@(Walk $work.Content|Sort-Object)
$list=$work.GetType().GetField('members',$flags).GetValue($work)
foreach($kind in @('wall','slab')){
 $member=@($p.Structure.Schemes[0].Members|Where-Object Kind -eq $kind)[0]
 $list.SelectedItem=$member
 $records[$kind]=@(Walk $work.Content|Sort-Object)
}
$work.Close()
$records|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $Output -Encoding UTF8
'PASS exported operation inventory'
