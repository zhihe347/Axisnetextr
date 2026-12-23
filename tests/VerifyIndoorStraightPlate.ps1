param([Parameter(Mandatory = $true)][string]$PluginDll)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;

public static class IndoorStraightPlateResolver
{
    public static void Install()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
        {
            string path = Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM", new AssemblyName(args.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
    }
}
'@
[IndoorStraightPlateResolver]::Install()
[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginDll).Path) | Out-Null

function New-Wall($x1, $y1, $x2, $y2, $id, $top = 3000) {
    $wall = [Axisnetextr.EbWallPanel]::new([GuiDB.DbPt]::new($x1, $y1, 0), [GuiDB.DbPt]::new($x2, $y2, 0), 0, $top, $false)
    $wall.Thickness = 200
    $wall.UniqueId = $id
    return $wall
}

function New-Model($elements) {
    $view = [Activator]::CreateInstance([Axisnetextr.ConnectionModelAccess].GetProperty('ActiveView2D').PropertyType)
    $items = [Collections.Generic.List[GuiDB.DbElement]]::new()
    foreach ($element in $elements) { $items.Add($element) }
    return [Axisnetextr.ConnectionModelAccess]::new($view, $items)
}

function Add-Corners($model) {
    $engine = [Axisnetextr.Cmd_08_LBoltLayout+LBoltEngine]::new($model)
    [void]$engine.ExecuteLayout(140, 200, 6, 22, 10, 17)
}

function Add-Straights($model) {
    $engine = [Axisnetextr.Cmd_07_BoltLayout+BoltEngine]::new($model)
    [void]$engine.ExecuteLayout(240, 190, 6, 10, 13, 20)
}

function Get-Straights($model) {
    $model.Elements | Where-Object { $_ -is [Axisnetextr.EbStraightPlate] }
}

function Assert-Near($actual, $expected, $label) {
    if ([Math]::Abs($actual - $expected) -gt 0.0001) { throw "$label expected $expected, got $actual" }
}

$boltRecords = [Axisnetextr.AnalysisIfcExporter].GetMethod('GetBoltRecords', [Reflection.BindingFlags]'Static,NonPublic')
function Assert-ThroughHoles($model, $plate) {
    $arguments = New-Object object[] 1
    $cornerHoles = foreach ($corner in ($model.Elements | Where-Object { $_ -is [Axisnetextr.EbLShapedPlate] })) {
        $arguments[0] = $corner.PSObject.BaseObject
        $boltRecords.Invoke($null, $arguments)
    }
    $arguments[0] = $plate.PSObject.BaseObject
    $holes = @($boltRecords.Invoke($null, $arguments))
    if ($holes.Count -ne 4) { throw 'Expected four bolt holes on the single straight plate' }
    foreach ($hole in $holes) {
        $counterparts = @($cornerHoles | Where-Object {
            [Math]::Abs($_.Position.X - $hole.Position.X) -lt 0.0001 -and
            [Math]::Abs($_.Position.Z - $hole.Position.Z) -lt 0.0001 -and
            [Math]::Abs($_.Axis.Y + $hole.Axis.Y) -lt 0.0001 -and
            ($_.Position.Y - $hole.Position.Y) * $hole.Axis.Y -gt 0
        })
        if ($counterparts.Count -ne 1) { throw 'Straight plate hole must have exactly one coaxial hole on the opposite L plate' }
    }

    $cuts = @($plate.GetCutSolids3D())
    if ($cuts.Count -ne 5) { throw 'Expected a groove and four wall bore solids' }
    foreach ($cut in ($cuts | Select-Object -Skip 1)) {
        $exitFace = -$plate.ConPts[0].Y
        $wallAxis = foreach ($face in $cut.GetAllTriFace()) { foreach ($point in $face.Loop) { $point.Y } }
        $limits = $wallAxis | Measure-Object -Minimum -Maximum
        if ($limits.Count -eq 0 -or $limits.Minimum -gt $exitFace -or $limits.Maximum -lt $exitFace) {
            throw "Bore limits [$($limits.Minimum), $($limits.Maximum)] do not reach the opposite wall face at $exitFace"
        }
    }
}

function Test-IndoorTee($end, $branchStart, $reverse) {
    $left = New-Wall -2000 0 (-$end) 0 'left'
    $right = New-Wall $end 0 2000 0 'right' 3300
    $branch = New-Wall 0 $branchStart 0 1800 'branch' 2700
    $walls = if ($reverse) { @($right, $left, $branch) } else { @($left, $right, $branch) }
    $model = New-Model $walls
    Add-Corners $model

    # A second perpendicular panel on the same side must not classify the seam as a cross.
    $model.AddElement((New-Wall 195 100 195 1800 'parallel-branch'), $model.ActiveView2D)
    Add-Straights $model
    $plates = @(Get-Straights $model | Sort-Object { $_.ConPts[0].Z })
    if ($plates.Count -ne 2) { throw "Expected two paired straight plates for gap $($end * 2), got $($plates.Count)" }
    foreach ($plate in $plates) {
        $center = $plate.ConPts[0]
        Assert-Near $center.X 0 'Seam station'
        Assert-Near $center.Y -100 'Opposite wall face'
        Assert-Near ($plate.ConPts[2].Y - $center.Y) 1 'Inward normal'
        Assert-Near $plate.LeftBolt 183 'Left bolt axis'
        Assert-Near $plate.RightBolt 183 'Right bolt axis'
        Assert-Near $plate.BoltDiameter 22 'Matching hole diameter'
        Assert-Near $plate.ThroughWallThickness 200 'Paired wall thickness'
        if (($plate.CustomZOffsets -join ',') -ne '-50,50') { throw 'Hole rows do not match the L plate' }
        $owners = if ($branchStart -eq -100) { 'branch,left,right' } else { 'left,right' }
        if ((($model.NodeOwnerIds($plate) | Sort-Object) -join ',') -ne $owners) { throw 'Wrong wall ownership' }
        if ($branchStart -eq -100) {
            Assert-Near $plate.GapStart (-$end) 'Left seam start'
            Assert-Near $plate.GapEnd -100 'Left seam end'
            Assert-Near $plate.SecondGapStart 100 'Right seam start'
            Assert-Near $plate.SecondGapEnd $end 'Right seam end'
        }
        Assert-ThroughHoles $model $plate
    }
    Assert-Near $plates[0].ConPts[0].Z 900 'First L plate elevation'
    Assert-Near $plates[1].ConPts[0].Z 1800 'Second L plate elevation'
    Add-Straights $model
    if (@(Get-Straights $model).Count -ne 2) { throw 'Rerun duplicated the paired plates' }
}

Test-IndoorTee 10 110 $false
Test-IndoorTee 110 -100 $true
Test-IndoorTee 135 -100 $false

foreach ($side in @(-1,1)) {
    $hostWall = New-Wall 2000 0 -2000 0 'host'
    $hostWall.Thickness = 260
    $branch = New-Wall 0 (140*$side) 0 (1800*$side) 'branch' 2700
    $model = New-Model @($branch, $hostWall)
    Add-Corners $model
    Add-Straights $model
    $plates = @(Get-Straights $model | Sort-Object { $_.ConPts[0].Z })
    if ($plates.Count -ne 2) { throw 'Expected one continuous backing plate at each of the two elevations' }
    foreach ($plate in $plates) {
        if (!$plate.IsContinuousWallBackingPlate) { throw 'Unsplit tee was marked as a wall seam' }
        if (($model.NodeOwnerIds($plate) -join ',') -ne 'host') { throw 'Both bolt columns must pass through the same continuous wall' }
        Assert-Near $plate.ConPts[0].Y (-130*$side) 'Continuous wall opposite face'
        Assert-Near $plate.ThroughWallThickness 260 'Continuous wall thickness'
        Assert-Near $plate.LeftBolt 183 'Continuous wall left bolt'
        Assert-Near $plate.RightBolt 183 'Continuous wall right bolt'
        Assert-Near $plate.GapEnd 0 'Continuous wall has no seam'
        Assert-Near $plate.SecondGapEnd 0 'Continuous wall has no second seam'
        Assert-ThroughHoles $model $plate
    }
    Add-Straights $model
    if (@(Get-Straights $model).Count -ne 2) { throw 'Rerun duplicated the continuous backing plate' }
}

$model = New-Model @((New-Wall -2000 0 -110 0 'left' 2940), (New-Wall 110 0 2000 0 'right' 3000), (New-Wall 0 -100 0 1800 'branch' 3300))
Add-Corners $model
$cornerRows = @($model.Elements | Where-Object { $_ -is [Axisnetextr.EbLShapedPlate] })
if ($cornerRows.Count -ne 4) { throw 'Both faces at the unequal-height tee require two angles' }
foreach ($leg in $cornerRows) {
    $z=$leg.ConPts[0].Z
    Assert-Near $z $(if($z -lt 1500){980}else{1960}) 'New angle rows must share the available height'
}
# A legacy project may retain asymmetric rows. Its backing plate must still follow each actual leg.
foreach ($leg in $cornerRows | Where-Object { $_.ConPts[0].X -gt 0 }) {
    $dz=if($leg.ConPts[0].Z -lt 1500){20}else{40}
    foreach ($pt in $leg.ConPts){$pt.Z += $dz}
}
Add-Straights $model
$plates = @(Get-Straights $model | Sort-Object { $_.ConPts[0].Z })
if ($plates.Count -ne 2) { throw 'Mildly staggered L plates must still produce paired straight plates' }
Assert-Near ($plates[0].ConPts[0].Z + $plates[0].CustomZOffsets[0]) 930 'Left side lower hole follows its L plate'
Assert-Near ($plates[0].ConPts[0].Z + $plates[0].CustomRightZOffsets[0]) 950 'Right side lower hole follows its L plate'
Assert-Near ($plates[1].ConPts[0].Z + $plates[1].CustomZOffsets[1]) 2010 'Left side upper hole follows its L plate'
Assert-Near ($plates[1].ConPts[0].Z + $plates[1].CustomRightZOffsets[1]) 2050 'Right side upper hole follows its L plate'
foreach ($plate in $plates) { Assert-ThroughHoles $model $plate }

$source = $plates[0]
$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($stream)
$source.DataSave($writer)
$writer.Flush()
$stream.Position = 0
$restored = [Axisnetextr.EbStraightPlate]::new()
$restored.DataLoad([IO.BinaryReader]::new($stream))
Assert-Near $restored.SecondGapStart $source.SecondGapStart 'Second seam survives serialization'
Assert-Near $restored.ThroughWallThickness $source.ThroughWallThickness 'Thickness survives serialization'
Assert-Near $restored.CustomRightZOffsets[0] $source.CustomRightZOffsets[0] 'Asymmetric holes survive serialization'
$template = [Axisnetextr.CompleteConnectionTemplateFactory]::Describe($source, 'tee-test', 'test-floor', [string[]]@('left','right','branch'))
$detached = [Axisnetextr.CompleteConnectionTemplateFactory]::CreateDetached($template)
Assert-Near $detached.CustomRightZOffsets[0] $source.CustomRightZOffsets[0] 'Asymmetric holes survive template conversion'
Assert-Near $detached.SecondGapEnd $source.SecondGapEnd 'Second seam survives template conversion'

$walls = @((New-Wall -2000 0 -110 0 'left'), (New-Wall 110 0 2000 0 'right'), (New-Wall 0 -100 0 1800 'branch'))
$model = New-Model $walls
Add-Corners $model
$model.AddElement((New-Wall 0 -2000 0 -100 'opposite-branch'), $model.ActiveView2D)
Add-Straights $model
if (@(Get-Straights $model).Count -ne 0) { throw 'A straight plate was placed on a blocked face' }

$model = New-Model $walls
Add-Straights $model
if (@(Get-Straights $model).Count -ne 0) { throw 'A wide seam was treated as an ordinary seam without matching L plates' }

$model = New-Model $walls
Add-Corners $model
$door = [Axisnetextr.EbWallHole]::new([GuiDB.DbPt]::new(-700, 0, 0), [GuiDB.DbPt]::new(-120, 0, 0), 0)
$door.OpeningHeight = 1600
$model.AddElement($door, $model.ActiveView2D)
Add-Straights $model
$plates = @(Get-Straights $model)
if ($plates.Count -ne 1) { throw 'An opening next to the seam should obstruct only the lower straight plate' }
Assert-Near $plates[0].ConPts[0].Z 2000 'Unobstructed plate elevation'

$model = New-Model @((New-Wall -2000 0 -10 0 'left'), (New-Wall 10 0 2000 0 'right'))
Add-Straights $model
if (@(Get-Straights $model).Count -ne 4) { throw 'Plain straight seam placement changed' }

Write-Output 'PASS split and continuous tees, mirrored orientation, staggered hole rows, serialization, rerun, blocked face, door clearance, and plain seam'
