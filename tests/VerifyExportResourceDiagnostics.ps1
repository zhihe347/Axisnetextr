param([string]$ExportPath)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$json=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($ExportPath))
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
'PASS resource diagnostics on all exported candidates; source export unchanged'
