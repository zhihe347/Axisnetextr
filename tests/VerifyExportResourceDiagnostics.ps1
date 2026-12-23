param([string]$ExportPath)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
if($ExportPath){
    $json=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($ExportPath))
}else{
    # Reproducible mixed-unit fixture independent of project files.
    $json=[Newtonsoft.Json.Linq.JObject]::Parse(@'
{"project_profile":{
 "DensityTonM3":2500,"WallTransportOrientation":"平放","RiggingTon":0.1,"LiftFactor":1.1,"WorkingRadiusM":50,"WorkingHeightM":12,
 "Trucks":[{"Name":"test","LongMm":12,"ShortMm":5,"ThickMm":5,"PayloadTon":30,"Slots":10,"TripPrice":100}],
 "Cranes":[{"Name":"test","RadiusM":25,"HeightM":20,"AllowableTon":10,"PanelsPerShift":10,"ShiftPrice":100,"MobilizationPrice":0}]},
 "candidates":[{"Name":"test","Quantities":{"Cargo":[{"Kind":"墙板","LongSideMm":3000,"ShortSideMm":2000,"ThicknessMm":200,"EnvelopeVolumeM3":1.2}]}}]}
'@)
}
if($json['candidates'].Count -lt 1){throw 'No candidates'}
$untouched=$json.ToString()
$serializer=[Newtonsoft.Json.JsonSerializer]::new()
$serializer.ObjectCreationHandling=[Newtonsoft.Json.ObjectCreationHandling]::Replace
$profile=$json['project_profile'].ToObject([Axisnetextr.SlicingCostProfile],$serializer)
foreach($candidate in $json['candidates']){
 $snapshot=$candidate['Quantities'].ToObject([Axisnetextr.SlicingQuantitySnapshot],$serializer)
 $original=[Axisnetextr.SlicingResourceEstimator]::Evaluate($snapshot.Cargo,$profile)
 if($original.Feasible -or $original.IssueTitle -ne '运输条件不满足' -or -not $original.Issue.Contains('2500')){throw 'Original resource failure not explained'}
 # Detached hypothetical unit conversion, not an update to the project or an approval of its resource values.
 $copy=$json['project_profile'].ToObject([Axisnetextr.SlicingCostProfile],$serializer)
 $copy.DensityTonM3=2.5
 $copy.Trucks[0].LongMm=12000;$copy.Trucks[0].ShortMm=5000;$copy.Trucks[0].ThickMm=5000
 $afterUnits=[Axisnetextr.SlicingResourceEstimator]::Evaluate($snapshot.Cargo,$copy)
 if($afterUnits.Feasible -or $afterUnits.IssueTitle -ne '吊装条件不满足' -or -not $afterUnits.Issue.Contains('50')){throw 'Crane constraints lost after unit correction'}
 Write-Output ($candidate['Name'].ToString()+': '+$original.IssueTitle+'; hypothetical units: '+$afterUnits.Issue)
}
if($json.ToString() -ne $untouched){throw 'Original export changed'}
$standing=$json['project_profile'].ToObject([Axisnetextr.SlicingCostProfile],$serializer)
$standing.WallTransportOrientation='立式架'
$standing.Trucks[0].RackSlots=$null
$result=[Axisnetextr.SlicingResourceEstimator]::Evaluate($snapshot.Cargo,$standing)
if($result.Feasible -or !$result.Issue.Contains('立式架')){throw 'Missing standing frame specifications not diagnosed'}
'PASS resource diagnostics on all exported candidates; source export unchanged'
