$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$collector=[Axisnetextr.SlicingQuantityCollector]
$shape=$collector.GetMethod('WallShape',$flags)
$local=$collector.GetMethod('LocalNodes',$flags)

# Inactive historical dimensions must not create a new mold.
$a=Wall 0 0 2000 0 'fixture'
$b=Wall 0 0 2000 0 'fixture'
$a.HasRabbet=$false;$b.HasRabbet=$false
$b.LapDepth=333;$b.RabbetDepth=222;$b.ParapetWallHeight=999;
if($shape.Invoke($null,@($a)) -ne $shape.Invoke($null,@($b))){throw 'Inactive construction changed mold type'}
$b.HasRabbet=$true
if($shape.Invoke($null,@($a)) -eq $shape.Invoke($null,@($b))){throw 'Active construction was omitted'}

# Non-level endpoints, reversed second wall, and parapets.
$a=Wall 0 0 1990 0 'unequal'
$b=Wall 4000 0 2010 0 'unequal'

$a.TopEndOffset=200;$a.BotEndOffset=-100;$b.TopEndOffset=500;$b.BotEndOffset=100
$a.HasParapetWall=$true;$b.HasParapetWall=$true;$a.ParapetWallHeight=500;$b.ParapetWallHeight=500

$parts=[Collections.Generic.List[GuiDB.DbElement]]::new();$parts.Add($a);$parts.Add($b)
$measured=[Axisnetextr.SlicingQuantityCollector]::Collect([Axisnetextr.ConnectionModelAccess]::new($view,$parts),[Axisnetextr.SlicingCostProfile]::new(),20,10)
if([Math]::Abs(($measured.Quantities | Where-Object {$_.Key -eq 'wall-joint'}).Quantity-3.6) -gt 0.000001){throw 'Endpoint overlap/parapet seam incorrect'}
if([Math]::Abs($measured.MinimumLiftHeightM-4.1) -gt 0.000001){throw 'Lift height omitted endpoint offsets'}

# Real slab layout: a plate belongs only to the pair that generated it, even
# though the third slab lies within the old symmetric proximity envelope.
$s1=Slab 0 1995;$s2=Slab 2005 4000;$s3=Slab 0 1995
$s3.IsInitializing=$true;foreach($pt in $s3.ConPts){$pt.Y-=4010};$s3.IsInitializing=$false
$parts=[Collections.Generic.List[GuiDB.DbElement]]::new();$parts.Add($s1);$parts.Add($s2);$parts.Add($s3)
$model=[Axisnetextr.ConnectionModelAccess]::new($view,$parts)
$measured=[Axisnetextr.SlicingQuantityCollector]::Collect($model,[Axisnetextr.SlicingCostProfile]::new(),20,10)
$seamPlates=@($model.Elements | Where-Object {$_ -is [Axisnetextr.EbSlabPlate] -and $_.ConPts[0].X -gt 1999 -and $_.ConPts[0].X -lt 2001})
if($seamPlates.Count -eq 0){throw 'Expected slab seam plates'}
foreach($plate in $seamPlates){
 if(-not $model.NodeBelongsTo($plate,$s1.UniqueId) -or -not $model.NodeBelongsTo($plate,$s2.UniqueId) -or $model.NodeBelongsTo($plate,$s3.UniqueId)){throw 'Slab ownership leaked to adjacent plate'}
}

# Real wall layout at two elevations must not assign lower seam plates upstairs.
$parts=[Collections.Generic.List[GuiDB.DbElement]]::new()
$lower1=Wall 0 0 1990 0 'lower';$lower2=Wall 2010 0 4000 0 'lower'
$upper1=Wall 0 0 1990 0 'upper';$upper2=Wall 2010 0 4000 0 'upper'
foreach($w in @($upper1,$upper2)){$w.BotBaseElev=3000;$w.TopBaseElev=6000;foreach($pt in $w.ConPts){$pt.Z+=3000};}
foreach($w in @($lower1,$lower2,$upper1,$upper2)){$parts.Add($w)}
$model=[Axisnetextr.ConnectionModelAccess]::new($view,$parts)
$engine=[Axisnetextr.Cmd_07_BoltLayout+BoltEngine]::new($model)
$engine.ExecuteLayout(240,190,6,20,20,20)|Out-Null
$lowerNodes=@($model.Elements | Where-Object {$_ -is [Axisnetextr.EbStraightPlate] -and $_.ConPts[0].Z -lt 3000})
if($lowerNodes.Count -ne 4){throw 'Missing lower floor node fixture'}
foreach($plate in $lowerNodes){if($model.NodeBelongsTo($plate,$upper1.UniqueId) -or -not $model.NodeBelongsTo($plate,$lower1.UniqueId)){throw 'Cross-floor ownership leak'}}
$lowerList=[Collections.Generic.List[GuiDB.DbElement]]::new();$upperList=[Collections.Generic.List[GuiDB.DbElement]]::new()
foreach($plate in $model.Elements | Where-Object {$_ -is [Axisnetextr.EbStraightPlate]}){
 if($model.NodeBelongsTo($plate,$lower1.UniqueId)){$lowerList.Add($plate)}
 if($model.NodeBelongsTo($plate,$upper1.UniqueId)){$upperList.Add($plate)}
}
$lowerSignature=$local.Invoke($null,@($lowerList,$lower1.ConPts[0],$lower1.ConPts[1],[double]0))
$upperSignature=$local.Invoke($null,@($upperList,$upper1.ConPts[0],$upper1.ConPts[1],[double]3000))
if($lowerSignature -ne $upperSignature){throw 'Identical local nodes changed mold signature across floors'}

# Rotate the complete arrangement: local node features must stay identical.
$rotated=[Collections.Generic.List[GuiDB.DbElement]]::new()
foreach($plate in $lowerList){
 $copy=$plate
 foreach($pt in $copy.ConPts){$oldX=$pt.X;$pt.X=-$pt.Y+10000;$pt.Y=$oldX+20000}
 $rotated.Add($copy)
}
$rotatedSignature=$local.Invoke($null,@($rotated,[GuiDB.DbPt]::new(10000,20000,0),[GuiDB.DbPt]::new(10000,21990,0),[double]0))
if($rotatedSignature -ne $lowerSignature){throw 'Rotated local node features changed mold signature'}

# Full slab connection dimensions and local orientation affect mold features.
$plate=$seamPlates[0]
$list=[Collections.Generic.List[GuiDB.DbElement]]::new();$list.Add($plate)
$argsForNode=@($list,$s1.ConPts[0],$s1.ConPts[1],[double]3000)
$before=$local.Invoke($null,$argsForNode)
$plate.IsInitializing=$true;$plate.BaseWidth+=20;$plate.IsInitializing=$false
if($before -eq $local.Invoke($null,$argsForNode)){throw 'Slab plate width missing from mold signature'}
$before=$local.Invoke($null,$argsForNode)
$plate.IsInitializing=$true;$plate.BoltNumPerSide=2;$plate.IsInitializing=$false
if($before -eq $local.Invoke($null,$argsForNode)){throw 'Bolt pattern missing from mold signature'}

# Application snapshot is detached from later prices, quantities and node edits.
$profile=[Axisnetextr.SlicingCostProfile]::new();$profile.Quotes[0].Price=123;$profile.Quotes[0].Source='Fixture only'
$row=[Axisnetextr.SlicingCandidatePreview]::new();$row.SchemeId='frozen-fixture';$row.Quantities=$measured;$row.Amount='123'
$frozen=[Axisnetextr.SlicingEconomicApplication]::Freeze($row,$profile,$true)
$original=$frozen.ToString()
$profile.Quotes[0].Price=999;$profile.Nodes.CornerLeg=180;$row.Amount='999';$row.Quantities.Cargo.Clear()
if($frozen.ToString() -ne $original){throw 'Application record changed with live inputs'}
$roundtrip=[Newtonsoft.Json.Linq.JObject]::Parse($original)
$saveRecord=[Axisnetextr.SlicingEconomicApplication].GetMethod('SaveRecord',$flags)
$readNodes=[Axisnetextr.SlicingEconomicApplication].GetMethod('ReadNodes',$flags)
$recordPath=Join-Path $PSScriptRoot 'ui-artifacts\economics\application-record-test.json'
$saveRecord.Invoke($null,@([string]$recordPath,$roundtrip))|Out-Null
# A second save exercises the atomic replacement path as well as initial creation.
$saveRecord.Invoke($null,@([string]$recordPath,$roundtrip))|Out-Null
$restored=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($recordPath))
$restoredNodes=$readNodes.Invoke($null,(,$restored))
if($restoredNodes.CornerLeg -ne 140 -or $restored['candidate']['Amount'].ToString() -ne '123'){throw 'Saved application record could not be restored'}
$bad=[Newtonsoft.Json.Linq.JObject]::Parse('{"schema":"wrong"}')
$rejected=$false;try{$readNodes.Invoke($null,(,$bad))|Out-Null}catch{$rejected=$true}
if(-not $rejected){throw 'Unrecognized saved record accepted'}
$partial=[Axisnetextr.SlicingEconomicApplication].GetMethod('RequireNoPartialMatch',$flags)
$prior=[Newtonsoft.Json.Linq.JObject]::Parse('{"economic_evaluation":true,"component_ids":["panel-a","panel-b"]}')
$ids=[Collections.Generic.HashSet[string]]::new();$ids.Add('panel-a')|Out-Null
$rejected=$false;try{$partial.Invoke($null,@($prior,$ids))|Out-Null}catch{$rejected=$true}
if(-not $rejected){throw 'Deleting a panel bypassed saved economic record'}
$ids.Clear();$ids.Add('unrelated-panel')|Out-Null;$partial.Invoke($null,@($prior,$ids))|Out-Null
$savedNodes=$roundtrip['project_profile']['Nodes'].ToObject([Axisnetextr.SlicingNodeDimensions])
foreach($step in @('L','straight','slab','composite')){
 $values=[Axisnetextr.SlicingEconomicApplication]::Values($savedNodes,$step)
 [Axisnetextr.SlicingEconomicApplication]::RequireMatching($savedNodes,$step,$values)
 $values[0]+=1;$rejected=$false
 try{[Axisnetextr.SlicingEconomicApplication]::RequireMatching($savedNodes,$step,$values)}catch{$rejected=$true}
 if(-not $rejected){throw "Mismatched $step parameters accepted"}
}
$savedNodes.EdgeDistance=40;$rejected=$false
try{$savedNodes.Validate()}catch{$rejected=$true}
if(-not $rejected){throw 'Preview silently accepted engine-clamped edge distance'}
'PASS: endpoint/parapet quantities, cross-floor and adjacent slab ownership, active mold features, immutable application snapshot, four node parameter guards'
