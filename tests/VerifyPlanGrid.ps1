param([string]$PluginDll,[string]$Artifacts,[string]$ProjectFile)
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$env:EASYBIM_TEST_ARTIFACTS=$Artifacts
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
[void][IO.Directory]::CreateDirectory($Artifacts)
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($ProjectFile),[Axisnetextr.ArchitecturalProject])
$s=$p.Structure.Schemes|Where-Object Id -eq $p.Structure.BuiltSchemeId
$floor=$s.Floors[0]
$grid=$backend.GetType('Axisnetextr.ArrangementGrid')
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$draft=$grid.GetMethod("Draft",$static)
$reconcile=$grid.GetMethod("Reconcile",$static)
$letters=$grid.GetMethod("RowName",$static)
$plan=$draft.Invoke($null,[object[]]@($p,$s.PSObject.BaseObject,$floor))
$axes=[Collections.Generic.List[Axisnetextr.MyDemoAxis]]::new()
$legacy=[Collections.Generic.List[Axisnetextr.MyDemoAxis]]::new()
$draw=[Axisnetextr.MyDemoAxis].GetMethod("DrawGrid",$flags)
function AxisState($axis,$scale) {
 $axis.ViewSc=$scale
 [void]$draw.Invoke($axis,$false)
 $circle=$axis.Circles[0]
 $lines=foreach($line in $axis.Lines){
   [ordered]@{from=@($line.PtSt.X,$line.PtSt.Y);to=@($line.PtEnd.X,$line.PtEnd.Y);style=$line.StyleIndex;pen=$line.WidthIndex}
 }
 [ordered]@{name=$axis.AxisName;x=$circle.CPt.X;y=$circle.CPt.Y;r=$circle.Rad1;pen=$circle.WidthIndex;segments=@($lines)}
}
foreach($row in $plan){
 $axis=$row.Axis
 $axes.Add($axis)
 foreach($g in $row.Sources){
  $part=[Axisnetextr.MyDemoAxis]::new([GuiDB.DbPt]::new($g[2],$g[3],0),[GuiDB.DbPt]::new($g[0],$g[1],0),$axis.AxisName)
  $mem=[IO.MemoryStream]::new();$wr=[IO.BinaryWriter]::new($mem)
  $wr.Write([int]0);$wr.Write([string]$axis.AxisName)
  foreach($v in @($true,$true,$true,$true,$false)){$wr.Write([bool]$v)}
  foreach($n in @(3000,3,4000,4000)){$wr.Write([double]$n)}
  $wr.Flush();$mem.Position=0
  $part.DataLoad([IO.BinaryReader]::new($mem));$legacy.Add($part)
  $wr.Dispose()
 }
}
"Imported $($legacy.Count) lines, $($axes.Count) grid axes"
Assert-Design ($legacy.Count -eq 17 -and $axes.Count -eq 9) 'The 17 imported fragments include one one-sided axis'
$diff=$reconcile.Invoke($null,[object[]]@($plan,$legacy))
Assert-Design ($diff.Add.Count -eq 9 -and $diff.Remove.Count -eq 17) 'Version zero grid consolidation matches reversed source fragments'
$diff=$reconcile.Invoke($null,[object[]]@($plan,$axes))
Assert-Design (!$diff.Add.Count -and !$diff.Remove.Count) 'Repeating the grid command is a no-op'
$unrelated=[Axisnetextr.MyDemoAxis]::new([GuiDB.DbPt]::new(20000,0,0),[GuiDB.DbPt]::new(20000,10600,0),'User')
$legacy.Add($unrelated)
$diff=$reconcile.Invoke($null,[object[]]@($plan,$legacy))
Assert-Design (!$diff.Remove.Contains($unrelated) -and $diff.Remove.Count -eq 17) 'User grid is preserved'
$names=(1..25|ForEach-Object {$letters.Invoke($null,@([int]$_))})
Assert-Design (($names -join ' ') -eq 'A B C D E F G H J K L M N P Q R S T U V W X Y AA AB') 'Alphabet omits I O Z'
foreach($scale in @(50,100,150)){
 $state=@(foreach ($axis in $axes){ AxisState $axis $scale })
 [IO.File]::WriteAllText((Join-Path $Artifacts "grid-$scale.json"),($state|ConvertTo-Json -Depth 7))
 Assert-Design (($state.name -join ',') -eq '1,2,3,A,B,C,D,E,F') "1:$scale coordinate order"
 foreach ($gridItem in $state) {
   if ($gridItem.pen -ne 5 -or [Math]::Abs($gridItem.r*2/$scale-8) -gt .001 -or $gridItem.segments[0].style -ne 2) {throw "Pen / size / style $($gridItem.name) $($gridItem.pen) $($gridItem.r) $($gridItem.segments[0].style) / $scale"}
   if (($gridItem.name -match '[0-9]' -and $gridItem.y -ge -800) -or ($gridItem.name -notmatch '[0-9]' -and $gridItem.x -ge -100)){throw 'Circle on structure'}
   $end=$gridItem.segments[-1].to
   $r=[Math]::Sqrt([Math]::Pow($end[0]-$gridItem.x,2)+[Math]::Pow($end[1]-$gridItem.y,2))
   if ([Math]::Abs($r-$gridItem.r) -gt .001){throw 'Leader is not tangent to the circle edge'}
   foreach($adjacentItem in $state){
     if($gridItem.name -eq $adjacentItem.name){continue}
     if([Math]::Pow($gridItem.x-$adjacentItem.x,2)+[Math]::Pow($gridItem.y-$adjacentItem.y,2) -lt [Math]::Pow(9.99*$scale,2)){throw "Touching circles $($gridItem.name) and $($adjacentItem.name)"}
   }
 }
 "PASS 1:$scale native circle size, centreline, leader, no collisions"
}
$m=[IO.MemoryStream]::new()
$writer=[IO.BinaryWriter]::new($m)
$axes[4].DataSave($writer);$writer.Flush();$m.Position=0
$copy=[Axisnetextr.MyDemoAxis]::new($axes[4].ConPts[0],$axes[4].ConPts[1],'saved')
$copy.DataLoad([IO.BinaryReader]::new($m))
Assert-Design ((AxisState $copy 150).y -eq (AxisState $axes[4] 150).y) 'Folded leader survives project serialization'
$writer.Dispose()
$edited=$axes[4].EleCopy($false)
$edited.ConPts[1].X+=200
$trial=[Collections.Generic.List[Axisnetextr.MyDemoAxis]]::new()
$trial.Add($edited)
$diff=$reconcile.Invoke($null,[object[]]@($plan,$trial))
Assert-Design (!$diff.Remove.Contains($edited) -and $diff.Retained -eq 1 -and $diff.Add.Count -eq 8) 'Keep an edited grid instead of silently replacing it'

