$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$null,$null)
$type=$pipeline.GetType()
$low=Wall 0 0 8600 0 'low';$low.ArrangementSchemeId='fixture'
$upper=Wall 4300 0 8600 0 'upper';$upper.ArrangementSchemeId='fixture';$upper.BotBaseElev=3000;$upper.TopBaseElev=6000
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();$walls.Add($low);$walls.Add($upper)
$type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$walls))|Out-Null
$type.GetField('roofContextWalls',$flags).SetValue($pipeline,$walls)
$lowerFloor=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new();$lowerFloor.Add($low)
$parts=$type.GetMethod('PreSplitMacroWalls',$flags).Invoke($pipeline,(,$lowerFloor))
if($parts.Count -ne 2){throw 'Upper coverage boundary did not split the lower macro wall'}
$hasUpper=$type.GetMethod('HasUpperCoverage',$flags)
if($hasUpper.Invoke($pipeline,@($parts[0].Item1,$low,$walls))){throw 'Low roof segment incorrectly treated as covered'}
if(-not $hasUpper.Invoke($pipeline,@($parts[1].Item1,$low,$walls))){throw 'Covered segment lost upper wall'}
$construct=$type.GetMethod('ConstructionFor',$flags)
foreach($edge in @((Wall 8600 0 8600 4000 'east'),(Wall 8600 4000 0 4000 'north'),(Wall 0 4000 0 0 'west'))){$edge.ArrangementSchemeId='fixture';$lowerFloor.Add($edge);$walls.Add($edge)}
$type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$walls))|Out-Null
$roof=$construct.Invoke($pipeline,@($low,$lowerFloor,$true,$true,$true))
if(-not $roof.HasParapetWall -or $roof.HasRabbet){throw 'Low roof construction has wrong flags'}
$covered=$construct.Invoke($pipeline,@($low,$lowerFloor,$true,$true,$false))
if($covered.HasParapetWall -or -not $covered.HasRabbet){throw 'Covered construction has wrong flags'}
'PASS partial upper-wall coverage produces low roof and covered segments separately'
# Upper walls that only touch the far endpoint do not cover the lower segment.
$upper.ConPts[0]=[GuiDB.DbPt]::new(8600,0,3000);$upper.ConPts[1]=[GuiDB.DbPt]::new(12000,0,3000)
$type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$walls))|Out-Null
if($hasUpper.Invoke($pipeline,@($low,$low,$walls))){throw 'Endpoint contact incorrectly suppressed parapet'}
'PASS endpoint contact is not upper coverage'
$merge=$type.GetMethod('MergeWholePanelCandidate',$flags)
function Cuts([double[]]$values){$r=[Collections.Generic.List[double]]::new();foreach($v in $values){$r.Add($v)};return ,$r}
$start=[GuiDB.DbPt]::new(0,0,0);$direction=[GuiDB.DbPt]::new(1,0,0)
$holes=[Collections.Generic.List[Axisnetextr.EbWallHole]]::new()
$holes.Add([Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(1200,0,0),[GuiDB.DbPt]::new(2800,0,0),2000))
$cuts=Cuts @(0,2000,4090);$mandatory=Cuts @(0,4090)
$removed=$merge.Invoke($pipeline,@($cuts,$mandatory,4090.0,4200.0,$start,$direction,$holes))
if($removed -ne 1 -or $cuts.Count -ne 2){throw 'Legal short span did not become whole-panel candidate'}
$cuts=Cuts @(0,2000,4090);$mandatory=Cuts @(0,2000,4090)
if($merge.Invoke($pipeline,@($cuts,$mandatory,4090.0,4200.0,$start,$direction,$holes)) -ne 0){throw 'Mandatory seam was removed'}
$mandatory=Cuts @(0,4300);$cuts=Cuts @(0,2100,4300)
if($merge.Invoke($pipeline,@($cuts,$mandatory,4300.0,4200.0,$start,$direction,$holes)) -ne 0){throw 'Oversized whole panel was accepted'}
$holes.Clear();$holes.Add([Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(100,0,0),[GuiDB.DbPt]::new(2100,0,0),2000))
$cuts=Cuts @(0,2000,4090);$mandatory=Cuts @(0,4090)
if($merge.Invoke($pipeline,@($cuts,$mandatory,4090.0,4200.0,$start,$direction,$holes)) -ne 0){throw 'Insufficient opening limb was accepted'}
'PASS whole-panel candidate preserves mandatory seams, transport width and opening limbs'
# Joint direction and opening-aware final cuts must agree for a 4300 mm axis span:
# both X ends retain a 4500 mm panel; both Y owners shorten it to 4080 mm (including corner gaps).
$agent=[Axisnetextr.P5C3OnlineAgentAlgorithm]::new($null)
$agent.GetType().GetProperty('IsPrepared').GetSetMethod($true).Invoke($agent,@($true))|Out-Null
$cutMap=$agent.GetType().GetField('_wallCuts',$flags).GetValue($agent)
$pipeline=[Axisnetextr.Cmd_06_ModularSlicing+ModularSlicingPipeline]::new($null,$null,$agent,$null)
$walls=[Collections.Generic.List[Axisnetextr.EbWallPanel]]::new()
$bottom=Wall 0 0 4300 0 'bottom'
foreach($w in @($bottom,(Wall 4300 0 4300 6000 'right'),(Wall 4300 6000 0 6000 'top'),(Wall 0 6000 0 0 'left'))){
 $w.ArrangementSchemeId='opening-fixture';$walls.Add($w)
 $mid=[Math]::Sqrt([Math]::Pow($w.ConPts[1].X-$w.ConPts[0].X,2)+[Math]::Pow($w.ConPts[1].Y-$w.ConPts[0].Y,2))/2
 $cutMap.Add($w.UniqueId,(Cuts @($mid)))
}
$holes=[Collections.Generic.List[Axisnetextr.EbWallHole]]::new()
$opening=[Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(1350,0,0),[GuiDB.DbPt]::new(2950,0,0),0);$opening.OpeningWidth=1600;$holes.Add($opening)
$type.GetField('nodePlanningHoles',$flags).SetValue($pipeline,$holes)
$type.GetMethod('ResolveLayoutAxes',$flags).Invoke($pipeline,(,$walls))|Out-Null
$parts=$type.GetMethod('PreSplitMacroWalls',$flags).Invoke($pipeline,(,$walls))
$floors=[Collections.Generic.Dictionary[double,Collections.Generic.List[Tuple[Axisnetextr.EbWallPanel,Axisnetextr.EbWallPanel]]]]::new();$floors.Add(0,$parts)
$outer=[Collections.Generic.HashSet[string]]::new();foreach($w in $walls){$outer.Add($w.UniqueId)|Out-Null}
$plan=$type.GetMethod('PlanNodeDirections',$flags).Invoke($pipeline,@($floors,$outer,4200.0,20.0))
$target=$parts|Where-Object {$_.Item2.UniqueId -eq $bottom.UniqueId};$a=$plan[$target.Item1.UniqueId]
$length=4500+$a.Item1+$a.Item2
if($length -gt 4200 -or $length -lt 4000){throw "Opening direction did not prefer the fitting whole panel: $length"}
$physicalStart=[GuiDB.DbPt]::new(-100-$a.Item1,0,0)
$cuts=Cuts @(0,(2150-$physicalStart.X),$length);$mandatory=Cuts @(0,$length)
$aware=$type.GetMethod('MergeOpeningAwareCandidate',$flags)
if($aware.Invoke($pipeline,@($cuts,$mandatory,$length,4200.0,$physicalStart,$direction,$holes)) -ne 1){throw 'Actual cut policy differs from opening-aware direction planning'}
if($cuts.Count -ne 2){throw 'Opening center seam survived whole-panel policy'}
'PASS 4500/4080 joint fixture selects fitting direction and removes opening seam even without optional whole-panel mode'
$hostCheck=$type.GetMethod('OpeningBelongsToWall',$flags)
if(-not $hostCheck.Invoke($pipeline,@($opening,$target.Item1))){throw 'Opening host missed a valid wall'}
$perpendicular=Wall 2150 -1000 2150 1000 'perpendicular'
$parallel=Wall 0 1000 4300 1000 'parallel'
$otherFloor=Wall 0 0 4300 0 'other-floor';$otherFloor.BotBaseElev=3000
foreach($wrongHost in @($perpendicular,$parallel,$otherFloor)){
 if($hostCheck.Invoke($pipeline,@($opening,$wrongHost))){throw 'Opening attached to a perpendicular, remote or other-floor wall'}
}
$cuts=Cuts @(0,2000,4090);$mandatory=Cuts @(0,2000,4090)
if($aware.Invoke($pipeline,@($cuts,$mandatory,4090.0,4200.0,$start,$direction,$holes)) -ne 0){throw 'Opening priority removed a mandatory seam'}
'PASS opening host excludes perpendicular, remote and other-floor walls; mandatory seams remain protected'