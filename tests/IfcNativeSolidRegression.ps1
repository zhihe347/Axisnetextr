Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$ErrorActionPreference='Stop'
$resolver=[ResolveEventHandler]{param($s,$e) $p=Join-Path 'D:\EasyBIM\CSWADI EasyBIM' (([Reflection.AssemblyName]::new($e.Name)).Name+'.dll'); if(Test-Path $p){return [Reflection.Assembly]::LoadFrom($p)}; return $null}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
foreach($name in @('GuiDB','EBAPI','EB3D','EB3DCore')){[Reflection.Assembly]::LoadFrom(('D:\EasyBIM\CSWADI EasyBIM\'+$name+'.dll')) | Out-Null}
[Reflection.Assembly]::LoadFrom('F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll') | Out-Null
$items=[System.Collections.Generic.List[GuiDB.DbElement]]::new()
$expected=[System.Collections.Generic.List[object]]::new()
$field=[GuiDB.DbElement].GetField('_solid',[Reflection.BindingFlags]'Instance,Public,NonPublic')
function Make-Solid($profile,$x,$length){
    $pts=[System.Collections.Generic.List[GuiDB.DbPt]]::new()
    foreach($yz in $profile){$pts.Add([GuiDB.DbPt]::new($x,$yz[0],$yz[1]))}
    return [EB3DDB.Solid]::new($pts,$length,[GuiDB.DbPt]::new(1,0,0))
}
function Add-Wall($label,$profile,$x,$mirror,$cut){
    $wall=[Axisnetextr.EbWallPanel]::new()
    $wall.Thickness=200; $wall.BotBaseElev=0; $wall.TopBaseElev=2800
    $wall.HasNotch=($label -ne 'plain'); $wall.LapWidth=80; $wall.LapDepth=150
    $wall.HasRabbet=$label -like '*rabbet*'; $wall.RabbetTopWidth=50; $wall.RabbetBottomWidth=30; $wall.RabbetDepth=30
    $wall.HasBottomRabbet=$label -like '*rabbet*'
    $wall.HasParapetWall=$label -like '*parapet*'; $wall.ParapetWallHeight=600
    $wall.ConPts.Add([GuiDB.DbPt]::new($x,0,0)); $wall.ConPts.Add([GuiDB.DbPt]::new($x+3590,0,0)); $wall.ConPts.Add([GuiDB.DbPt]::new($x+1795,0,0))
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
$detail=@(@(-100,0),@(-100,2650),@(-20,2650),@(-20,2800),@(50,2800),@(70,2770),@(100,2770),@(100,-30),@(70,-30),@(50,0))
$parapet=@(@(-100,0),@(-100,2650),@(-20,2650),@(-20,3400),@(100,3400),@(100,0))
Add-Wall 'plain' $plain 0 $false $false
Add-Wall 'lap_top_bottom_rabbet' $detail 5000 $false $false
Add-Wall 'mirrored_rabbet' $detail 10000 $true $false
Add-Wall 'parapet_lap' $parapet 15000 $false $false
Add-Wall 'door_and_rabbet' $detail 20000 $false $true
$slab=[Axisnetextr.EbSlab]::new(); $slab.IsInitializing=$true; $slab.Elevation=2800; $slab.Thickness=150
$slabSolid=Make-Solid @(@(0,2650),@(0,2800),@(4700,2800),@(4700,2650)) 26000 2390
$cutter=Make-Solid @(@(0,2750),@(0,2850),@(150,2850),@(150,2750)) 26500 500
$slabSolid=[EB3DMath.TDMath]::GetSubSolid($slabSolid,$cutter)
$field.SetValue($slab,$slabSolid); $items.Add($slab)
$expected.Add(@{uid=$slab.UniqueId;label='slab_recess';volume=[Math]::Abs($slabSolid.Volume());min=@($slabSolid.minX,$slabSolid.minY,$slabSolid.minZ);max=@($slabSolid.maxX,$slabSolid.maxY,$slabSolid.maxZ)})
$ctor=[Axisnetextr.AnalysisIfcExporter].GetConstructors([Reflection.BindingFlags]'Instance,NonPublic') | Select-Object -First 1
$arguments=New-Object object[] 1; $arguments[0]=$items; $exporter=$ctor.Invoke($arguments)
$options=[Axisnetextr.AnalysisIfcExportOptions]::new(); $options.ExportOpenings=$false; $options.ExportPlates=$false; $options.ExportBolts=$false
$result=$exporter.Export('F:\EasyBIM\tmp\ifc-native-regression.ifc',$options)
$expected | ConvertTo-Json -Depth 6 | Set-Content 'F:\EasyBIM\tmp\ifc-native-expected.json' -Encoding UTF8
'Exported walls='+$result.WallCount+'; slabs='+$result.SlabCount