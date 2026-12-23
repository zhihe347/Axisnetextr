param([string]$PluginDll=$(if($env:EASYBIM_TEST_PLUGIN_DLL){$env:EASYBIM_TEST_PLUGIN_DLL}else{'F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll'}))
$ErrorActionPreference='Stop'
trap { Write-Output $_.Exception.ToString(); Write-Output $_.ScriptStackTrace; exit 1 }
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @'
using System;using System.IO;using System.Reflection;
public static class NodeDirectionResolver {
 public static void Install(){AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
 var p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");return File.Exists(p)?Assembly.LoadFrom(p):null;};}
}
'@
[NodeDirectionResolver]::Install()
[Reflection.Assembly]::LoadFrom($PluginDll)|Out-Null
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Wall($x1,$y1,$x2,$y2,$id,$z=0){
 $w=[Axisnetextr.EbWallPanel]::new([GuiDB.DbPt]::new($x1,$y1,$z),[GuiDB.DbPt]::new($x2,$y2,$z),$z,($z+3000),$false)
 $w.Thickness=200;$w.UniqueId=$id;$w.ArrangementSchemeId='node-fixture';return $w
}
function Plan($inputWalls,$detectOuter=$false,$agent=$null,$holes=$null){
 $pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
 $type=$pipeline.GetType()
 if($null -ne $holes){$type.GetField('nodePlanningHoles',$flags).SetValue($pipeline,$holes)}
 $type.GetField('roofContextWalls',$flags).SetValue($pipeline,$inputWalls)
 $type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$inputWalls))|Out-Null
 $floors=[Collections.Generic.Dictionary[double,Collections.Generic.List[Tuple[Axisnetextr.EbWallPanel,Axisnetextr.EbWallPanel]]]]::new()
 foreach($level in @($inputWalls|ForEach-Object {$_.BotBaseElev}|Sort-Object -Unique)){
  $walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
  foreach($w in $inputWalls){if($w.BotBaseElev -eq $level){$walls.Add($w)}}
  $floors.Add($level,$type.GetMethod('PreSplitMacroWalls',$flags).Invoke($pipeline,(,$walls)))
 }
 $outer=[Collections.Generic.HashSet[string]]::new()
 if($detectOuter){$outer=$type.GetMethod('DetectOuterWalls',$flags).Invoke($pipeline,(,$inputWalls))}
 $result=$type.GetMethod('PlanNodeDirections',$flags).Invoke($pipeline,@($floors,$outer,4200.0,20.0))
 $rects=@()
 foreach($floor in $floors.Values){foreach($pair in $floor){
  $w=$pair.Item1;$a=$result[$w.UniqueId];$p=$w.ConPts[0];$q=$w.ConPts[1];$len=[Math]::Sqrt([Math]::Pow($q.X-$p.X,2)+[Math]::Pow($q.Y-$p.Y,2));$dx=($q.X-$p.X)/$len;$dy=($q.Y-$p.Y)/$len
  $sx=$p.X-$dx*$a.Item1;$sy=$p.Y-$dy*$a.Item1;$ex=$q.X+$dx*$a.Item2;$ey=$q.Y+$dy*$a.Item2
  $actual=$len+$a.Item1+$a.Item2;if($actual -lt 899.5){throw 'Plan accepted short wall'}
  $half=$w.Thickness/2
  $rects+=,[pscustomobject]@{X1=[Math]::Min($sx,$ex)-[Math]::Abs($dy)*$half;X2=[Math]::Max($sx,$ex)+[Math]::Abs($dy)*$half;Y1=[Math]::Min($sy,$ey)-[Math]::Abs($dx)*$half;Y2=[Math]::Max($sy,$ey)+[Math]::Abs($dx)*$half;Z=$w.BotBaseElev}
 }}
 for($i=0;$i -lt $rects.Count;$i++){for($j=$i+1;$j -lt $rects.Count;$j++){
  $a=$rects[$i];$b=$rects[$j]
  if($a.Z -eq $b.Z -and [Math]::Min($a.X2,$b.X2)-[Math]::Max($a.X1,$b.X1) -gt 0.5 -and [Math]::Min($a.Y2,$b.Y2)-[Math]::Max($a.Y1,$b.Y1) -gt 0.5){throw 'Node plan overlaps walls'}
 }}
 return $pipeline.NodeDirectionReport
}
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$walls.Add((Wall 0 0 900 0 'a'));$walls.Add((Wall 0 0 0 2000 'b'))
$walls.Add((Wall 10000 0 12000 0 'c'));$walls.Add((Wall 10000 0 10000 900 'd'))
$report=Plan $walls
if($report -notmatch 'X向主导' -or $report -notmatch 'Y向主导'){throw 'Node choices still globally fixed'}
'PASS opposite L nodes choose different directions without overlap or short walls'
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$walls.Add((Wall -2000 0 2000 0 't-x'));$walls.Add((Wall 0 0 0 2000 't-y'))
Plan $walls|Out-Null
$walls.Add((Wall 0 -2000 0 0 'cross-y'))
Plan $walls|Out-Null
'PASS T and cross junctions retain split walls and avoid overlap'
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$walls.Add((Wall 0 0 2000 0 'thin'));$thick=Wall 0 0 0 2000 'thick';$thick.Thickness=400;$walls.Add($thick)
Plan $walls|Out-Null
'PASS unequal wall thickness cannot produce overlapping selected junction'
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$walls.Add((Wall 0 0 900 0 'low-x'));$walls.Add((Wall 0 0 0 2000 'low-y'))
$walls.Add((Wall 0 0 900 0 'high-x' 3000));$walls.Add((Wall 0 0 0 2000 'high-y' 3000))
$first=Plan $walls
$walls.Reverse();$second=Plan $walls
if($first -ne $second){throw 'Input enumeration changed decisions'}
if(($first -split 'X向主导').Count -ne 3){throw 'Matching vertical nodes lost consistency'}
'PASS vertical consistency and input ordering stability'
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$walls.Add((Wall 0 0 500 0 'too-short'));$walls.Add((Wall 0 0 0 2000 'other'))
$failed=$false;try{Plan $walls|Out-Null}catch{$failed=$true}
if(-not $failed){throw 'Impossible fixture was accepted'}
'PASS impossible junction rejected without dropping wall'
$graph=Get-Content -LiteralPath 'F:\PrecastSplitting\results\p5c1_building_graph\2026-10-04\20261004T061803540Z_building_coordination_graph.json' -Raw|ConvertFrom-Json
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
foreach($stack in $graph.wall_stacks){foreach($item in $stack.physical_walls){
 $w=Wall $item.axis_start_mm.x $item.axis_start_mm.y $item.axis_end_mm.x $item.axis_end_mm.y $item.wall_uid $item.bottom_elevation_mm
 $w.TopBaseElev=$item.top_elevation_mm;$w.Thickness=$item.thickness_mm;$walls.Add($w)
}}
$timer=[Diagnostics.Stopwatch]::StartNew();$report=Plan $walls $true;$timer.Stop()
Write-Output ('PASS saved building graph node plan with outer-wall rules; elapsed '+$timer.ElapsedMilliseconds+' ms')
$replay=Get-Content -LiteralPath 'F:\EasyBIM\tests\oct02-replay.json' -Raw|ConvertFrom-Json
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$cutMap=$agent.GetType().GetField('_wallCuts',$flags).GetValue($agent)
$agent.GetType().GetProperty('IsPrepared').GetSetMethod($true).Invoke($agent,@($true))|Out-Null
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
foreach($item in $replay.problem.walls){
 $selection=$replay.inference.selections|Where-Object {$_.entity_kind -eq 'wall' -and $_.entity_uid -eq $item.wall_uid}
 $candidate=$item.candidates|Where-Object {$_.candidate_id -eq $selection.candidate_id}
 $cuts=[Collections.Generic.List[double]]::new();foreach($c in $candidate.cut_positions_mm){$cuts.Add($c)};$cutMap.Add($item.wall_uid,$cuts)
 $a=$item.local_axis.global_start_mm;$b=$item.local_axis.global_end_mm
 $w=Wall $a.x $a.y $b.x $b.y $item.wall_uid $item.bottom_elevation_mm;$w.TopBaseElev=$item.top_elevation_mm;$walls.Add($w)
}
Plan $walls $true $agent|Out-Null
'PASS recorded Agent cuts remain compatible with node direction planning'
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$agent.GetType().GetProperty('IsPrepared').GetSetMethod($true).Invoke($agent,@($true))|Out-Null
$cutMap=$agent.GetType().GetField('_wallCuts',$flags).GetValue($agent)
$cutMap.Add('uncut-wide',[Collections.Generic.List[double]]::new())
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();$walls.Add((Wall 0 0 6000 0 'uncut-wide'))
$failed=$false;try{Plan $walls $false $agent|Out-Null}catch{$failed=$true}
if(-not $failed){throw 'Uncut oversized Agent panel escaped width gate'}
'PASS oversized Agent panel with zero internal cuts is rejected'
