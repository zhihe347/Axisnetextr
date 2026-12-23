param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,[string]$Artifacts=$env:EASYBIM_TEST_ARTIFACTS)
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$boot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
foreach($name in @('GuiDB','EBAPI','EB3D','EB3DCore')){[Reflection.Assembly]::LoadFrom((Join-Path $taskSdk ($name+'.dll'))) | Out-Null}
$folder=Join-Path $Artifacts 'scan-fixtures'
[IO.Directory]::CreateDirectory($folder)|Out-Null
function Check-Scan([bool]$test,[string]$note) { if(!$test){throw $note};"PASS $note" }
function Expect-Error([scriptblock]$run,[string]$note) {
    $failed=$false
    try { &$run | Out-Null } catch { $failed=$true }
    Check-Scan $failed $note
}
$cancel=[Threading.CancellationToken]::None
$vertices=[single[]]@(0,0,0,10,0,0,0,10,0)
$triangles=[int[]]@(0,1,2)
$d=[Axisnetextr.ScanDistance]::Measure([single[]]@(2,2,5,8,8,0,-3,-4,0,3,5,0),$vertices,$triangles,$cancel)
Check-Scan ($d.Count -eq 4 -and $d[0] -eq 5 -and [Math]::Abs($d[1]-[Math]::Sqrt(18)) -lt 0.00001 -and $d[2] -eq 5 -and $d[3] -lt 0.00001) 'Point-to-face, edge, corner and coincident distances'
$d=[Axisnetextr.ScanDistance]::Measure([single[]]@(7,0,-3),[single[]]@(0,0,0,0,0,0,10,0,0),$triangles,$cancel)
Check-Scan ($d[0] -eq 3) 'Collapsed reference triangle still has a valid closest segment'
Expect-Error {[Axisnetextr.ScanDistance]::Measure($vertices,$vertices,[int[]]@(0,1,3),$cancel)} 'Reject an out of range triangle'
Expect-Error {[Axisnetextr.ScanDistance]::Measure(@([float]::NaN,0,0),$vertices,$triangles,$cancel)} 'Reject nonfinite samples'
Expect-Error {[Axisnetextr.ScanDistance]::Measure($vertices,$vertices,$triangles,[Threading.CancellationToken]::new($true))} 'Cancellation before traversal'

$multi=[Axisnetextr.ScanMeshData]::new()
for($i=0;$i -lt 26;$i++){
    $x=30*$i
    $multi.Vertices.AddRange([single[]]@($x,0,0,($x+10),0,0,$x,10,0))
    $multi.Triangles.AddRange([int[]]@(($i*3),($i*3+1),($i*3+2)))
}
$random=[Random]::new(3407)
$sample=[single[]]@(for($i=0;$i -lt 60;$i++){$random.Next(-35,830);$random.Next(-19,26);$random.Next(-50,51)})
$dist=[Axisnetextr.ScanDistance]::Measure($sample,$multi.Vertices.ToArray(),$multi.Triangles.ToArray(),$cancel)
$brute=[double[]]@(1..60|ForEach-Object{[double]::PositiveInfinity})
for($k=0;$k -lt 26;$k++){
    $v=$multi.Vertices.GetRange(9*$k,9).ToArray()
    $test=[Axisnetextr.ScanDistance]::Measure($sample,$v,$triangles,$cancel)
    for($j=0;$j -lt 60;$j++){ $brute[$j]=[Math]::Min([double]$test[$j],$brute[$j]) }
}
for($j=0;$j -lt 60;$j++){ if([Math]::Abs($brute[$j]-$dist[$j]) -gt 0.000001){throw 'Nearest face differs'} }
Check-Scan ($dist.Length -eq 60) 'Bounding tree agrees with exhaustive search for 60 points and 26 faces'

$data=[Axisnetextr.ScanMeshData]::new()
$file=Join-Path $folder 'concave.obj'
[IO.File]::WriteAllText($file,@'
v 0 0 0
v 3 0 0
v 3 1 0
v 1 1 0
v 1 3 0
v 0 3 0
f -6/1 -5/1 -4/1 -3/1 -2/1 -1/1 # concave
'@)
$ok=$data.LoadFile($file,100)
$d=[Axisnetextr.ScanDistance]::Measure(@(2,2,0),$data.Vertices.ToArray(),$data.Triangles.ToArray(),$cancel)
Check-Scan ($ok -and $data.Triangles.Count -eq 12 -and $d[0] -eq 1) 'OBJ relative face indices and concave corner'
Check-Scan ($data.LoadFile($file,2) -and $data.Triangles.Count -eq 6) 'OBJ face cap on reload'
[IO.File]::WriteAllText($file,"v 0 0 0`nv 1 1 0`nf 1 2 6")
Expect-Error { $data.LoadFile($file) } 'Reject dangling OBJ references'
Check-Scan ($data.Vertices.Count -eq 0) 'No stale geometry after failed load'
foreach($step in 28,40){
    $file=Join-Path $folder "points$step.pj3"
    $writer=[IO.BinaryWriter]::new([IO.File]::Create($file))
    try {
        $writer.Write([byte[]]::new(128));$writer.Write([byte[]]@(191,175,111,95));$writer.Write([int]5)
        foreach($i in 0..4){
            $writer.Write([single]($i*95000));$writer.Write([single]0);$writer.Write([single]0);$writer.Write([byte[]]::new($step-12))
        }
    } finally {$writer.Dispose()}
    Check-Scan ($data.LoadFile($file,3) -and $data.Vertices.Count -eq 9 -and $data.Vertices[0] -eq 0 -and $data.Vertices[6] -eq 380000) "PJ3 stride $step preserves the origin and large coordinates"
}
$file=Join-Path $folder 'solid-binary.stl'
$writer=[IO.BinaryWriter]::new([IO.File]::Create($file))
try {
    $writer.Write([Text.Encoding]::ASCII.GetBytes('solid'.PadRight(80)));$writer.Write([int]3)
    foreach($i in 0..2){
        $writer.Write([byte[]]::new(12))
        foreach($v in $vertices){$writer.Write([single]($v+$i))}
        $writer.Write([uint16]0)
    }
} finally {$writer.Dispose()}
Check-Scan ($data.LoadFile($file,2) -and $data.Triangles.Count -eq 6 -and $data.BBoxMaxZ -eq 2) 'Binary STL with solid header and first/last sampling'
$file=Join-Path $folder 'ascii.stl'
$facet=@'
facet normal 0 0 1
outer loop
vertex 0.5 0 0
vertex 10.5 0 0
vertex 0 10 0
endloop
endfacet
'@
[IO.File]::WriteAllText($file,"solid`n"+(($facet+"`n")*7)+'endsolid')
[threading.thread]::CurrentThread.CurrentCulture=[cultureinfo]::GetCultureInfo('de-DE')
Check-Scan ($data.LoadFile($file,4) -and $data.Triangles.Count -eq 12 -and $data.OriginalPointCount -eq 21 -and $data.BBoxMaxX -eq 10.5) 'ASCII STL invariant decimal and sample cap'

$file=Join-Path $folder 'placement.ifc'
[IO.File]::WriteAllText($file,@'
ISO-10303-21;
DATA;
#23=IFCWALL('abc',$,'test;wall',$,$,#6,#22,$,.NOTDEFINED.);
#22=IFCPRODUCTDEFINITIONSHAPE($,$,(#21));
#21=IFCSHAPEREPRESENTATION($,'Body','SweptSolid',(#20));
#20=IFCEXTRUDEDAREASOLID(#10,$,#9,0.2);
#10=IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2.0,1.0);
#9=IFCDIRECTION((0.,0.,1.));
#6=IFCLOCALPLACEMENT(#3,#5);
#5=IFCAXIS2PLACEMENT3D(#4,$,#7);
#7=IFCDIRECTION((0.,1.,0.));
#4=IFCCARTESIANPOINT((0.5,1.,3.));
#3=IFCLOCALPLACEMENT($,#2);
#2=IFCAXIS2PLACEMENT3D(#1,$,$);
#1=IFCCARTESIANPOINT((10.,0.,0.));
#8=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
ENDSEC;
END-ISO-10303-21;
'@)
$parser=[Axisnetextr.IfcGeometryParser]::new()
Check-Scan ($parser.LoadIfc($file) -and $parser.ElementCount -eq 1) 'IFC forward references and semicolon in product name'
$d=[Axisnetextr.ScanDistance]::Measure(@(10500,1000,3205,11200,1000,3100,10500,2000,3100),$parser.Vertices.ToArray(),$parser.Triangles.ToArray(),$cancel)
Check-Scan ($d[0] -eq 5 -and $d[1] -eq 200 -and $d[2] -lt 0.0001) 'Metre extrusion, nested placements, rotated footprint, closed caps'
[threading.thread]::CurrentThread.CurrentCulture=[cultureinfo]::GetCultureInfo('zh-CN')

# Exercise the existing off-document solids fixture and the two geometry paths.
$orig=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'IfcNativeSolidRegression.ps1'))
$orig=$orig.Substring($orig.IndexOf('$items=')).Replace('F:\EasyBIM\tmp',$folder)
Invoke-Expression $orig
$native=[Axisnetextr.BimModelExporter]::new()
$argsNative=[object[]]::new(1);$argsNative[0]=$items
$native.GetType().GetMethod('Export',[Reflection.BindingFlags]'Instance,NonPublic').Invoke($native,$argsNative)
$nativePath=Join-Path $folder 'ifc-native-regression.ifc'
Check-Scan ($parser.LoadIfc($nativePath) -and $native.ElementCount -eq 6 -and $parser.ElementCount -eq 6) 'Five native walls and one slab exported and read back'
foreach($source in $native,$parser){
    $d=[Axisnetextr.ScanDistance]::Measure(@(21250,-100,1000,20900,0,1000,21000,0,2100,26750,75,2800,26650,70,2750),$source.Vertices.ToArray(),$source.Triangles.ToArray(),$cancel)
    if([Math]::Abs($d[0]-450) -gt 0.01 -or [Math]::Abs($d[1]-100) -gt 0.01 -or $d[2] -gt 0.01 -or [Math]::Abs($d[3]-50) -gt 0.01 -or $d[4] -gt 0.01){throw "Opening/recess distances $d"}
}
Check-Scan $true 'Native and IFC door jamb, soffit and slab recess agree without infill'

$method=[Axisnetextr.PlugIn_ScanCompare].GetMethod('LoadTemplate',[Reflection.BindingFlags]'Static,NonPublic')
$template=$method.Invoke($null,@())
$model=[Axisnetextr.ScanMeshData]::new();$model.Vertices.AddRange($vertices);$model.Triangles.AddRange($triangles)
$scan=[Axisnetextr.ScanMeshData]::new();$scan.Vertices.AddRange([float[]]@(0.002,0.005,-0.003))
[threading.thread]::CurrentThread.CurrentCulture=[cultureinfo]::GetCultureInfo('de-DE')
$html=[Axisnetextr.ScanDistance]::Report($scan,$model,12.5,$true,1000,$template,$cancel)
$encoded=[regex]::Match($html,"dist=read64\('([^']+)'").Groups[1].Value
$fromReport=[BitConverter]::ToSingle([Convert]::FromBase64String($encoded),0)
Check-Scan ($html.Contains('initial=12.5') -and $html -notmatch '\{[A-Z]{3,}\}|https?://' -and [Math]::Abs($fromReport-5) -lt 0.001 -and $scan.Vertices[1] -lt 0.006) 'Embedded offline HTML, invariant numbers, Y-up in metres, unchanged input'
$sample=[Axisnetextr.ScanMeshData]::new()
$model=[Axisnetextr.ScanMeshData]::new()
$model.Vertices.AddRange($parser.Vertices);$model.Triangles.AddRange($parser.Triangles)
for($i=0;$i -lt 95;$i++){
    for($j=0;$j -lt 56;$j++){
        $x=20000+$i*38;$z=45+$j*48
        if($x -gt 20800 -and $x -lt 21700 -and $z -lt 2100){continue}
        $y=-100-25*[math]::Exp(-[math]::Pow(($x-22700)/560,2)-[math]::Pow(($z-1650)/860,2))-3*[math]::Sin($i/7)
        $sample.Vertices.AddRange([float[]]@($x,$y,$z))
    }
}
$html=[Axisnetextr.ScanDistance]::Report($sample,$model,25,$false,1,$template,$cancel)
$html=$html.Replace('<h1>扫描对比</h1>','<h1>扫描对比 · 模拟点云</h1>')
[IO.File]::WriteAllText((Join-Path $Artifacts 'scan-demo.html'),$html,[Text.UTF8Encoding]::new($false))
Check-Scan ($html.Length -gt 50000) 'Offline demo generated with synthetic samples and fixture geometry'
