param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,[string]$Artifacts=$env:EASYBIM_TEST_ARTIFACTS,[string]$Trials='')
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
if(!$Trials){$Trials=Join-Path (Split-Path $Artifacts) 'trials'}
$setup=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyWorkflowDesign.ps1'))
$testRoot=$PSScriptRoot
$setup=$setup.Replace('$PSScriptRoot','$testRoot')
Invoke-Expression $setup.Substring($setup.IndexOf('$boot='),$setup.IndexOf("if(Test-Section 'Ribbon')")-$setup.IndexOf('$boot='))
$static=[Reflection.BindingFlags]'Static,NonPublic'
$runner=$backend.GetType('Axisnetextr.LayoutTrialRunner')
$windowType=[Axisnetextr.LayoutFeedbackWindow]
$method=$runner.GetMethod('Summarize',$static)
foreach($key in 'NarrowSlab','MissingDirection','MissingSupport','FewerStrips'){
    $folder=Get-ChildItem -LiteralPath $Trials -Directory |Where-Object {$_.Name.StartsWith($key+'-') -and (Test-Path (Join-Path $_.FullName 'comparison.txt'))}|Sort-Object LastWriteTime -Descending|Select-Object -First 1
    if(!$folder){throw "Run VerifyFeedbackTrial.ps1 -Scenario $key first"}
    $source=$trial=$null
    foreach($run in (Get-ChildItem -LiteralPath $folder.FullName -Directory)){
        $inp=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $run.FullName 'input.json')))
        $out=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $run.FullName 'result.json')))
        if($inp['source']['input_token'].ToString().StartsWith('layout-trial:')){
            $trial=$inp['source']; $after=$out['result']['first_partition_preview']
        }else{
            $source=$inp['source'];$before=$out['result']['first_partition_preview'];$report=$out['result']
        }
    }
    if(!$source -or !$trial){throw "$key missing one or both model snapshots"}
    $project=[Axisnetextr.ArchitecturalProject]::new()
    $model=[Axisnetextr.LayoutFeedbackSource]::Read($project,$source,$report)
    $study=$model.Analyze([Axisnetextr.FeedbackLimits]::new())
    $window=[Axisnetextr.LayoutFeedbackWindow]::new($study)
    $windowType.GetField('FromPartition',$flags).SetValue($window,$true)
    # Use the actual completed solver result without starting another job.
    $result=$method.Invoke($null,[object[]]@($before,$after,$trial))
    $done=[Threading.Tasks.Task].GetMethods() | Where-Object Name -eq 'FromResult' | Select-Object -First 1
    $completed=$done.MakeGenericMethod(@($result.GetType())).Invoke($null,@($result))
    $callback=$windowType.GetField('Test',$flags)
    $code={param($a,$selection,$cancel,$progress) $progress.Invoke('test');return $completed}.GetNewClosure()
    $callback.SetValue($window,[Management.Automation.LanguagePrimitives]::ConvertTo($code,$callback.FieldType))
    $windowType.GetMethod('SetButtons',$flags).Invoke($window,@())
    $rows=Read-Field $window 'rows'
    $table=Read-Field $window 'table'
    $accept=Read-Field $window 'accept'
    $notice=Read-Field $window 'notice'
    $test=Read-Field $window 'trial'
    foreach($row in $rows){$row.Chosen=$false}
    foreach($row in $rows){
        if($row.Item.Kind -ne 'direction'){continue}
        $row.Chosen=$true
        $candidate=$model.Trial($study,$window.Selected)
        if($candidate['source_fingerprint'].ToString() -eq $trial['source_fingerprint'].ToString()){break}
        $row.Chosen=$false
    }
    Assert-Design ($window.Selected.Count -eq 1 -and $test.IsEnabled -and !$accept.IsEnabled) "$key matching selection required before applying a change"
    $windowType.GetMethod('RunTrial',$flags).Invoke($window,@())
    if(!$accept.IsEnabled){throw ("Trial unavailable " +$notice.Text)}
    $revised=Read-Field $window 'revised'
    Assert-Design ($revised.Text.Contains('实宽') -and $notice.Text.Contains('调整后') -and (Read-Field $window 'tested') -eq $trial['source_fingerprint'].ToString()) "$key exact panel widths and validated change"
    Save-View $window "feedback-$key" 1160 730
    if($key -eq 'MissingSupport'){
        $prior=[Axisnetextr.PartitionDiagnostics]::Read($before,$source['source_fingerprint'].ToString())
        $laps=@($prior | Where-Object Code -eq 'pending_laps')
        Assert-Design ($laps.Count -eq 1 -and $laps[0].ElementId -eq $window.Selected[0].MemberId -and $laps[0].Detail.Contains('2 块')) 'Group incomplete slab lap checks by their original floor region'
        $noAlignment=$after.DeepClone()
        $noAlignment.Remove('interfloor_review')|Out-Null
        $blocked=$method.Invoke($null,[object[]]@($before,$noAlignment,$trial))
        Assert-Design (!(Read-Field $blocked 'Fingerprint') -and (Read-Field $blocked 'Summary').Contains('跨层')) 'Missing alignment on a multi-storey input without a floor count blocks direct editing'
        foreach ($keyName in 'opening_id','actual_clearance_mm'){
            $alteredOpening=$after.DeepClone()
            if($keyName -eq 'opening_id'){$alteredOpening['opening_relaxations'][0][$keyName]=[Newtonsoft.Json.Linq.JValue]::new('unrelated')}
            else{$alteredOpening['opening_relaxations'][0][$keyName]=[Newtonsoft.Json.Linq.JValue]::new([double]389)}
            $blocked=$method.Invoke($null,[object[]]@($before,$alteredOpening,$trial))
            Assert-Design (!(Read-Field $blocked 'Fingerprint') -and (Read-Field $blocked 'Summary').Contains('洞边')) "A new or worse opening $keyName cannot be masked by unchanged counts"
        }
    }
    if($key -eq 'MissingDirection'){
        $findings=@($table.Items|Where-Object {!$_.Item.CanApply})
        $unlocated=@($findings|Where-Object {!$_.Item.MemberId})
        Assert-Design ($findings.Count -eq 9 -and $unlocated.Count -eq 0) 'One opening and eight relaxed groups point back to walls'
        $table.SelectedItem=($findings | Where-Object {$_.Item.Title -eq '洞边净距放宽'} | Select-Object -First 1)
        $reason=Read-Field $window 'reason'
        Assert-Design ($reason.Text.Contains('390 mm') -and $reason.Text.Contains('400 mm')) 'Reports actual and required distances to the seam'
        Save-View $window "feedback-opening" 1160 730
        Save-View $window "feedback-opening-small" 865 550
    }
    if($key -eq 'NarrowSlab'){
        $altered=$trial.DeepClone()
        $altered['input_token']=[Newtonsoft.Json.Linq.JValue]::new('unrelated')
        $stale=$method.Invoke($null,[object[]]@($before,$after,$altered))
        Assert-Design (!(Read-Field $stale 'Fingerprint')) 'Unrelated solver results cannot enable live edits'
    }
    $row.Chosen=$false
    Assert-Design (!$accept.IsEnabled -and !(Read-Field $window 'tested') -and !(Read-Field $window 'comparison') -and $table.Items.Count -eq $rows.Count) "$key changing selection clears stale approvals and dimensions"
    $window.Close()
}
