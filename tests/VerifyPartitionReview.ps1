# Offline STA regression for target-mode feedback. Reference geometry is not changed.
param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,
    [Parameter(Mandatory=$true)][string]$Archive,
    [Parameter(Mandatory=$true)][string]$Artifacts,
    [string]$Services="")
$ErrorActionPreference='Stop'
trap { Write-Output $_.ScriptStackTrace; throw $_ }
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
[IO.Directory]::CreateDirectory($Artifacts)|Out-Null
if(!$Services){$Services=Join-Path $PSScriptRoot '..\..\services'}
$serviceRoot=(Resolve-Path -LiteralPath $Services).Path
$boot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
function Save-View($w,[string]$name,[int]$width=1160,[int]$height=690) {
    $root=$w.Content
    $root.Measure([Windows.Size]::new($width,$height))
    $root.Arrange([Windows.Rect]::new(0,0,$width,$height))
    $root.UpdateLayout()
    $img=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $paper=[Windows.Media.DrawingVisual]::new()
    $dc=$paper.RenderOpen()
    $dc.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$width,$height))
    $dc.Close()
    $img.Render($paper)
    $img.Render($root)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($img))
    $file=[IO.File]::Create((Join-Path $Artifacts "$name.png"))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$dispatch=[System.Windows.Threading.Dispatcher]::CurrentDispatcher
$context=[System.Windows.Threading.DispatcherSynchronizationContext]::new($dispatch)
[Threading.SynchronizationContext]::SetSynchronizationContext($context)
function Read-ReviewTask([Threading.Tasks.Task]$task){
    $frame=[System.Windows.Threading.DispatcherFrame]::new()
    $timer=[System.Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[TimeSpan]::FromMilliseconds(20)
    $timer.Add_Tick({ if($task.IsCompleted){$frame.Continue=$false} })
    $timer.Start()
    try{[System.Windows.Threading.Dispatcher]::PushFrame($frame)} finally{$timer.Stop()}
    return $task.GetAwaiter().GetResult()
}
$rt=[Axisnetextr.LayoutAssessment].Assembly.GetType('Axisnetextr.PlugIn_SlicingPanel+LayoutRunReview')
$ctor=$rt.GetConstructors($flags)[0]

$static=[Reflection.BindingFlags]'NonPublic,Static'
$check=[Axisnetextr.ArrangementFeedback].GetMethod('CheckSpan',$static)
$verify=[Action]{ $script:checks++; if ($script:changed){throw 'The original input changed'} }
$request=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'input.json')))
function New-ReviewFixture([double]$width,[double]$span,[int]$side=0){
    $src=$request['source'].DeepClone()
    $beyond=if($span -eq 550){0}else{1400}
    # Synthetic test. The archive only provides the native scalar schema and
    # production table settings. All layout coordinates below are independent.
    $list=$src['source_elements'].ToObject([Axisnetextr.LayoutInputElement[]])
    $sample=$list | Where-Object Kind -eq 'slab' | Select-Object -First 1
    $walls=@($list | Where-Object {$_.Kind -eq 'wall' -and $_.FloorId -eq $sample.FloorId} | Select-Object -First 2)
    $sample.Geometry=[double[]]@(0,0,3550,$width,0,3550,$width,$span,3550,0,$span,3550,($width/2),($span/2),3550)
    foreach($index in 0,1){
        $y=$span*$index
        $walls[$index].Geometry=[double[]]@((-$beyond),$y,-50,($width+$beyond),$y,-50,($width/2),$y,0)
    }
    $elements=[Axisnetextr.LayoutInputElement[]]@($walls[0],$walls[1],$sample)
    for($i=0;$i -lt $side;$i++){
        $extra=[Newtonsoft.Json.Linq.JObject]::FromObject($walls[0]).ToObject([Axisnetextr.LayoutInputElement])
        $extra.Id="side-test-$i"
        $x=$width*$i
        $extra.Geometry=[double[]]@($x,0,-50,$x,$span,-50,$x,($span/2),0)
        $elements+=$extra
    }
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
    $src["counts"]["walls"]=[Newtonsoft.Json.Linq.JValue]::new([long](2+$side))
    foreach($key in 'wall_stack_memberships','exterior_wall_ids'){$src[$key]=[Newtonsoft.Json.Linq.JArray]::new()}
    foreach($key in 'wall_construction_overrides','wall_construction_sections','slab_support_snapshots','actual_support_edge_snapshots'){$src[$key]=[Newtonsoft.Json.Linq.JObject]::new()}
    foreach($key in 'support_context_recovery','complete_support_context_recovery'){$src.Remove($key)|Out-Null}
    $hash=[Axisnetextr.StructuralLayoutWorkflow]::InputFingerprint([Axisnetextr.LayoutInputElement[]]$elements)
    $src['source_fingerprint']=[Newtonsoft.Json.Linq.JValue]::new([string]$hash)
    $src['input_token']=[Newtonsoft.Json.Linq.JValue]::new('existing-model:'+$hash)
    return [Axisnetextr.LayoutFeedbackSource]::Read([Axisnetextr.ArchitecturalProject]::new(),$src,$null)
}
function Read-Property($obj,[string]$key){return ,$obj.GetType().GetProperty($key,$flags).GetValue($obj)}
function Read-Field($obj,[string]$key){return ,$obj.GetType().GetField($key,$flags).GetValue($obj)}
function New-ReviewLimits([bool]$weighted){
    $rules=[Axisnetextr.FeedbackLimits]::new()
    $rules.GetType().GetField('WeightedSlabs',$flags).SetValue($rules,$weighted)
    if($weighted){$rules.GetType().GetField('OperationLabel',$flags).SetValue($rules,'三目标加权 40% / 20% / 40%')}
    return $rules
}
function Confirm-Failed([ScriptBlock]$action,[string]$pattern){
    $errorText=''
    try{& $action}catch{ $errorText=$_.Exception.ToString() }
    if($errorText -notmatch $pattern){throw "Expected $pattern, got $errorText"}
}
function New-ReviewRun($source,[string]$mode,[bool]$skip,[string]$dest){
    $profile=$source['project_conditions'].ToObject([Axisnetextr.SlicingCostProfile])
    return $ctor.Invoke([object[]]@($serviceRoot.ToString(),$dest.ToString(),$source,$null,$profile,$mode,$skip,$true,$dispatch,$verify))
}
function Invoke-Review($review,$trial,$token=[Threading.CancellationToken]::None){
    $task=$rt.GetMethod('Review',$flags).Invoke($review,[object[]]@($trial,$token,$null))
    return Read-ReviewTask $task
}
function Test-ReviewedRows($review,$trial,[string]$label){
    $source=Read-Property $review 'Source'
    $report=Read-Property $review 'Report'
    $construct=[Axisnetextr.ConstraintModelApplication].GetMethod('RebuildDetachedSource',$static)
    $originals=[Collections.Generic.Dictionary[string,GuiDB.DbElement]]::new()
    foreach($item in $source['source_elements']){
        $element=$construct.Invoke($null,[object[]](,$item))
        $originals.Add($element.UniqueId,$element)
    }
    $panel=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
    $loader=$panel.GetType().GetMethod('LoadReviewedRows',$flags)
    $loader.Invoke($panel,[object[]]@($review,$originals))
    $rows=Read-Field $panel '_pendingSchemes'
    if($rows.Count -lt 1 -or $rows[0].Slabs -ne 1 -or !$rows[0].Apply){throw "${label} missing reviewed rows"}
    if(![object]::ReferenceEquals($report,(Read-Field $panel '_integerRunReport'))){throw 'Used a different report after changing direction'}
    if((Read-Field $review 'Operation') -eq 'weighted_partition'){
        if ($rows.Count -ne $report['result']['partition_previews'].Count){throw 'Variant loss on publish'}
        $note=(Read-Field $panel '_integerAssessmentSummary').Text
        $waived=$source['junction_height_check_waived'].ToObject([bool])
        if($note.Contains('未检查节点高差') -ne $waived){throw "Wrong height check scope: $note"}
        $grid=$panel.FindName('gridCostSchemes')
        if($grid.Columns[7].Visibility -ne 'Visible' -or $grid.Columns[8].Visibility -ne 'Visible' -or
            $rows[0].PanelTypeCounts -eq '—' -or $rows[0].WallSeamMetres -eq '—'){throw 'Missing review metrics'}
        Save-View $panel "reviewed-$label" 1280 745
    }
    $panel.Close()
}

$script:changed=$false
$script:checks=0
$rows=@()
foreach($width in 600,605,609,610,3000,3005,3010,3011,3600){
    foreach($side in 0,1,2){
        $model=New-ReviewFixture $width 2400 $side
        $slab=($model.Scheme.Members|Where-Object Kind -eq 'slab'|Select-Object -First 1).PSObject.BaseObject
        $pre=$check.Invoke($null,[object[]]@($model.Project,$model.Scheme,$slab,'Y',(New-ReviewLimits $false)))
        $n=if($width -gt 3000){2}else{1}
        $average=($width-($n-1)*10-$side*5)/$n
        if((Read-Field $pre 'Problem') -or (Read-Field $pre 'Strips') -ne $n -or
            !(Read-Field $pre 'Description').Contains('平均实宽 '+$average.ToString('0.##')+' mm')){
            throw "Incorrect width $width, $side backed sides, got $(Read-Field $pre 'Description')"
        }
    }
}
foreach($span in 8999,9000,9001,9600){
    $live=New-ReviewFixture 1400 $span
    $slab=($live.Scheme.Members|Where-Object Kind -eq 'slab'|Select-Object -First 1).PSObject.BaseObject
    $limits=New-ReviewLimits $true
    $limits.MaximumSpan=12000
    $pre=$check.Invoke($null,[object[]]@($live.Project,$live.Scheme,$slab,'Y',$limits))
    $why=Read-Field $pre 'Problem'
    if(($span -gt 9000) -ne ($why -like '*限跨*')){throw "Incorrect span limit $span [$why]"}
}
$tableLimits=New-ReviewLimits $true
$tmethod=$tableLimits.GetType().GetMethod('SetProductionTables',$flags)
$tables=[Newtonsoft.Json.Linq.JArray]::Parse('[{"category":"slab","length_mm":9000,"width_mm":6000,"left_mm":100,"right_mm":100,"front_mm":100,"back_mm":100}]')
$tmethod.Invoke($tableLimits,[object[]](,$tables))
foreach($span in 8800,8999,9000,9001){
    $live=New-ReviewFixture 1400 $span
    $slab=($live.Scheme.Members|Where-Object Kind -eq 'slab'|Select-Object -First 1).PSObject.BaseObject
    $pre=$check.Invoke($null,[object[]]@($live.Project,$live.Scheme,$slab,'Y',$tableLimits))
    $why=Read-Field $pre 'Problem'
    if(($span -eq 8800 -and $why) -or ($span -gt 8800 -and $span -le 9000 -and $why -notlike '*模台*8800*') -or
       ($span -gt 9000 -and $why -notlike '*限跨*')){throw "Production screen: $span $why"}
}
$tables=[Newtonsoft.Json.Linq.JArray]::Parse('[{"category":"slab","length_mm":1400,"width_mm":5500,"left_mm":100,"right_mm":100,"front_mm":100,"back_mm":100}]')
$tmethod.Invoke($tableLimits,[object[]](,$tables))
$live=New-ReviewFixture 2400 3600
$slab=($live.Scheme.Members|Where-Object Kind -eq 'slab'|Select-Object -First 1).PSObject.BaseObject
$pre=$check.Invoke($null,[object[]]@($live.Project,$live.Scheme,$slab,'Y',$tableLimits))
if((Read-Field $pre 'Problem') -or (Read-Field $pre 'Strips') -ne 2){throw 'Rotated narrow table should admit two pieces'}
$tables[0].Remove('left_mm')|Out-Null
$tmethod.Invoke($tableLimits,[object[]](,$tables))
$pre=$check.Invoke($null,[object[]]@($live.Project,$live.Scheme,$slab,'Y',$tableLimits))
if(!(Read-Property $tableLimits 'TablesPending') -or (Read-Field $pre 'Problem')){throw 'Unknown table dimensions treated as a conflict'}
'PASS nominal widths, continuous backing and solver span limits'
foreach($span in 550,2400,3600){
    $widths=if($span -eq 550){@(610,899,900,901,1400)}else{@(899,900,901)}
    foreach($width in $widths){
        $label="w$width-s$span"
        $live=New-ReviewFixture $width $span
        $src=Read-Field $live 'Snapshot'
        $initial=$src.ToString()
        $geometric=$live.Analyze((New-ReviewLimits $false))
        $weighted=$live.Analyze((New-ReviewLimits $true))
        $pick=[Collections.Generic.List[Axisnetextr.LayoutChange]]::new()
        foreach($item in $geometric.Options){if($item.Kind -eq 'direction' -and $item.Direction -eq 'Y'){$pick.Add($item);break}}
        if($pick.Count -ne 1){throw "Missing geometry-only alternative $label"}
        $trial=$live.Trial($geometric,$pick)
        $offered=@($weighted.Options|Where-Object {$_.Kind -eq 'direction' -and $_.Direction -eq 'Y'})
        if(($width -ge 900) -ne ($offered.Count -eq 1)){throw "Incorrect target screening $label"}
        $dest=[IO.Path]::GetFullPath((Join-Path $Artifacts $label))
        $skip=($width -ne 1400)
        $review=New-ReviewRun $src 'weighted_partition' $skip $dest
        $clock=[Diagnostics.Stopwatch]::StartNew()
        # Intentionally inject the geometry choice even when the weighted list hid it.
        $result=Invoke-Review $review $trial
        $clock.Stop()
        $approved=Read-Field $result 'Fingerprint'
        $summary=Read-Field $result 'Summary'
        $report=Read-Property $review 'Report'
        $status=$report['result']['status'].ToString()
        $window=[Axisnetextr.LayoutFeedbackWindow]::new($weighted)
        $windowType=$window.GetType()
        foreach($r in (Read-Field $window 'rows')){$r.Chosen=($r.Item.Kind -eq 'direction' -and $r.Item.Direction -eq 'Y')}
        if((Read-Field $window 'accept').IsEnabled){throw 'Unvalidated choice enabled'}
        if($width -ge 900){
            if(!$approved -or $approved -ne $trial['source_fingerprint'].ToString() -or $status -ne 'fixed_weight_available'){throw "$label $summary $status"}
            if($summary.Contains('未检查节点高差') -ne $skip){throw "$label incorrect height check note"}
            $current=$live.Trial($weighted,$window.Selected)
            $permit=$rt.GetMethod('RequireReviewed',$flags)
            $permit.Invoke($review,[object[]]@($approved,$current))
            $windowType.GetMethod('ShowResult',$flags).Invoke($window,[object[]]@($result))
            if(!(Read-Field $window 'accept').IsEnabled){throw 'Reviewed choice cannot be selected'}
            foreach($key in 'source_elements','actual_support_edge_snapshots','slab_support_snapshots','project_conditions'){
                $stale=$current.DeepClone()
                $stale[$key]=[Newtonsoft.Json.Linq.JObject]::new()
                Confirm-Failed {$permit.Invoke($review,[object[]]@($approved,$stale))} '重新计算'
            }
            $script:changed=$true
            Confirm-Failed {$permit.Invoke($review,[object[]]@($approved,$current))} 'original input changed'
            $script:changed=$false
            if($width -eq 900 -and $span -eq 3600 -or $width -eq 1400){
                Save-View $window "target-$label" 1160 730
                Save-View $window "target-compact-$label" 880 590
                Test-ReviewedRows $review $current $label
            }
            $tb=Read-Field $window 'spanLimit'
            $tb.Text='4200'
            $windowType.GetMethod('RefreshStudy',$flags).Invoke($window,@())
            if($window.Selected.Count -ne 1 -or (Read-Field $window 'accept').IsEnabled){throw 'Settings revision must keep a valid choice but clear consent'}
            if($width -eq 1400){
                $again=Invoke-Review $review $current
                if((Read-Property $review 'BaselineRuns') -ne 1 -or !(Read-Field $again 'Fingerprint')){throw 'Original preview not reused correctly'}
                $cts=[Threading.CancellationTokenSource]::new()
                $cts.Cancel()
                Confirm-Failed {Invoke-Review $review $current $cts.Token} 'Canceled|cancel|取消'
                if(Read-Property $review 'Approved'){throw 'Cancelled run retained authorization'}
                $cts.Dispose()
            }
        }else{
            if($approved -or $status -ne 'weight_grid_candidate_paths_unavailable' -or !$summary.Contains('楼板') -or !$summary.Contains('900 mm')){throw "$label incorrectly allowed or no dimension: $summary"}
            if($span -eq 550 -and $width -eq 899){
                Save-View $window "target-$label" 1160 730
                $quick=New-ReviewRun $src 'first_partition' $false (Join-Path $dest 'geometry')
                $geometricResult=Invoke-Review $quick $trial
                if(!(Read-Field $geometricResult 'Fingerprint')){throw '900 mm threshold leaked into geometry'}
                $quickReport=Read-Property $quick 'Report'
                if($quickReport['result']['operation'].ToString() -ne 'first_partition'){throw 'Geometry switched to pricing'}
                Test-ReviewedRows $quick $trial 'first'
            }
        }
        $window.Close()
        if($src.ToString() -ne $initial){throw "Original changed $label"}
        $rows+=[ordered]@{name=$label;offered=$offered.Count;operation='weighted_partition';status=$status;seconds=[Math]::Round($clock.Elapsed.TotalSeconds,3);approved=$approved;summary=$summary}
        $rows|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $Artifacts 'review-results.json') -Encoding utf8
        "PASS $label $status"
    }
}
if($rows.Count -ne 11 -or @($rows|Where-Object approved).Count -ne 7){throw 'Unexpected decision count'}
'PASS active mode, identity, settings, publication, cancellation and baseline reuse'
