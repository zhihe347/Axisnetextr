param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,[Parameter(Mandatory=$true)][string]$Artifacts)
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
[IO.Directory]::CreateDirectory($Artifacts)|Out-Null
$boot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$change=[Axisnetextr.LayoutFeedbackSource].GetMethod('ChangeDirections',$flags)
$results=@()
foreach($case in @('ok','invalid','readback','activate','publish','rollback')){
    $targets=[Collections.Generic.List[Axisnetextr.EbSlab]]::new()
    $moves=[Collections.Generic.Dictionary[string,string]]::new()
    foreach($i in 0,1){
        $s=[Axisnetextr.EbSlab]::new()
        $s.LayoutSpanDirection='X'
        $s.SlicingReviewStatus="review $i"
        $targets.Add($s)
        $moves.Add($s.UniqueId,'Y')
    }
    if($case -eq 'invalid'){$moves[$s.UniqueId]='Z'}
    $state=@{activations=0;publish=0;read=0}
    $activate=[Action[Axisnetextr.EbSlab]]{param($s)
        $state.activations++
        if($case -eq 'activate' -and $state.activations -eq 2){throw 'activation failed'}
    }
    $read=[Func[string]]{
        $state.read++
        if($case -eq 'rollback'){return 'foreign'}
        if($case -eq 'readback' -and $state.read -eq 1){return 'foreign'}
        if($targets[0].LayoutSpanDirection -eq 'X' -and $targets[1].LayoutSpanDirection -eq 'X'){return 'original'}
        if($targets[0].LayoutSpanDirection -eq 'Y' -and $targets[1].LayoutSpanDirection -eq 'Y'){return 'new'}
        return 'partial'
    }
    $publish=[Action]{ $state.publish++; if($case -eq 'publish'){throw 'load failed'} }
    $errorText=''
    try{ $change.Invoke($null,[object[]]@($targets,$moves,'original','new',$activate,$read,$publish)) }
    catch{ $errorText=$_.Exception.ToString() }
    if($case -eq 'ok'){
        if($errorText -or $state.publish -ne 1 -or $state.activations -ne 2 -or
            @($targets|Where-Object {$_.LayoutSpanDirection -ne 'Y' -or $_.SlicingReviewStatus -ne '跨向调整，支承待核'}).Count){throw "Successful write failed $errorText"}
    }else{
        if(!$errorText){throw "$case incorrectly accepted"}
        foreach($i in 0,1){
            if($targets[$i].LayoutSpanDirection -ne 'X' -or $targets[$i].SlicingReviewStatus -ne "review $i"){throw "$case partial undo"}
        }
        if($case -eq 'rollback' -and !$errorText.Contains('未能完整恢复')){throw 'Unverified rollback must be reported'}
        if($case -in @('readback','activate','publish') -and !$errorText.Contains('已恢复原跨向')){throw "$case not checked after rollback"}
        if($case -ne 'publish' -and $state.publish){throw "$case unexpected publish"}
        if($case -eq 'publish' -and ($state.read -ne 2 -or $state.publish -ne 1)){throw 'Publication failure not exercised'}
        if($case -eq 'invalid' -and $state.activations){throw 'Invalid move touched a slab'}
    }
    $results+=[ordered]@{case=$case;calls=$state;direction=$targets[0].LayoutSpanDirection;review=$targets[0].SlicingReviewStatus}
    "PASS $case"
}
$results|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $Artifacts 'direction-editing.json') -Encoding utf8
