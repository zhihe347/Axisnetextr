param([string]$PluginDll = "$PSScriptRoot\..\bin\x64\Debug\Axisnetextr.dll")
$ErrorActionPreference = 'Stop'
$env:EASYBIM_TEST_PLUGIN_DLL = (Resolve-Path -LiteralPath $PluginDll).Path
$bootstrap = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $bootstrap.Substring(0, $bootstrap.IndexOf('$taskProject='))
[Reflection.Assembly]::LoadFrom((Join-Path $taskSdk 'GuiDB.dll')) | Out-Null

function New-Wall($from, $to, $bottom, $top) {
    $wall = [Axisnetextr.EbWallPanel]::new([GuiDB.DbPt]::new($from, 0, $bottom),
        [GuiDB.DbPt]::new($to, 0, $bottom), $bottom, $top, $false)
    $wall.Thickness = 140
    $wall
}

function New-Slab($from, $to, $side = 1) {
    $slab = [Axisnetextr.EbSlab]::new()
    $slab.IsInitializing = $true
    $slab.Elevation = 3150
    $slab.Thickness = 150
    $slab.ConPts.Add([GuiDB.DbPt]::new($from, 0, 3150))
    $slab.ConPts.Add([GuiDB.DbPt]::new($to, 0, 3150))
    $slab.ConPts.Add([GuiDB.DbPt]::new($to, 1800 * $side, 3150))
    $slab.ConPts.Add([GuiDB.DbPt]::new($from, 1800 * $side, 3150))
    $slab.IsInitializing = $false
    $slab
}

function Invoke-Layout($elements) {
    $viewType = [Axisnetextr.ConnectionModelAccess].GetProperty('ActiveView2D').PropertyType
    $model = [Axisnetextr.ConnectionModelAccess]::new([Activator]::CreateInstance($viewType), [GuiDB.DbElement[]]$elements)
    $engine = [Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($model)
    $engine.ExecuteLayout(190, 200, 190, 200, 6, 20, 50, 20, 20, 150) | Out-Null
    $nodes = $model.Elements | Where-Object LayoutAssemblyId | Group-Object LayoutAssemblyId
    [pscustomobject]@{ Model = $model; Groups = @($nodes) }
}

function Require($condition, $message) {
    if (-not $condition) { throw $message }
}

function Count-OwnedGroups($result, $element) {
    @($result.Groups | Where-Object { $result.Model.NodeBelongsTo($_.Group[0], $element.UniqueId) }).Count
}

$left = New-Wall 0 900 0 3000
$right = New-Wall 910 2400 0 3000
$crossing = New-Slab 800 2400
$r = Invoke-Layout @($left, $right, $crossing)
Require ((Count-OwnedGroups $r $left) -eq 0 -and (Count-OwnedGroups $r $right) -eq 2) 'Short overlap: both groups must move to the longer wall/slab overlap.'
$crossing = New-Slab 0 2400
$r = Invoke-Layout @($left, $right, $crossing)
Require ((Count-OwnedGroups $r $crossing) -eq 4 -and (Count-OwnedGroups $r $left) -eq 2 -and (Count-OwnedGroups $r $right) -eq 2) 'Each wide wall top must have two groups even when one slab supports both walls.'

$lower = New-Wall 0 3600 0 3000
$upper = New-Wall 0 3600 3170 6000
$a = New-Slab 0 1795
$b = New-Slab 1805 3600
$r = Invoke-Layout @($lower, $upper, $a, $b)
Require ($r.Groups.Count -eq 4 -and (Count-OwnedGroups $r $upper) -eq 2) 'The same wall with two slabs must have two through groups and two support-only groups.'
Require ((Count-OwnedGroups $r $a) -eq 2 -and (Count-OwnedGroups $r $b) -eq 2) 'Each slab must own exactly two groups.'
$supportOnly = @($r.Groups | Where-Object { -not $r.Model.NodeBelongsTo($_.Group[0], $upper.UniqueId) })
$facadeOrder = @($r.Groups | Sort-Object { $_.Group[0].ConPts[0].X })
$facadeTypes = @($facadeOrder | ForEach-Object { $_.Name.Split(':')[0] })
Require (($facadeTypes -join ',') -eq 'single_side_interstory,single_side_roof,single_side_roof,single_side_interstory') 'Exterior interstory wall with two slabs must place through joints outside and the support-only covers between them.'
foreach ($group in $supportOnly) {
    Require (@($group.Group | Where-Object { $_ -is [Axisnetextr.EbCoverPlate] }).Count -eq 2) 'Support-only group must have two covers.'
    Require (@($group.Group | Where-Object { $_ -is [Axisnetextr.EbVerticalLPlate] }).Count -eq 1) 'Support-only group must have one lower L plate.'
}

$r = Invoke-Layout @($lower, $a, $b)
$roofX = @($r.Groups | ForEach-Object { $_.Group[0].ConPts[0].X } | Sort-Object)
$targets = @(448.75, 1346.25, 2253.75, 3151.25)
Require ($roofX.Count -eq $targets.Count) 'Two roof slabs on the same wall need two groups each.'
for ($i = 0; $i -lt $targets.Count; $i++) {
    Require ([Math]::Abs($roofX[$i] - $targets[$i]) -lt 0.1) 'An unobstructed roof slab edge must use its own quarter positions.'
}

$whole = New-Slab 0 3600 -1
$r = Invoke-Layout @($lower, $a, $b, $whole)
Require ($r.Groups.Count -eq 4 -and (Count-OwnedGroups $r $whole) -eq 4) 'Each inner-wall station must connect both actual slabs, including a slab with more than two stations.'
foreach ($group in $r.Groups) {
    Require ($group.Name.StartsWith('double_side_roof:') -and @($group.Group | Where-Object { $_ -is [Axisnetextr.EbVerticalLPlate] }).Count -eq 2 -and
        @($group.Group | Where-Object { $_ -is [Axisnetextr.EbSlabPlate] }).Count -eq 1) 'The double-sided roof group needs two lower L plates and one continuous top plate.'
}

$lowerA = New-Wall 0 2600 0 3000
$lowerB = New-Wall 2610 3600 0 3000
$upperA = New-Wall 0 1790 3170 6000
$upperB = New-Wall 1800 3600 3170 6000
$a = New-Slab 0 1195
$b = New-Slab 1205 2395
$c = New-Slab 2405 3600
$r = Invoke-Layout @($lowerA, $lowerB, $upperA, $upperB, $a, $b, $c)
foreach ($panel in @($upperA, $upperB, $a, $b, $c)) {
    Require ((Count-OwnedGroups $r $panel) -ge 2) 'Staggered walls and slabs must each receive at least two groups.'
}
Require ($r.Groups.Count -ge 6) 'Staggered case must also meet the independent floor slab minimum.'
$before = @($r.Groups.Name | Sort-Object)
$engine = [Axisnetextr.Cmd_10_WallSlabJoint+WallSlabEngine]::new($r.Model)
$engine.ExecuteLayout(190, 200, 190, 200, 6, 20, 50, 20, 20, 150, $true, $true) | Out-Null
$after = @($r.Model.Elements | Where-Object LayoutAssemblyId | Group-Object LayoutAssemblyId | Select-Object -ExpandProperty Name | Sort-Object)
Require (@(Compare-Object $before $after).Count -eq 0) 'An unchanged incremental layout must reuse the existing groups.'

$leftLow = New-Wall 0 2300 0 3000
$rightLow = New-Wall 2310 4700 0 3000
$leftUpper = New-Wall 0 2300 3170 6000
$rightUpper = New-Wall 2310 4700 3170 6000
$singleSlab = New-Slab 0 4700
$pierDoor = [Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(3030, 0, 3170), [GuiDB.DbPt]::new(3980, 0, 3170), 3170)
$pierDoor.IsDoor = $true
$pierDoor.OpeningHeight = 2100
$pierDoor.SillHeight = 0
$r = Invoke-Layout @($leftLow, $rightLow, $leftUpper, $rightUpper, $singleSlab, $pierDoor)
Require ($r.Groups.Count -eq 4 -and (Count-OwnedGroups $r $singleSlab) -eq 4 -and
    (Count-OwnedGroups $r $leftUpper) -eq 2 -and (Count-OwnedGroups $r $rightUpper) -eq 2) 'A single slab spanning two interstory walls must carry four through groups.'
$doorNodes = @($r.Groups | Where-Object { $_.Group[0].LayoutUpperWallUid -eq $rightUpper.UniqueId } | ForEach-Object { $_.Group[0].ConPts[0].X } | Sort-Object)
Require ($doorNodes[0] -lt $pierDoor.ConPts[0].X -and $doorNodes[1] -gt $pierDoor.ConPts[1].X) 'The two through groups must use different door piers.'

$shortLow = New-Wall 0 745 0 3000
$shortUpper = New-Wall 0 745 3170 6000
$longLow = New-Wall 755 2400 0 3000
$longUpper = New-Wall 755 2400 3170 6000
$r = Invoke-Layout @($shortLow, $shortUpper, $longLow, $longUpper, (New-Slab 0 2400))
$shortNodes = @($r.Groups | Where-Object { $_.Group[0].LayoutUpperWallUid -eq $shortUpper.UniqueId })
Require ($shortNodes.Count -eq 1 -and [Math]::Abs($shortNodes[0].Group[0].ConPts[0].X - 372.5) -lt 0.1 -and
    (Count-OwnedGroups $r $longUpper) -eq 2) 'A 745 mm wall has one centered through group, and the neighboring wide wall still has two.'

$remoteWall = New-Wall -3000 -1500 0 3000
$upper = New-Wall 0 3600 3170 6000
$slab = New-Slab 0 3600
$r = Invoke-Layout @($upper, $slab)
Require ($r.Groups.Count -eq 2) 'An uninterrupted upper wall without a lower wall must receive two through-bolted slab connections.'

$door = [Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(900, 0, 3170), [GuiDB.DbPt]::new(2700, 0, 3170), 3170)
$door.IsDoor = $true
$door.OpeningHeight = 2100
$door.SillHeight = 0
$r = Invoke-Layout @($remoteWall, $upper, $slab, $door)
Require ($r.Groups.Count -eq 2) 'The door case must receive one connection on each pier.'
$bounds = [Axisnetextr.CompleteNativeDetailGateway].GetMethod('Bounds', [Reflection.BindingFlags]'Static,NonPublic')
$offsets = @()
foreach ($group in $r.Groups) {
    Require ($group.Name.StartsWith('upper_wall_slab_through_bolt:') -and $group.Count -eq 2) 'Unexpected wall-base assembly composition.'
    $top = @($group.Group | Where-Object { $_ -is [Axisnetextr.EbVerticalLPlate] })[0]
    $bottom = @($group.Group | Where-Object { $_ -is [Axisnetextr.EbCoverPlate] })[0]
    $offsets += $top.ConPts[0].X
    Require ($top.ConPts[0].Z -eq 3150 -and $bottom.ConPts[0].Z -eq 3000) 'Plates must be on opposite faces of the same slab.'
    Require ($r.Model.NodeBelongsTo($top, $upper.UniqueId) -and !$r.Model.NodeBelongsTo($bottom, $upper.UniqueId) -and
        $r.Model.NodeBelongsTo($bottom, $slab.UniqueId)) 'The backing plate may only cut the declared slab.'
    $topCuts = $top.GetDrawingCutSolids3D()
    $bottomCuts = $bottom.GetDrawingCutSolids3D()
    $topHoles = @(foreach ($cut in $topCuts | Select-Object -Skip 1) {
        $box = $bounds.Invoke($null, @($cut.PSObject.BaseObject))
        if ($box[5] - $box[2] -gt $top.BoltDiameter + 0.01) {
            '{0:F3}/{1:F3}' -f (($box[0] + $box[3]) / 2), (($box[1] + $box[4]) / 2)
        }
    })
    $bottomHoles = @(foreach ($cut in $bottomCuts | Select-Object -Skip 1) {
        $box = $bounds.Invoke($null, @($cut.PSObject.BaseObject))
        Require ([Math]::Abs($box[2] - 3000) -lt 0.01 -and [Math]::Abs($box[5] - 3150) -lt 0.01) 'The backing plate bolt hole must pass through the slab.'
        '{0:F3}/{1:F3}' -f (($box[0] + $box[3]) / 2), (($box[1] + $box[4]) / 2)
    })
    Require ($topHoles.Count -eq 4 -and $bottomHoles.Count -eq 4 -and @(Compare-Object $topHoles $bottomHoles).Count -eq 0) 'All four slab bolt holes must align between the two plates.'
}
$doorStart = $door.ConPts[0].X
$doorEnd = $door.ConPts[1].X
Require (($offsets | Measure-Object -Minimum).Minimum -lt $doorStart -and ($offsets | Measure-Object -Maximum).Maximum -gt $doorEnd) "Wall-base offsets $offsets must fall on both sides of the modeled door ($doorStart to $doorEnd)."
$assembly = [Axisnetextr.StructuralConnectionAuditAssemblyInput]::new()
$assembly.AssemblyId = 'upper_wall_slab_through_bolt:test'
$assembly.AssemblyType = 'upper_wall_slab_through_bolt'
$assembly.SourceWallUid = $upper.UniqueId
$assembly.SourceLPlateCount = 1
$assembly.SourceCoverPlateCount = 1
$connection = [Axisnetextr.StructuralConnectionAuditConnectionInput]::new()
$connection.AssemblyId = $assembly.AssemblyId
$connection.ConnectionUid = 'upper-wall-slab-test'
$connection.ConnectionType = 'wall_slab_lplate'
$connection.SideAUid = $upper.UniqueId
$connection.SideBUid = $slab.UniqueId
$audit = [Axisnetextr.StructuralConnectionAudit]::Validate([Axisnetextr.StructuralConnectionAuditWallInput[]]@(),
    [Axisnetextr.StructuralConnectionAuditAssemblyInput[]]@($assembly), [Axisnetextr.StructuralConnectionAuditConnectionInput[]]@($connection))
Require ($audit.Passed) 'A through-bolted wall-base group must audit as one wall-to-slab spring, without a separate backing-plate spring.'
Write-Output 'PASS: slab support layout, and upper-wall/slab through bolts for solid walls and door piers.'
