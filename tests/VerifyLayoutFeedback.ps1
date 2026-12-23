param([string]$PluginDll = "$PSScriptRoot\..\bin\x64\Debug\Axisnetextr.dll",
      [string]$Archive = "",[string]$Artifacts = "", [switch]$Render)
$ErrorActionPreference = 'Stop'
$env:EASYBIM_TEST_PLUGIN_DLL = (Resolve-Path -LiteralPath $PluginDll).Path
$boot = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskOut='))
function Assert-Condition([bool]$met,[string]$message) {
    if (!$met) { throw $message }
    Write-Output "PASS $message"
}
function Get-TestScheme { [Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($taskScheme),[Axisnetextr.ArrangementScheme]) }
function Get-Study($scheme,$rules) {
    [Axisnetextr.ArrangementFeedback]::Analyze($taskProject,$scheme,$rules,$null,$null,$false)
}
$limits = [Axisnetextr.FeedbackLimits]::new()
$r = Get-TestScheme
$r.Members[0].Thickness=100
$r.Members[1].Thickness=100
$r.Members[4].Direction='X'
$r.Members[4].RequiredBearing=85
$r.Members[4].BearingReviewed=$false
$r.Members[4].LoadsReviewed=$true
[Axisnetextr.ArrangementEngine]::RefreshAutomaticDirections($taskProject,$r) | Out-Null
Assert-Condition ($r.Members[4].Direction -eq 'Y' -and !$r.Members[4].LoadsReviewed) 'Known bearing shortfall outranks shorter span and clears load review'
$r.Members[4].BearingReviewed=$true
$r.Members[4].RequiredBearing=40
[Axisnetextr.ArrangementEngine]::RefreshAutomaticDirections($taskProject,$r) | Out-Null
Assert-Condition ($r.Members[4].Direction -eq 'Y') 'Retain the reviewed supported direction'
$alt = Get-TestScheme
$alt.Members[0].Thickness=100
$alt.Members[1].Thickness=100
$alt.Members[4].Direction='Y'
$alt.Members[4].RequiredBearing=85
$alt.Members[4].BearingReviewed=$false
[Axisnetextr.ArrangementEngine]::RefreshAutomaticDirections($taskProject,$alt) | Out-Null
Assert-Condition ($alt.Members[4].Direction -eq 'Y') 'A shorter alternative with insufficient contact cannot replace the supported span'
$alt.Members[4].Direction=$null
[Axisnetextr.ArrangementEngine]::RefreshAutomaticDirections($taskProject,$alt) | Out-Null
Assert-Condition ($alt.Members[4].Direction -eq 'Y') 'When span is unspecified compare widths on both axes'
$s = Get-TestScheme
$base = [Axisnetextr.ArrangementEngine]::Stamp($s)
$a = Get-Study $s $limits
Assert-Condition ($a.Suggested().Count -eq 0) 'No automatic change on a feasible scheme'
$s.Members[0].Included = $false
$stamp = [Axisnetextr.ArrangementEngine]::Stamp($s)
$b = Get-Study $s $limits
$pick = $b.Suggested()
Assert-Condition ($pick.Count -eq 1 -and $pick[0].Kind -eq 'direction' -and $pick[0].Direction -eq 'Y') 'Missing support selects the complete alternate direction'
$study = $b
$next = $b.CreateScheme($taskProject,$s,$pick)
Assert-Condition (($next.Id -ne $s.Id) -and !$next.ConfirmedStamp -and $next.Members[4].DirectionLocked -and !$next.Members[4].Reviewed -and !$next.Members[4].BearingReviewed -and !$next.Members[4].LoadsReviewed) 'Choice creates a new unconfirmed scheme and clears affected reviews'
Assert-Condition (($stamp -eq [Axisnetextr.ArrangementEngine]::Stamp($s)) -and ($base -eq [Axisnetextr.ArrangementEngine]::Stamp($taskScheme))) 'Source scheme remains unchanged'
$recover = $b.Options | Where-Object Kind -eq 'restore' | Select-Object -First 1
Assert-Condition ($recover.SecondId -eq $s.Members[0].Id) 'Only the excluded support is proposed for reinstatement'
$old = $s.Members[4].Thickness
$s.Members[4].Thickness = 130
$stale = $false
try { $b.CreateScheme($taskProject,$s,$pick) | Out-Null } catch { $stale = $true }
Assert-Condition $stale 'Stale scheme rejected'
$s.Members[4].Thickness = $old
foreach($lock in 'Locked','DirectionLocked','BearingReviewed','CantileverRootEdge') {
    $copy = Get-TestScheme
    $copy.Members[0].Included = $false
    $copy.Members[4].$lock = if($lock -eq 'CantileverRootEdge'){'XMin'}else{$true}
    Assert-Condition ((Get-Study $copy $limits).Suggested().Count -eq 0) "Preserve $lock"
}
$copy = Get-TestScheme
$copy.Members[0].Included = $false
$copy.Members[4].RequiredBearing = 96
$adjust = Get-Study $copy $limits
Assert-Condition (@($adjust.Options | Where-Object Kind -eq direction).Count -eq 0) 'Installation gap deducted before net support comparison'
$copy = Get-TestScheme
$copy.Floors[0].OffsetX = 10000
$copy.Floors[0].OffsetY = 350
$interior = (Get-TestScheme).Members[0]
$interior.Id = 'middle'
$interior.Coordinates = '2000,0;2000,6000'
$copy.Members.Add($interior)
$limits.MaximumSpan = 3000
$c = Get-Study $copy $limits
$change = $c.Suggested()
Assert-Condition ($change.Count -eq 1 -and $change[0].Kind -eq 'split') 'Existing support at translated floor coordinates enables a split'
$divided = $c.CreateScheme($taskProject,$copy,$change)
Assert-Condition ($divided.Members.Count -eq $copy.Members.Count + 1 -and $divided.Members[4].Coordinates.Contains('2000')) 'Split is in local coordinates and conserves slab area'
$interior.Coordinates = '2000,0;2000,3500'
Assert-Condition ((Get-Study $copy $limits).Suggested().Count -eq 0) 'Partial inner support cannot create a new span'
$multi = Get-TestScheme
$multi.Floors[0].OffsetX = 7425.25
$multi.Floors[0].OffsetY = -812.5
$multi.Members[4].LoadsReviewed=$true
$multi.Members[4].RequiredBearing=85
foreach ($at in 1150,1300,2700,2850) {
    $wall=(Get-TestScheme).Members[0]
    $wall.Id='supportAt'+$at
    $wall.Coordinates="$at,0;$at,6000"
    $multi.Members.Add($wall)
}
$limits.MaximumSpan=1550
$plan=Get-Study $multi $limits
$choice=$plan.Suggested()
Assert-Condition ($choice.Count -eq 1 -and $choice[0].Kind -eq 'split' -and $choice[0].After.Contains('3 跨')) 'Multiple support axes allow a three-span solution'
$draft=$plan.CreateScheme($taskProject,$multi,$choice)
$zones=@($draft.Members | Where-Object {$_.Kind -eq 'slab' -and $_.FloorId -eq 'floor1'})
$lengths=@($zones | ForEach-Object { $p=[Axisnetextr.ArchitecturalWorkflow]::Points($_.Coordinates); $p[2]-$p[0] })
Assert-Condition (($lengths -join ',') -eq '1300,1400,1300' -and $multi.Members.Count+2 -eq $draft.Members.Count) 'Minimize change count then longest span using local offsets and no extra wall'
Assert-Condition (@($zones|Where-Object {$_.Reviewed -or $_.BearingReviewed -or $_.LoadsReviewed -or !$_.DirectionLocked -or $_.Direction -ne 'X'}).Count -eq 0) 'Clear prior reviews for all split regions'
$multiPlan=$plan
$multi.Members[11].Thickness=100
$multi.Members[10].Coordinates='1150,0;1150,2400'
Assert-Condition ((Get-Study $multi $limits).Suggested().Count -eq 0) 'No path across a partial wall and an undersized bearing'
$limits.MaximumSpan = $null
$copy = Get-TestScheme
$part = (Get-TestScheme).Members[0]
$part.Id = 'short'
$part.Coordinates = '0,5500;0,6000'
$copy.Members[0].Coordinates = '0,0;0,5500'
$copy.Members.Add($part)
$merge = Get-Study $copy $limits
Assert-Condition ($merge.Suggested()[0].Kind -eq 'merge' -and $merge.CreateScheme($taskProject,$copy,$merge.Suggested()).Members.Count -eq $taskScheme.Members.Count) 'Compatible short wall joins without changing footprint'
$part.LevelOffset=10
Assert-Condition (@((Get-Study $copy $limits).Options | Where-Object Kind -eq 'merge').Count -eq 0) 'Wall elevation offsets must agree'
$part.LevelOffset=0
$part.Material = 'C35'
Assert-Condition ((Get-Study $copy $limits).Suggested().Count -eq 0) 'Different material prevents merge'
$part.Material = 'C30'
$part.Coordinates = '0,5500.5;0,6000'
$gap = Get-Study $copy $limits
Assert-Condition (@($gap.Options | Where-Object Kind -eq merge).Count -eq 0) 'No automatic gap filling'
Assert-Condition ($gap.Suggested().Count -eq 1 -and $gap.Suggested()[0].Kind -eq 'direction') 'A span change can avoid the unsupported edge without filling it'

$problem = [Newtonsoft.Json.Linq.JObject]::Parse('{"source_fingerprint":"a","status":"engineering_inputs_pending","preparation":{"issues":[{"reason":"no_compact_geometry_path","element_id":"w1","source_ids":["w1"],"continuous_opening_conflicts":[{"minimum_host_panel_width_mm":3250,"maximum_panel_width_mm":3000}]}]}}')
$reasons = [Axisnetextr.PartitionDiagnostics]::Read($problem,'a')
Assert-Condition ($reasons.Count -eq 1 -and $reasons[0].Geometry -and $reasons[0].Detail.Contains('3250')) 'Nested wall conflict takes precedence and is deduplicated'
Assert-Condition ([Axisnetextr.PartitionDiagnostics]::Read($problem,'b').Count -eq 0) 'Report for another model is ignored'
$nested = [Newtonsoft.Json.Linq.JObject]::Parse('{"result":{"source_fingerprint":"stale","preparation":{"issues":[{"reason":"no_compact_geometry_path","element_id":"w"}]},"first_partition_preview":{"pending_preliminary_modules":["laps"]}}}')
Assert-Condition ([Axisnetextr.PartitionDiagnostics]::Read($nested,'now').Count -eq 0) 'Unrelated nested results cannot supply issues or relaxations'
$pending=[Newtonsoft.Json.Linq.JObject]::Parse('{"construction_pending":[{"reason":"wall_construction_requires_review","element_id":"wall1","message":"LapWidth"}],"pending_preliminary_modules":["production","interfloor"]}')
$review=[Axisnetextr.PartitionDiagnostics]::Read($pending,'now')
Assert-Condition ($review.Count -eq 3 -and $review[0].ElementId -eq 'wall1' -and $review[0].Detail -eq '搭接宽度' -and @($review | Where-Object Geometry).Count -eq 0) 'Pending construction and production inputs remain review items'
$stopped = [Newtonsoft.Json.Linq.JObject]::Parse('{"status":"search_incomplete"}')
Assert-Condition (![Axisnetextr.PartitionDiagnostics]::Read($stopped,'a')[0].Geometry) 'Search interruption is not infeasibility'
if($Archive) {
    $inputData = [Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'input.json')))
    $record = [Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'result.json')))
    $origin = $inputData['source']
    $snapshot = $origin.ToString()
    $live = [Axisnetextr.LayoutFeedbackSource]::Read([Axisnetextr.ArchitecturalProject]::new(),$origin,$record['result'])
    $diagnosis = $live.Analyze($limits)
    Assert-Condition ($live.Live -and $live.Scheme.Members.Count -eq ([int]$origin['counts']['walls']+[int]$origin['counts']['slabs'])) 'Reconstruct all slab and wall regions from a detached native snapshot'
    "Diagnostics: $($live.Conflicts.Count) / Options: $($diagnosis.Options.Count) / Suggested: $($diagnosis.Suggested().Count)"
    $unfiltered = [Axisnetextr.LayoutFeedbackSource]::Read([Axisnetextr.ArchitecturalProject]::new(),$origin,$null)
    $studyLive = $unfiltered.Analyze($limits)
    $trialPick = [Collections.Generic.List[Axisnetextr.LayoutChange]]::new()
    foreach ($item in $studyLive.Options) {if ($item.Kind -eq 'direction') { $trialPick.Add($item);break }}
    if($trialPick.Count) {
        $trial = $unfiltered.Trial($studyLive,$trialPick)
        $id = $trialPick[0].MemberId
        Assert-Condition ($origin.ToString() -eq $snapshot -and $trial['source_fingerprint'].ToString() -ne $live.Fingerprint) 'Trial input fingerprint changed independently of the original model'
        Assert-Condition ($trial['slab_support_snapshots'][$id]['span_direction'].ToString() -eq $trialPick[0].Direction -and $trial['actual_support_edge_snapshots'][$id]['edges'].Count -eq 4 -and !$trial['actual_support_edge_snapshots'][$id]['bearing_reviewed'].Value) 'Regenerate both support snapshots as unreviewed'
        # Predict a native row from the real SDK scalar serializer, then compare
        # it with the properties read back from an isolated EbSlab instance.
        $native=$origin.DeepClone()
        $rows=$native['source_elements'].ToObject([Axisnetextr.LayoutInputElement[]])
        $target=$rows|Where-Object Id -eq $id|Select-Object -First 1
        $fields=[Newtonsoft.Json.Linq.JObject]::Parse($target.Content)
        $oldScalar=[Newtonsoft.Json.Linq.JObject]::Parse($fields['scalar'].ToString())
        $slab=[Axisnetextr.EbSlab]::new()
        $slab.IsInitializing=$true
        $slab.LayoutSpanDirection=$oldScalar['LayoutSpanDirection'].ToString()
        $slab.Thickness=[double]$oldScalar['Thickness'].Value
        $slab.Elevation=[double]$oldScalar['Elevation'].Value
        $slab.BotRebarSpacingX=157.25
        $serializer=$slab.GetType().Assembly.GetType('Axisnetextr.StructuralLayoutHost').GetMethod('ScalarContent',[Reflection.BindingFlags]'NonPublic,Static')
        $fields['scalar']=[Newtonsoft.Json.Linq.JValue]::new([string]$serializer.Invoke($null,@($slab)))
        $target.Content=$fields.ToString([Newtonsoft.Json.Formatting]::None)
        $native['source_elements']=[Newtonsoft.Json.Linq.JArray]::FromObject($rows)
        $native['source_fingerprint']=[Newtonsoft.Json.Linq.JValue]::new([Axisnetextr.StructuralLayoutWorkflow]::InputFingerprint($rows))
        $actual=[Axisnetextr.LayoutFeedbackSource]::Read([Axisnetextr.ArchitecturalProject]::new(),$native,$null)
        $real=$actual.Analyze($limits)
        $match=$real.Options|Where-Object {$_.MemberId -eq $id -and $_.Kind -eq 'direction' -and $_.Direction -eq $trialPick[0].Direction}|Select-Object -First 1
        if(!$match){throw 'Native slab must remain eligible for the direction trial'}
        $predicted=$actual.Trial($real,[Axisnetextr.LayoutChange[]]@($match))
        $slab.LayoutSpanDirection=$match.Direction
        $slab.SlicingReviewStatus='跨向调整，支承待核'
        $fields['scalar']=[Newtonsoft.Json.Linq.JValue]::new([string]$serializer.Invoke($null,@($slab)))
        $target.Content=$fields.ToString([Newtonsoft.Json.Formatting]::None)
        $expected=[Axisnetextr.StructuralLayoutWorkflow]::InputFingerprint($rows)
        Assert-Condition ($expected -eq $predicted['source_fingerprint'].ToString()) 'Native EbSlab readback matches the predicted fingerprint and preserves decimal attributes'
        if ($Artifacts) {
            [IO.Directory]::CreateDirectory($Artifacts) | Out-Null
            [IO.File]::WriteAllText((Join-Path $Artifacts 'trial.json'),$trial.ToString(),[Text.UTF8Encoding]::new($false))
        }
    }
}
if ($Render) {
    if (!$Artifacts) { throw 'Output directory required' }
    [IO.Directory]::CreateDirectory($Artifacts) | Out-Null
    function Save-LayoutView($Window,$Name,[double]$W,[double]$H) {
        $panel=$Window.Content
        $panel.Measure([Windows.Size]::new($W,$H))
        $panel.Arrange([Windows.Rect]::new(0,0,$W,$H))
        $panel.UpdateLayout()
        $image=[Windows.Media.Imaging.RenderTargetBitmap]::new($W,$H,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $paper=[Windows.Media.DrawingVisual]::new()
        $dc=$paper.RenderOpen()
        $dc.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$W,$H))
        $dc.Close()
        $image.Render($paper)
        $image.Render($panel)
        $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
        $file=[IO.File]::Create((Join-Path $Artifacts "$Name.png"))
        try { $encoder.Save($file) } finally { $file.Dispose() }
    }
    $chainWindow=[Axisnetextr.LayoutFeedbackWindow]::new($multiPlan)
    Save-LayoutView $chainWindow 'feedback-multiple' 1160 720
    $chainWindow.Close()
    $window = [Axisnetextr.LayoutFeedbackWindow]::new($study)
    Save-LayoutView $window 'feedback' 1160 720
    Save-LayoutView $window 'feedback-small' 880 560
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    $working = $window.GetType().GetField('rows',$flags).GetValue($window)
    $working[1].Chosen = $true
    Assert-Condition ($window.Selected.Count -eq 1 -and $window.Selected[0].Kind -eq 'restore') 'Mutually exclusive edits replace each other'
    $window.Close()
    if ($diagnosis) {
        $window = [Axisnetextr.LayoutFeedbackWindow]::new($diagnosis)
        Save-LayoutView $window 'feedback-snapshot' 1100 680
        $window.Close()
    }
}
