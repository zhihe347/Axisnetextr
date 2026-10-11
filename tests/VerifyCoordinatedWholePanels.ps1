$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyRoofAndWholePanels.ps1"
$rowType=$type.GetNestedType('WholePanelRow',[Reflection.BindingFlags]'NonPublic')
$recordType=$type.GetNestedType('FinalWallCutRecord',[Reflection.BindingFlags]'NonPublic')
$listType=[Collections.Generic.List``1].MakeGenericType($rowType)
$recordsType=[Collections.Generic.List``1].MakeGenericType($recordType)
$coordinate=$type.GetMethod('CoordinatedWholePanels',$flags)
$gate=$type.GetMethod('ValidateOnlineFinalVerticalSeams',[Reflection.BindingFlags]'Static,NonPublic')
function Row($wall,$length,$holes){
 $r=[Activator]::CreateInstance($rowType,$true)
 $r.Wall=$wall;$r.OriginalUid=$wall.UniqueId;$r.Start=[GuiDB.DbPt]::new(0,0,$wall.BotBaseElev)
 $r.Direction=[GuiDB.DbPt]::new(1,0,0);$r.Length=$length;$r.Mandatory=Cuts @(0,$length);$r.Holes=$holes
 return $r
}
$lower=Wall 0 0 4080 0 'lower';$higher=Wall 0 0 4080 0 'higher';$higher.BotBaseElev=3000
$empty=[Collections.Generic.List[Axisnetextr.EbWallHole]]::new()
$rows=[Activator]::CreateInstance($listType);$rows.Add((Row $lower 4080 $holes));$rows.Add((Row $higher 4080 $empty))
$pairs=$agent.GetType().GetField('_verticalPairs',$flags).GetValue($agent)
$pairs.Add([Tuple]::Create($lower.UniqueId,$higher.UniqueId))
$selected=$coordinate.Invoke($pipeline,@($rows,4200.0))
if($selected.Count -ne 2){throw 'Opening on only one floor did not merge both paired floors'}
$records=[Activator]::CreateInstance($recordsType)
foreach($r in $rows){
 $record=[Activator]::CreateInstance($recordType,$true);$record.OriginalWallUid=$r.OriginalUid
 $record.PhysicalStart=$r.Start;$record.Direction=$r.Direction;$record.CutBoundariesMm=Cuts @(0,$r.Length);$records.Add($record)
}
$gate.Invoke($null,@($agent,$records))|Out-Null
'PASS window on one floor merges both paired floors and passes unchanged final vertical gate'
$rows[1].Length=4500;$rows[1].Mandatory=Cuts @(0,4500)
if($coordinate.Invoke($pipeline,@($rows,4200.0)).Count -ne 0){throw 'Oversized paired wall allowed unilateral merging'}
$rows[1].Length=4080;$rows[1].Mandatory=Cuts @(0,2000,4080)
if($coordinate.Invoke($pipeline,@($rows,4200.0)).Count -ne 0){throw 'Paired mandatory seam allowed unilateral merging'}
$rows[1].Mandatory=Cuts @(0,4080)
$narrow=[Collections.Generic.List[Axisnetextr.EbWallHole]]::new();$narrow.Add([Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(100,0,3000),[GuiDB.DbPt]::new(1700,0,3000),3000))
$rows[1].Holes=$narrow
if($coordinate.Invoke($pipeline,@($rows,4200.0)).Count -ne 0){throw 'Insufficient paired opening limb allowed unilateral merging'}
$records[1].CutBoundariesMm=Cuts @(0,2000,4080)
$rejected=$false;try{$gate.Invoke($null,@($agent,$records))|Out-Null}catch{$rejected=$true}
if(-not $rejected){throw 'Final vertical gate no longer rejects panel count mismatch'}
'PASS paired width, mandatory seam and opening limb block both merges; final mismatch gate remains active'
# Two floors, both ends coupled: keep the fitting whole-panel choice across floors.
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$agent.GetType().GetProperty('IsPrepared').GetSetMethod($true).Invoke($agent,@($true))|Out-Null
$cutMap=$agent.GetType().GetField('_wallCuts',$flags).GetValue($agent)
$pairs=$agent.GetType().GetField('_verticalPairs',$flags).GetValue($agent)
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
foreach($z in @(0,3000)){
 foreach($w in @((Wall 0 0 4300 0 'bottom'),(Wall 4300 0 4300 6000 'right'),(Wall 4300 6000 0 6000 'top'),(Wall 0 6000 0 0 'left'))){
  $w.BotBaseElev=$z;$w.TopBaseElev=$z+3000;$w.ArrangementSchemeId='paired-fixture'
  $w.ConPts[0].Z=$z;$w.ConPts[1].Z=$z;$walls.Add($w)
  $len=[Math]::Sqrt([Math]::Pow($w.ConPts[1].X-$w.ConPts[0].X,2)+[Math]::Pow($w.ConPts[1].Y-$w.ConPts[0].Y,2))
  $cutMap.Add($w.UniqueId,(Cuts @($len/2)))
 }
}
for($i=0;$i -lt 4;$i++){$pairs.Add([Tuple]::Create($walls[$i].UniqueId,$walls[$i+4].UniqueId))}
$type.GetField('nodePlanningHoles',$flags).SetValue($pipeline,$holes)
$type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$walls))|Out-Null
$floors=[Collections.Generic.Dictionary[double,Collections.Generic.List[Tuple[Axisnetextr.EbWallPanel,Axisnetextr.EbWallPanel]]]]::new()
foreach($z in @(0,3000)){
 $floor=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();foreach($w in $walls){if($w.BotBaseElev -eq $z){$floor.Add($w)}}
 $floors.Add($z,$type.GetMethod('PreSplitMacroWalls',$flags).Invoke($pipeline,(,$floor)))
}
$outer=[Collections.Generic.HashSet[string]]::new();foreach($w in $walls){$outer.Add($w.UniqueId)|Out-Null}
$plan=$type.GetMethod('PlanNodeDirections',$flags).Invoke($pipeline,@($floors,$outer,4200.0,20.0))
foreach($i in @(0,4)){
 $part=$floors[$walls[$i].BotBaseElev]|Where-Object {$_.Item2.UniqueId -eq $walls[$i].UniqueId}
 $a=$plan[$part.Item1.UniqueId]
 if([Math]::Abs(4500+$a.Item1+$a.Item2-4080) -gt 0.5){throw 'Coupled storey node search lost the fitting whole panel'}
}
'PASS both floors choose 4080 mm together with an opening on only one floor'