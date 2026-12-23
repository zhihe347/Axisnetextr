param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,[Parameter(Mandatory=$true)][string]$Artifacts)
if(!$PluginDll){throw 'Provide a plugin DLL path.'}
[IO.Directory]::CreateDirectory($Artifacts)|Out-Null
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$ErrorActionPreference='Stop'
$resolver=[ResolveEventHandler]{param($s,$e) $p=Join-Path 'D:\EasyBIM\CSWADI EasyBIM' (([Reflection.AssemblyName]::new($e.Name)).Name+'.dll'); if(Test-Path $p){return [Reflection.Assembly]::LoadFrom($p)}; return $null}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
foreach($name in @('GuiDB','EBAPI','EB3D','EB3DCore')){[Reflection.Assembly]::LoadFrom(('D:\EasyBIM\CSWADI EasyBIM\'+$name+'.dll')) | Out-Null}
[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginDll).Path) | Out-Null
$items=[System.Collections.Generic.List[GuiDB.DbElement]]::new()
$expected=[System.Collections.Generic.List[object]]::new()
$field=[GuiDB.DbElement].GetField('_solid',[Reflection.BindingFlags]'Instance,Public,NonPublic')
function Make-Solid($profile,$x,$length){
    $pts=[System.Collections.Generic.List[GuiDB.DbPt]]::new()
    foreach($yz in $profile){$pts.Add([GuiDB.DbPt]::new($x,$yz[0],$yz[1]))}
    return [EB3DDB.Solid]::new($pts,$length,[GuiDB.DbPt]::new(1,0,0))
}
function Add-Wall($label,$profile,$x,$mirror,$cut,$z=0){
    $wall=[Axisnetextr.EbWallPanel]::new()
    $wall.Thickness=200; $wall.BotBaseElev=$z; $wall.TopBaseElev=$z+2800
    $wall.HasNotch=($label -ne 'plain'); $wall.LapWidth=80; $wall.LapDepth=150
    $wall.HasRabbet=$label -like '*rabbet*'; $wall.RabbetTopWidth=50; $wall.RabbetBottomWidth=30; $wall.RabbetDepth=30
    $wall.HasBottomRabbet=$label -like '*rabbet*'
    $wall.HasParapetWall=$label -like '*parapet*'; $wall.ParapetWallHeight=600
    $wall.ConPts.Add([GuiDB.DbPt]::new($x,0,$z)); $wall.ConPts.Add([GuiDB.DbPt]::new($x+3590,0,$z)); $wall.ConPts.Add([GuiDB.DbPt]::new($x+1795,0,$z))
    if($mirror){$profile=@($profile | ForEach-Object { ,@(-$_[0],$_[1]) }); [array]::Reverse($profile)}
    $solid=Make-Solid $profile $x 3590
    if($cut){
        $cutter=Make-Solid @(@(-150,0),@(-150,2100),@(150,2100),@(150,0)) ($x+800) 900
        $solid=[EB3DMath.TDMath]::GetSubSolid($solid,$cutter)
    }
    if(!$solid -or $solid.IsEmpty()){throw 'Native fixture empty'}
    $field.SetValue($wall,$solid)
    if(!$wall.GetSoftSolid()){throw 'Stored native solid not accessible'}
    $items.Add($wall)
    $expected.Add(@{uid=$wall.UniqueId;label=$label;volume=[Math]::Abs($solid.Volume());min=@($solid.minX,$solid.minY,$solid.minZ);max=@($solid.maxX,$solid.maxY,$solid.maxZ)})
}
$plain=@(@(-100,0),@(-100,2800),@(100,2800),@(100,0))
# Exercise native elements only. No EasyBIM Document, files saved under the audit directory.
$dest=Join-Path $Artifacts 'ifc-probe'
[IO.Directory]::CreateDirectory($dest)|Out-Null
$upper=@(@(-100,3300),@(-100,6100),@(100,6100),@(100,3300))
Add-Wall 'plain' $plain 0 $false $true
Add-Wall 'plain' $upper 0 $false $false 3300
$expected|ConvertTo-Json -Depth 5|Set-Content -LiteralPath "$dest\walls.json" -Encoding utf8
function Add-TestOpening([double]$offset,[double]$width){
    $hole=[Axisnetextr.EbWallHole]::new()
    $hole.IsDoor=$true; $hole.OpeningWidth=900; $hole.OpeningHeight=2100; $hole.WallThickness=200
    $hole.ConPts.Add([GuiDB.DbPt]::new(800,$offset,0))
    $hole.ConPts.Add([GuiDB.DbPt]::new((800+$width),$offset,0))
    $items.Add($hole)
}
$ctor=[Axisnetextr.AnalysisIfcExporter].GetConstructors([Reflection.BindingFlags]'Instance,NonPublic') | Select-Object -First 1
$options=[Axisnetextr.AnalysisIfcExportOptions]::new()
$options.ExportOpenings=$true
$options.ExportPlates=$false
$options.ExportBolts=$false
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$register=[Axisnetextr.AnalysisIfcExporter].GetMethod('RegisterStorey',$flags)
$scope=[Axisnetextr.AnalysisIfcExporter].GetField('projectScope',$flags)
$tests=@('aligned','offset-4000','offset-6500','offset-6501','coincident','pair',
    'reverse','crossEnd','skew','overHeight','zMismatch','otherLevel','split','split-repeat','other-project','analysis','unassigned','ambiguous')
$rows=foreach($test in $tests){
    while($items.Count -gt 2){ $items.RemoveAt(2) }
    if($test -eq 'pair'){Add-TestOpening 0 900; Add-TestOpening 4000 900}
    elseif($test -eq 'coincident'){Add-TestOpening 0 0}
    elseif($test -like 'offset-*'){Add-TestOpening ([double]$test.Split('-')[1]) 900}
    else{Add-TestOpening 0 900}
    if($test -eq 'reverse'){$items[2].ConPts[0].X=1700;$items[2].ConPts[1].X=800}
    if($test -eq 'crossEnd'){$items[2].ConPts[0].X=3000;$items[2].ConPts[1].X=3900}
    if($test -eq 'skew'){$items[2].ConPts[1].Y=10}
    if($test -eq 'overHeight'){$items[2].OpeningHeight=3900}
    if($test -eq 'zMismatch'){$items[2].ConPts[0].Z=2600;$items[2].ConPts[1].Z=2600}
    if($test -eq 'ambiguous'){Add-Wall 'other' $plain 0 $false $true}
    $arguments=New-Object object[] 1; $arguments[0]=$items
    $exporter=$ctor.Invoke($arguments)
    $grouped=$test -in @('otherLevel','split','split-repeat','other-project','analysis','unassigned')
    $options.GroupByStorey=$test -ne 'analysis'
    if($grouped){
        $projectKey=if($test -eq 'other-project'){'fixture-B'}else{'fixture-A'}
        $scope.SetValue($exporter,$projectKey)
        [string[]]$bottom=@($items[0].UniqueId)
        [string[]]$upperIds=@($items[1].UniqueId)
        if($test -eq 'otherLevel'){$upperIds+=$items[2].UniqueId}else{$bottom+=$items[2].UniqueId}
        [void]$register.Invoke($exporter,[object[]]@('floor-a','首层',[double]0,([string[]]$bottom)))
        if($test -ne 'unassigned'){
            [void]$register.Invoke($exporter,[object[]]@('floor-b','二层',[double]3300,([string[]]$upperIds)))
        }
    }
    $stats=$exporter.Inspect()
    $r=$exporter.Export("$dest\$test.ifc",$options)
    $count=if($test -in @('aligned','reverse','split','split-repeat','other-project','analysis','unassigned','pair')){1}else{0}
    $n=if($test -eq 'pair'){2}else{1}
    if($stats.OpeningCount -ne $count -or $stats.OrphanOpeningCount -ne ($n-$count) -or $r.OpeningCount -ne $count -or $r.OrphanOpeningCount -ne ($n-$count)){
        throw "Host selection $test $($stats.OpeningCount) / $($stats.OpeningIssues -join ',')"
    }
    if($r.StoreyCount -ne $(if($grouped -and $options.GroupByStorey){2}else{1})){throw "Storeys $test"}
    if($test -eq 'unassigned' -and $r.UnassignedCount -ne 1){throw 'Ambiguous source storey silently assigned'}
    [PSCustomObject]@{case=$test;included=$stats.OpeningCount;orphan=$stats.OrphanOpeningCount;written=$r.OpeningCount;walls=$r.WallCount;storeys=$r.StoreyCount;issues=$stats.OpeningIssues}
}
$rows|ConvertTo-Json -Depth 4|Set-Content -LiteralPath "$dest\inspection.json" -Encoding utf8
$rows|Format-Table case,included,orphan,written,walls,storeys
'PASS spatial relations, ambiguous host, orphan and per-storey grouping'
