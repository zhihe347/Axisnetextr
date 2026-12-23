param([string]$PluginDll="$PSScriptRoot\..\bin\x64\Debug\Axisnetextr.dll",
    [Parameter(Mandatory=$true)][string]$Archive,
    [Parameter(Mandatory=$true)][string]$Artifacts,
    [string]$Services='',
    [ValidateSet('MissingDirection','FewerStrips','MissingSupport','NarrowSlab')][string]$Scenario='MissingDirection')
$ErrorActionPreference='Stop'
if (!$Services) { $Services=Join-Path $PSScriptRoot '..\..\services' }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path $PluginDll).Path
$boot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$request=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'input.json')))
$src=$request['source'].DeepClone()
$rules=[Axisnetextr.FeedbackLimits]::new()
$project=[Axisnetextr.ArchitecturalProject]::new()
function Read-Source {
    $elements=$src['source_elements'].ToObject([Axisnetextr.LayoutInputElement[]])
    $hash=[Axisnetextr.StructuralLayoutWorkflow]::InputFingerprint($elements)
    $src['source_fingerprint']=[Newtonsoft.Json.Linq.JValue]::new([string]$hash)
    $src['input_token']=[Newtonsoft.Json.Linq.JValue]::new('existing-model:'+$hash)
    return [Axisnetextr.LayoutFeedbackSource]::Read($project,$src,$null)
}
if($Scenario -eq 'NarrowSlab') {
    # Synthetic test. The archive only provides the native scalar schema and
    # production table settings. All layout coordinates below are independent.
    $list=$src['source_elements'].ToObject([Axisnetextr.LayoutInputElement[]])
    $sample=$list | Where-Object Kind -eq 'slab' | Select-Object -First 1
    $walls=@($list | Where-Object {$_.Kind -eq 'wall' -and $_.FloorId -eq $sample.FloorId} | Select-Object -First 2)
    $sample.Geometry=[double[]]@(0,0,3550,3600,0,3550,3600,550,3550,0,550,3550,1800,275,3550)
    foreach($index in 0,1){
        $y=550*$index
        $walls[$index].Geometry=[double[]]@(0,$y,-50,3600,$y,-50,1800,$y,0)
    }
    $elements=[Axisnetextr.LayoutInputElement[]]@($walls[0],$walls[1],$sample)
    $id=$sample.Id
    foreach ($member in $elements){
        $fields=[Newtonsoft.Json.Linq.JObject]::Parse($member.Content)
        $scalar=[Newtonsoft.Json.Linq.JObject]::Parse($fields['scalar'].ToString())
        $update=@{ArrangementMemberId='';ArrangementSchemeId='';ArchitecturalSourceIds=''}
        if ($member.Kind -eq 'wall'){
            $update+=@{HasNotch=$false;HasRabbet=$false;HasParapetWall=$false;Thickness=140.0;TopBaseElev=3400.0}
        }else{$update+=@{LayoutSpanDirection='X';Thickness=150.0;Elevation=3550.0}}
        foreach($key in $update.Keys){$scalar[$key]=[Newtonsoft.Json.Linq.JToken]::FromObject($update[$key])}
        $fields['axes']=[Newtonsoft.Json.Linq.JValue]::new('[]')
        $fields['scalar']=[Newtonsoft.Json.Linq.JValue]::new($scalar.ToString([Newtonsoft.Json.Formatting]::None))
        $member.Content=$fields.ToString([Newtonsoft.Json.Formatting]::None)
        $member.Hint='独立几何试验'
    }
    $src['source_elements']=[Newtonsoft.Json.Linq.JArray]::FromObject($elements)
    $src['counts']=[Newtonsoft.Json.Linq.JObject]::Parse('{"walls":2,"slabs":1,"openings":0}')
    $src['junction_height_check_waived']=[Newtonsoft.Json.Linq.JValue]::new($false)
    $src['existing_structure']=[Newtonsoft.Json.Linq.JValue]::CreateNull()
    foreach($key in 'wall_stack_memberships','exterior_wall_ids'){$src[$key]=[Newtonsoft.Json.Linq.JArray]::new()}
    foreach($key in 'wall_construction_overrides','wall_construction_sections','slab_support_snapshots','actual_support_edge_snapshots'){$src[$key]=[Newtonsoft.Json.Linq.JObject]::new()}
    foreach($key in 'support_context_recovery','complete_support_context_recovery'){$src.Remove($key)|Out-Null}
}
$base=Read-Source
if($Scenario -in 'MissingDirection','MissingSupport'){
    # Only modify a detached copy. Find a viable slab by its contact geometry.
    foreach ($e in $src['source_elements']) {
        if ($e['Kind'].ToString() -ne 'slab') {continue}
        $old=$e['Content'].ToString()
        $fields=[Newtonsoft.Json.Linq.JObject]::Parse($old)
        $scalar=[Newtonsoft.Json.Linq.JObject]::Parse($fields['scalar'].ToString())
        $id=$e['Id'].ToString()
        $newDirection=if ($Scenario -eq 'MissingDirection'){''}elseif($scalar['LayoutSpanDirection'].ToString() -eq 'X'){'Y'}else{'X'}
        $scalar['LayoutSpanDirection']=[Newtonsoft.Json.Linq.JValue]::new([string]$newDirection)
        $fields['scalar']=[Newtonsoft.Json.Linq.JValue]::new($scalar.ToString([Newtonsoft.Json.Formatting]::None))
        $e['Content']=[Newtonsoft.Json.Linq.JValue]::new($fields.ToString([Newtonsoft.Json.Formatting]::None))
        $case=Read-Source
        $opt=$case.Analyze($rules).Suggested() | Where-Object {$_.MemberId -eq $id -and $_.Kind -eq 'direction'} | Select-Object -First 1
        if ($opt) {break}
        $e['Content']=[Newtonsoft.Json.Linq.JValue]::new($old)
    }
    if (!$opt) { throw 'Fixture needs a slab with an alternate direction' }
    foreach($key in 'slab_support_snapshots','actual_support_edge_snapshots'){
        if($src[$key]) { $src[$key].Remove($id) | Out-Null }
    }
    $base=Read-Source
}
if($base.Blocked){throw $base.Blocked}
$study=$base.Analyze($rules)
$pick=[Collections.Generic.List[Axisnetextr.LayoutChange]]::new()
if($Scenario -eq 'FewerStrips'){
    foreach($c in $study.Options){ if($c.Kind -eq 'direction' -and !$c.IsRepair){$pick.Add($c);break} }
} else {
    foreach($c in $study.Suggested()){ if($c.MemberId -eq $id -and $c.Kind -eq 'direction'){$pick.Add($c)} }
}
if($pick.Count -ne 1){throw "Expected one eligible choice for $Scenario"}
$choice=$pick[0]
$choice | Format-List Member,MemberId,Before,After,Cause
$before=$src.ToString()
$trial=$base.Trial($study,$pick)
if($src.ToString() -ne $before -or $trial['source_fingerprint'].ToString() -eq $base.Fingerprint){throw 'Original changed or trial not independent'}
$folder=[IO.Path]::GetFullPath((Join-Path $Artifacts ($Scenario+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))))
[IO.Directory]::CreateDirectory($folder) | Out-Null
"Artifacts $folder"
$params=[Newtonsoft.Json.Linq.JObject]::new()
if ($request['engineering_parameters']['table_types']) { $params['table_types']=$request['engineering_parameters']['table_types'].DeepClone() }
$log=[Delegate]::CreateDelegate([Action[string]],[Console].GetMethod('WriteLine',[Type[]]@([string])))
$runner=[Axisnetextr.LayoutAssessment].Assembly.GetType('Axisnetextr.LayoutTrialRunner')
$compare=$runner.GetMethod('Compare',[Reflection.BindingFlags]'NonPublic,Static')
$task=$compare.Invoke($null,([object[]]@((Resolve-Path $Services).Path,$folder,$src,$trial,$params,[Threading.CancellationToken]::None,$log)))
$raw=$task.GetAwaiter().GetResult()
$result=@{}
foreach ($field in 'Summary','Fingerprint'){ $result[$field]=$raw.GetType().GetField($field,[Reflection.BindingFlags]'NonPublic,Instance').GetValue($raw) }
$result.Summary
[IO.File]::WriteAllText((Join-Path $folder 'comparison.txt'),$result.Summary,[Text.UTF8Encoding]::new($true))
if ($result.Fingerprint -ne $trial['source_fingerprint'].ToString()) {throw 'Trial withheld: inspect comparison and native CLI results'}
if ($src.ToString() -ne $before) {throw 'Source changed'}
if ($Scenario -in 'MissingDirection','NarrowSlab' -and $result.Summary -notmatch '未形成整栋试排') {throw 'Expected missing direction to prevent the original layout from being partitioned'}
if ($Scenario -eq 'NarrowSlab'){
    $original=$null
    foreach($file in (Get-ChildItem -Path "$folder\*\result.json")){
        $report=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($file.FullName))
        if($report['result']['status'].ToString() -eq 'candidate_generation_failed'){ $original=$report['result'] }
    }
    if(!$original -or $choice.Direction -ne 'Y'){throw 'Expected a real candidate failure followed by change to Y'}
    $feedback=[Axisnetextr.LayoutFeedbackSource]::Read($project,$src,$original)
    $failure=$feedback.Conflicts|Where-Object Code -eq 'no_compact_geometry_path'|Select-Object -First 1
    if(!$failure -or $failure.ElementId -ne $id -or $feedback.Analyze($rules).Suggested().Count -ne 1){throw 'Actual CLI failure could not be mapped to the slab'}
    'PASS no 550 mm partition path with X span. Y span selected and solved.'
}
"PASS $Scenario - production solver returned the adjusted snapshot fingerprint without changing the original"
