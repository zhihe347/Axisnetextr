$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicsUI.ps1"
$validate=[Axisnetextr.P5C3OnlineAgentAlgorithm].GetMethod('ValidateResponseSource',[Reflection.BindingFlags]'Static,NonPublic')
$source=$null
foreach($seed in @('None','101','102','103')){
 $path=Join-Path $PSScriptRoot "..\..\docs\成本接入_20260928\live\candidate-$seed.json"
 $response=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($path))
 $problem=$response['problem'];$inference=$response['inference']
 $hash=$problem['metadata']['source_graph_sha256'].ToString()
 if($null -eq $source){$source=$hash}elseif($hash -ne $source){throw 'Saved candidates have different source models'}
 $graph=[Newtonsoft.Json.Linq.JObject]::Parse('{"graph_sha256":"'+$source+'"}')
 $validate.Invoke($null,@($graph,$problem,$inference))|Out-Null
 $wrong=[Newtonsoft.Json.Linq.JObject]::Parse('{"graph_sha256":"another-source"}')
 $rejected=$false;try{$validate.Invoke($null,@($wrong,$problem,$inference))|Out-Null}catch{$rejected=$true}
 if(-not $rejected){throw 'Mismatched source accepted'}
 $mismatch=$inference.DeepClone();$mismatch['problem_graph_sha256']=[Newtonsoft.Json.Linq.JValue]::new('another-problem')
 $rejected=$false;try{$validate.Invoke($null,@($graph,$problem,$mismatch))|Out-Null}catch{$rejected=$true}
 if(-not $rejected){throw 'Mismatched inference accepted'}
}
'PASS: four saved multi-candidate responses share source; wrong source and inference hashes rejected'
