$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyCoordinatedWholePanels.ps1"
$planner=$type.GetMethod('PlanIntactOpeningCuts',$flags)
$cache=$type.GetProperty('openingPlanCache',$flags)
$p1Cases=[Collections.Generic.List[string]]::new()
$bridge=$type.Assembly.GetType('Axisnetextr.P1ContractBridge')
$static=[Reflection.BindingFlags]'Static,NonPublic'
$rules=$bridge.GetMethod('LoadRuleset',$static).Invoke($null,@())
function HoleList($start,$end,$z=0){
 $list=[Collections.Generic.List[Axisnetextr.EbWallHole]]::new()
 $h=[Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new($start,0,$z),[GuiDB.DbPt]::new($end,0,$z),$z)
 $h.OpeningWidth=$end-$start;$list.Add($h);return ,$list
}
function Intact($rows,$maximum){$cache.GetValue($pipeline).Clear();return ,$planner.Invoke($pipeline,@($rows,[double]$maximum))}
function CheckCuts($rows,$plan,$maximum){
 foreach($r in $rows){
  $cuts=$plan[$r.Wall.UniqueId];if($null -eq $cuts){throw 'Expected intact opening path missing'}
  for($k=1;$k -lt $cuts.Count;$k++){
   $span=$cuts[$k]-$cuts[$k-1];$width=$span
   if($k -gt 1){$width-=10};if($k -lt $cuts.Count-1){$width-=10}
   if($span -gt $maximum+0.5 -or $width -lt 899.5){throw 'Intact path violates panel width'}
  }
  foreach($h in $r.Holes){foreach($cut in @($cuts|Select-Object -Skip 1|Select-Object -SkipLast 1)){
   $global=$r.Start.X+$cut*$r.Direction.X
   if($global -gt $h.ConPts[0].X-409.99 -and $global -lt $h.ConPts[1].X+409.99){throw 'Intact path entered opening or limb zone'}
  }}
  $request=[Axisnetextr.Cmd_06_ModularSlicing+SafeSegmentData]::new()
  $request.segment_id='opening-case-'+$p1Cases.Count;$request.length=$r.Length;$request.max_limit=$maximum
  $request.wall_height=3000;$request.wall_thickness=200
  foreach($h in $r.Holes){
   $center=(($h.ConPts[0].X+$h.ConPts[1].X)/2-$r.Start.X)*$r.Direction.X+(($h.ConPts[0].Y+$h.ConPts[1].Y)/2-$r.Start.Y)*$r.Direction.Y
   $request.holes.Add($center);$request.hole_widths.Add($h.OpeningWidth)
  }
  $internal=Cuts @($cuts|Select-Object -Skip 1|Select-Object -SkipLast 1)
  $request.nodes=$internal
  $problem=$bridge.GetMethod('BuildProblem',$static).Invoke($null,@($request,$rules))
  $solution=$bridge.GetMethod('BuildSolution',$static).Invoke($null,@($problem,$request,$internal,'csharp_repaired',$null))
  $p1Cases.Add('{"problem":'+$problem.ToString([Newtonsoft.Json.Formatting]::None)+',"solution":'+$solution.ToString([Newtonsoft.Json.Formatting]::None)+',"ruleset":'+$rules.ToString([Newtonsoft.Json.Formatting]::None)+'}')
 }
}
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$rows=[Activator]::CreateInstance($listType)
$w=Wall 0 0 4290 0 'normal-side'
$rows.Add((Row $w 4290 (HoleList 1500 2700)))
$plan=Intact $rows 2700;CheckCuts $rows $plan 2700
if($plan[$w.UniqueId].Count -ne 4){throw 'Normal transport did not choose three panels around intact opening'}
'PASS 4290 mm wall under 2700 mm transport uses opening-side seams, accepting extra panels before any center cut'
$rows[0].Length=2700;$rows[0].Mandatory=Cuts @(0,2700);$rows[0].Holes=HoleList 400 2300
$plan=Intact $rows 2700;CheckCuts $rows $plan 2700
if($plan[$w.UniqueId].Count -ne 2){throw '1900 mm opening still forced to center cut under normal transport'}
'PASS 1900 mm opening with 400 mm limbs stays whole at 2700 mm'
$rows[0].Length=4290;$rows[0].Mandatory=Cuts @(0,4290);$rows[0].Holes=HoleList 1200 2800
$plan=Intact $rows 4200;CheckCuts $rows $plan 4200
'PASS 4290 mm wall under 4200 mm transport can move a seam outside the opening'
$rows[0].Holes=HoleList 1100 3100
if((Intact $rows 2700).Count -ne 0){throw 'Impossible intact opening path violated transport or limb constraints'}
'PASS intact opening too wide for 2700 mm retains validated fallback'
# Two segments of the same macro wall: the long plain segment must not block the short window segment.
$rows=[Activator]::CreateInstance($listType)
$lower=Wall 0 0 4080 0 'low-short';$upper=Wall 0 0 4080 0 'up-short';$upper.BotBaseElev=3000
$a=Row $lower 4080 (HoleList 1200 2800);$a.OriginalUid='macro-low';$rows.Add($a)
$b=Row $upper 4080 (HoleList 1200 2800 3000);$b.OriginalUid='macro-up';$b.Start.Z=3000;$rows.Add($b)
foreach($z in @(0,3000)){
 $w=Wall 4300 0 10300 0 'long';$w.BotBaseElev=$z;$r=Row $w 6000 $empty
 $r.OriginalUid=if($z -eq 0){'macro-low'}else{'macro-up'};$r.Start=[GuiDB.DbPt]::new(4300,0,$z);$rows.Add($r)
}
$pairs=$agent.GetType().GetField('_verticalPairs',$flags).GetValue($agent);$pairs.Add([Tuple]::Create('macro-low','macro-up'))
$plan=Intact $rows 4200
if($plan.Count -ne 2 -or $plan[$lower.UniqueId].Count -ne 2 -or $plan[$upper.UniqueId].Count -ne 2){throw 'Other macro segment still vetoed paired whole panels'}
'PASS paired short segments merge independently of long segments on the same macro walls'
# The reported L-corner dimensions: 4290 mm long wall and 2419 mm neighbour.
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$agent.GetType().GetProperty('IsPrepared').GetSetMethod($true).Invoke($agent,@($true))|Out-Null
$cutMap=$agent.GetType().GetField('_wallCuts',$flags).GetValue($agent)
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$long=Wall 0 0 0 4090 'long';$short=Wall 0 0 2219 0 'short'
foreach($w in @($long,$short)){$w.ArrangementSchemeId='4290-fixture';$walls.Add($w)}
$cutMap.Add($long.UniqueId,(Cuts @(2045)));$cutMap.Add($short.UniqueId,(Cuts @()))
$holes=[Collections.Generic.List[Axisnetextr.EbWallHole]]::new()
$h=[Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(0,1200,0),[GuiDB.DbPt]::new(0,2800,0),0);$h.OpeningWidth=1600;$holes.Add($h)
$type.GetField('nodePlanningHoles',$flags).SetValue($pipeline,$holes)
$type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$walls))|Out-Null
$parts=$type.GetMethod('PreSplitMacroWalls',$flags).Invoke($pipeline,(,$walls))
$floors=[Collections.Generic.Dictionary[double,Collections.Generic.List[Tuple[Axisnetextr.EbWallPanel,Axisnetextr.EbWallPanel]]]]::new();$floors.Add(0,$parts)
$outer=[Collections.Generic.HashSet[string]]::new();$outer.Add($long.UniqueId)|Out-Null
$plan=$type.GetMethod('PlanNodeDirections',$flags).Invoke($pipeline,@($floors,$outer,4200.0,20.0))
$p=$parts|Where-Object {$_.Item2.UniqueId -eq $long.UniqueId};$adjust=$plan[$p.Item1.UniqueId]
$len=[GuiMath.GMath]::Distance2D($p.Item1.ConPts[0],$p.Item1.ConPts[1])+$adjust.Item1+$adjust.Item2
if([Math]::Abs($len-4080) -gt 0.5){throw ('4290 mm wall did not retreat behind 2419 mm neighbour: '+$len)}
'PASS 2419 mm neighbour wraps 4290 mm opening wall to produce 4080 mm whole panel at mixed inner/outer L corner'
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$rows=[Activator]::CreateInstance($listType)
$lower=Wall 0 0 4290 0 'forward';$upper=Wall 4290 0 100 0 'reverse';$upper.BotBaseElev=3000
$rows.Add((Row $lower 4290 (HoleList 1500 2700)))
$r=Row $upper 4190 (HoleList 1500 2700 3000);$r.Start=[GuiDB.DbPt]::new(4290,0,3000);$r.Direction=[GuiDB.DbPt]::new(-1,0,0);$rows.Add($r)
$pairs=$agent.GetType().GetField('_verticalPairs',$flags).GetValue($agent);$pairs.Add([Tuple]::Create($lower.UniqueId,$upper.UniqueId))
$plan=Intact $rows 2700;CheckCuts $rows $plan 2700
$records=[Activator]::CreateInstance($recordsType)
foreach($r in $rows){
 $record=[Activator]::CreateInstance($recordType,$true);$record.OriginalWallUid=$r.OriginalUid
 $record.PhysicalStart=$r.Start;$record.Direction=$r.Direction;$record.CutBoundariesMm=$plan[$r.Wall.UniqueId];$records.Add($record)
}
$gate.Invoke($null,@($agent,$records))|Out-Null
'PASS reversed upper wall with different endpoint uses exactly aligned opening-side seams across floors'
[IO.File]::WriteAllText('F:\EasyBIM\tests\opening-last-resort-p1.json','['+[string]::Join(',',$p1Cases)+']',[Text.UTF8Encoding]::new($false))
function Estimate($id,$cuts,$price){
 $e=[Axisnetextr.SlicingCostEstimate]::new();$e.SchemeId=$id;$e.ScopeId='same-project';$e.GeometryFeasible=$true;$e.ResourcesFeasible=$true;$e.OpeningCrossingSeamCount=$cuts
 $item=[Axisnetextr.SlicingCostItem]::new();$item.Key='test';$item.Label='test';$item.Unit='panel';$item.Quantity=1;$item.UnitPrice=$price;$item.QuantityBasis='fixture';$item.QuoteBasis='fixture';$e.Items.Add($item)
 return $e
}
$estimates=[Collections.Generic.List[Axisnetextr.SlicingCostEstimate]]::new()
$cheap=Estimate 'cheap-center' 1 100;$intact=Estimate 'intact' 0 1000;$intactCheap=Estimate 'intact-cheaper' 0 900
$estimates.Add($cheap);$estimates.Add($intact);$estimates.Add($intactCheap)
$rank=[Axisnetextr.SlicingEconomics]::Rank($estimates)
if($rank[0].SchemeId -ne 'intact-cheaper' -or $rank[1].SchemeId -ne 'intact' -or $rank[2].SchemeId -ne 'cheap-center'){throw 'Cost ranking overrode opening preservation priority'}
$intact.ResourcesFeasible=$false;$intactCheap.ResourcesFeasible=$false
$rank=[Axisnetextr.SlicingEconomics]::Rank($estimates)
if($rank.Count -ne 1 -or $rank[0].SchemeId -ne 'cheap-center'){throw 'Opening priority bypassed resource feasibility'}
'PASS economic ranking preserves openings before price, retains cost order within a tier, and keeps resource gates'
