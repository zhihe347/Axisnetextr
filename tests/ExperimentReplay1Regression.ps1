$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$runtime='D:\EasyBIM\CSWADI EasyBIM'
[Environment]::SetEnvironmentVariable('PATH',$runtime+';'+$env:PATH,'Process')
$resolver=[ResolveEventHandler]{param($sender,$eventArgs)
    $name=([Reflection.AssemblyName]::new($eventArgs.Name)).Name+'.dll'
    $path=Join-Path 'D:\EasyBIM\CSWADI EasyBIM' $name
    if(Test-Path -LiteralPath $path){return [Reflection.Assembly]::LoadFrom($path)}
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\GuiDB.dll') | Out-Null
[Reflection.Assembly]::LoadFrom('F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll') | Out-Null
$fixture=Get-Content 'F:\EasyBIM\tmp\experiment-replay1-model.json' -Raw | ConvertFrom-Json
function Assert($condition,$label){if(!$condition){throw "FAIL: $label"}; Write-Output "PASS: $label"}
function Check-Widths($cuts,$expected,$label){
    $previousEnd=$null
    for($i=0;$i -lt $cuts.Count-1;$i++){
        $a=$cuts[$i]; $b=$cuts[$i+1]
        if($i -gt 0){$a+=5}; if($i -lt $cuts.Count-2){$b-=5}
        Assert ([Math]::Abs($b-$a-$expected[$i]) -lt 0.001) "$label panel $i width"
        if($null -ne $previousEnd){Assert ([Math]::Abs($a-$previousEnd-10) -lt 0.001) "$label internal gap"}
        $previousEnd=$b
    }
}
# A real EbSlab with rendering deferred: the native solid constructor needs the
# running host document, which is unavailable in this isolated process.
function New-TestSlab($points,$elevation,$thickness){
    $slab=[Axisnetextr.EbSlab]::new()
    $slab.IsInitializing=$true
    foreach($p in $points){$slab.ConPts.Add([GuiDB.DbPt]::new($p.X,$p.Y,$p.Z))}
    $center=[GuiDB.DbPt]::new(($points[0].X+$points[2].X)/2,($points[0].Y+$points[2].Y)/2,$elevation)
    $center.PtType=3; $slab.ConPts.Add($center)
    $slab.Elevation=$elevation; $slab.Thickness=$thickness
    return $slab
}
foreach($row in $fixture.slabs){
    $pts=[System.Collections.Generic.List[GuiDB.DbPt]]::new()
    foreach($p in $row.corners_mm){$pts.Add([GuiDB.DbPt]::new($p.x,$p.y,$row.elevation_mm))}
    # Reproduce the native four-corner plus centre-grip representation.
    $slab=New-TestSlab $pts $row.elevation_mm $row.thickness_mm
    Assert ($slab.ConPts.Count -eq 5) 'real EbSlab has fifth centre grip'
    [Axisnetextr.ExperimentReplay1]::ValidateSlabBoundary($slab.ConPts,$row.slab_uid)
    $p=$slab.ConPts
    $d01=[Math]::Sqrt([Math]::Pow($p[1].X-$p[0].X,2)+[Math]::Pow($p[1].Y-$p[0].Y,2))
    $d12=[Math]::Sqrt([Math]::Pow($p[2].X-$p[1].X,2)+[Math]::Pow($p[2].Y-$p[1].Y,2))
    $first=[Axisnetextr.ArrangementEngine]::SplitAlongFirstEdge($p[0].X,$p[0].Y,$p[1].X,$p[1].Y,$row.layout_span_direction,($d01 -gt $d12))
    Assert $first 'actual model Y span splits along 7000 mm X edge'
    $cuts=[Axisnetextr.ExperimentReplay1]::SlabCuts($d01)
    Check-Widths $cuts @(2390,2190,2390) $row.slab_uid
    Assert ($cuts[0] -eq 5 -and $cuts[-1] -eq 6995) 'both physical boundary insets are 5 mm'
    # Generated element geometry, with native solid rendering deferred.
    for($i=0;$i -lt 3;$i++){
        $a=$cuts[$i]; $b=$cuts[$i+1]
        if($i -gt 0){$a+=5}; if($i -lt 2){$b-=5}
        $corners=[System.Collections.Generic.List[GuiDB.DbPt]]::new()
        foreach($xy in @(@($a,0),@($b,0),@($b,4700),@($a,4700))){$corners.Add([GuiDB.DbPt]::new($xy[0],$xy[1],$row.elevation_mm))}
        $piece=New-TestSlab $corners $row.elevation_mm $row.thickness_mm
        [Axisnetextr.ExperimentReplay1]::ValidateSlabBoundary($piece.ConPts,'generated')
        Assert ([Math]::Abs($piece.ConPts[1].X-$piece.ConPts[0].X-@(2390,2190,2390)[$i]) -lt 0.001) 'generated EbSlab has exact finished width'
    }
}
Check-Widths ([Axisnetextr.ExperimentReplay1]::SlabCuts(6990)) @(2390,2190,2390) 'already inset slab'
Assert ([Axisnetextr.ExperimentReplay1]::SlabCuts(6990)[0] -eq 0) 'already inset slab not inset twice'
foreach($pair in @(@(7200,@(3590,3590)),@(4500,@(1490,1490,1490)))){
    $length=$pair[0]+2*[Axisnetextr.ExperimentReplay1]::ApplyCornerInset(0,$true)
    Check-Widths ([Axisnetextr.ExperimentReplay1]::WallCuts($length)) $pair[1] 'wall regression'
}
Assert ([Axisnetextr.ExperimentReplay1]::ApplyCornerInset(-205,$true) -eq -205) 'recessed wall end not inset twice'
$bad=[System.Collections.Generic.List[GuiDB.DbPt]]::new()
foreach($xy in @(@(0,0),@(7000,0),@(6800,4700),@(0,4700),@(3500,2350))){$bad.Add([GuiDB.DbPt]::new($xy[0],$xy[1],0))}
$rejected=$false; try{[Axisnetextr.ExperimentReplay1]::ValidateSlabBoundary($bad,'trapezoid')}catch{$rejected=$true}
Assert $rejected 'non-rectangular boundary still rejected'
Write-Output 'ALL PASSED - actual compiled plugin and captured model; no host document write-back performed.'