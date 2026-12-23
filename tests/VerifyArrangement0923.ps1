$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
public static class ArrangementResolver {
 public static void Install() {
  AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
   string p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");
   return File.Exists(p)?Assembly.LoadFrom(p):null;
  };
 }
}
"@
[ArrangementResolver]::Install()
$taskSdk='D:\EasyBIM\CSWADI EasyBIM'
[Reflection.Assembly]::LoadFrom((Join-Path $taskSdk 'Newtonsoft.Json.dll')) | Out-Null
$taskDll=if($env:EASYBIM_TEST_PLUGIN_DLL){$env:EASYBIM_TEST_PLUGIN_DLL}else{'F:\EasyBIM\Axisnetextr\bin\repair0923\Axisnetextr.dll'}
[Reflection.Assembly]::LoadFrom($taskDll) | Out-Null
$taskProject=[Axisnetextr.ArchitecturalProject]::new()
foreach($taskFloorNo in @(1,2)) {
 $taskSource=[Axisnetextr.DrawingSource]::new()
 $taskSource.Id='floor'+$taskFloorNo;$taskSource.Path='离线夹具.dwg';$taskSource.FileHash='fixture';$taskSource.FloorName=if($taskFloorNo -eq 1){'首层'}else{'二层'}
 $taskSource.MillimetresPerUnit=1;$taskSource.BaseX=0;$taskSource.BaseY=0;$taskSource.Bottom=($taskFloorNo-1)*3000;$taskSource.Top=$taskFloorNo*3000
 $taskSource.MappingReviewed=$true;$taskSource.InventoryReviewed=$true;$taskSource.Evidence='隔离夹具'
 $taskProject.Sources.Add($taskSource)
 $taskShapes=@('0,0;0,6000','4000,0;4000,6000','0,0;4000,0','0,6000;4000,6000','0,0;4000,0;4000,6000;0,6000')
 for($i=0;$i -lt 5;$i++) {
  $a=[Axisnetextr.ArchitecturalItem]::new();$a.Id=$taskSource.Id+'-'+$i;$a.SourceId=$taskSource.Id;$a.SourceRevision=[Axisnetextr.ArchitecturalWorkflow]::SourceRevision($taskSource)
  $a.Kind=if($i -eq 4){'楼板区域'}else{'墙体'};$a.Label=if($i -eq 4){'主楼板区'}else{'墙 '+($i+1)};$a.Coordinates=$taskShapes[$i];$a.Reviewed=$true;$a.Evidence='隔离夹具';$taskProject.Items.Add($a)
 }
}
[Axisnetextr.ArchitecturalWorkflow]::ConfirmArchitecture($taskProject)
$taskScheme=[Axisnetextr.ArrangementEngine]::Create($taskProject,'两层示例 · 保留墙候选')
foreach($m in $taskScheme.Members){$m.Thickness=if($m.Kind -eq 'wall'){200}else{150};$m.Material='C30';$m.SeismicGrade=3;$m.Reviewed=$true;$m.Note='仅测试数据'}
$taskScheme.EngineeringNote='仅测试';$taskScheme.FoundationNote='仅测试';$taskScheme.DiaphragmNote='仅测试'
$taskScheme.TransportWidthLimit=2500;$taskScheme.TransportMassLimitKg=5000;$taskScheme.DensityKgM3=2500
$taskProject.Structure.Schemes.Add($taskScheme);$taskProject.Structure.SelectedId=$taskScheme.Id
[Axisnetextr.ArrangementEngine]::Confirm($taskProject,$taskScheme)
$taskOut='F:\EasyBIM\Axisnetextr\tests\repair0923-artifacts'
[IO.Directory]::CreateDirectory($taskOut) | Out-Null
$taskJson=[Newtonsoft.Json.JsonConvert]::SerializeObject($taskProject,[Newtonsoft.Json.Formatting]::Indented)
[IO.File]::WriteAllText((Join-Path $taskOut 'fixture.json'),$taskJson,[Text.UTF8Encoding]::new($false))
$roundtrip=[Newtonsoft.Json.JsonConvert]::DeserializeObject($taskJson,[Axisnetextr.ArchitecturalProject])
if($roundtrip.Structure.Schemes[0].ConfirmedStamp -ne [Axisnetextr.ArrangementEngine]::Stamp($roundtrip.Structure.Schemes[0])){throw 'Scheme stamp changed during JSON roundtrip'}
'PASS scheme JSON roundtrip and confirmation stamp'
$taskWindow=[Axisnetextr.ArrangementWorkbench]::new($null,$taskProject)
# Select a slab through the actual ListBox to exercise editor binding.
$taskFlags=[Reflection.BindingFlags]'Instance,NonPublic'
$taskConditions=$taskWindow.GetType().GetMethod('BuildConditionsWindow',$taskFlags).Invoke($taskWindow,@())
$taskConditionRoot=$taskConditions.Content
$taskConditionRoot.Measure([Windows.Size]::new(640,640));$taskConditionRoot.Arrange([Windows.Rect]::new(0,0,640,640));$taskConditionRoot.UpdateLayout()
if(@($taskConditionRoot.Children[0].Children|Where-Object {$_.Content -eq '保存并同步建模楼层'}).Count -ne 1){throw 'Floor synchronization action is missing from fixed footer'}
$taskConditionBmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(640,640,96,96,[Windows.Media.PixelFormats]::Pbgra32);$taskConditionBmp.Render($taskConditionRoot);$taskConditionEncoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$taskConditionEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskConditionBmp));$taskConditionStream=[IO.File]::Create((Join-Path $taskOut 'floor-conditions.png'));try{$taskConditionEncoder.Save($taskConditionStream)}finally{$taskConditionStream.Dispose()}
$taskConditions.Close()
'PASS floor conditions window includes fixed synchronization action'
 $taskOriginalId=$taskScheme.Id;$taskOriginalThickness=$taskScheme.Members[0].Thickness
 $taskScheme.Members[0].Locked=$true
 $taskWindow.GetType().GetMethod('Generate',$taskFlags).Invoke($taskWindow,@())|Out-Null
 if($taskProject.Structure.Schemes.Count -ne 1 -or $taskScheme.Id -ne $taskOriginalId -or $taskScheme.Members[0].Thickness -ne $taskOriginalThickness -or -not $taskScheme.Members[0].Locked){throw 'Generate discarded existing design conditions'}
 'PASS regenerate preserves scheme identity, design thickness and lock'
$taskMemberList=$taskWindow.GetType().GetField('members',$taskFlags).GetValue($taskWindow)
$taskMemberList.SelectedItem=$taskScheme.Members[0]
$taskEditor=$taskWindow.GetType().GetField('editor',$taskFlags).GetValue($taskWindow)
# Construction is intentionally configured by floor in the slicing step.
if(@($taskEditor.Children | Where-Object {$_ -is [Windows.Controls.Expander] -and $_.Header -like '墙板构造*'}).Count){throw 'Duplicate construction editor returned'}
if(-not @($taskEditor.Children | Where-Object {$_ -is [Windows.Controls.TextBlock] -and $_.Text -like '*构件划分*按层*'}).Count){throw 'Construction handoff missing'}
$taskWindow.GetType().GetField('thickness',$taskFlags).GetValue($taskWindow).Text='220'
$taskWindow.GetType().GetMethod('SaveEditor',$taskFlags).Invoke($taskWindow,@()) | Out-Null
if($taskScheme.Members[0].Thickness -ne 220 -or $taskScheme.ConfirmedStamp){throw 'Design edit did not invalidate confirmation'}
'PASS construction handoff avoids duplicate input; thickness change invalidates confirmation'
$taskRoot=$taskWindow.Content
$taskRoot.Measure([Windows.Size]::new(1390,840));$taskRoot.Arrange([Windows.Rect]::new(0,0,1390,840));$taskRoot.UpdateLayout()
$taskBmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1390,840,96,96,[Windows.Media.PixelFormats]::Pbgra32);$taskBmp.Render($taskRoot)
$taskEncoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBmp));$taskStream=[IO.File]::Create((Join-Path $taskOut 'wall-construction.png'));try{$taskEncoder.Save($taskStream)}finally{$taskStream.Dispose()}
'PASS visible wall construction saves without separate apply and invalidates confirmation'
$taskMemberList.SelectedItem=$taskScheme.Members[4]
foreach($taskSize in @(@(1390,840),@(1070,710))) {
 $taskRoot=$taskWindow.Content
 $taskRoot.Measure([Windows.Size]::new($taskSize[0],$taskSize[1]));$taskRoot.Arrange([Windows.Rect]::new(0,0,$taskSize[0],$taskSize[1]));$taskRoot.UpdateLayout()
 $taskBmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($taskSize[0],$taskSize[1],96,96,[Windows.Media.PixelFormats]::Pbgra32);$taskBmp.Render($taskRoot)
 $taskEncoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBmp))
 $taskPath=Join-Path $taskOut ('workbench-'+$taskSize[0]+'.png');$taskStream=[IO.File]::Create($taskPath)
 try{$taskEncoder.Save($taskStream)}finally{$taskStream.Dispose()}
 Write-Output $taskPath
}
$taskDoor=[Axisnetextr.ArchitecturalItem]::new();$taskDoor.SourceId='floor1';$taskDoor.ParentId='floor1-0';$taskDoor.Kind='门窗洞口';$taskDoor.Label='联动测试洞口';$taskDoor.Coordinates='0,2000;0,3000';$taskDoor.Height=2100;$taskDoor.Sill=0;$taskProject.Items.Add($taskDoor)
$taskCanvas=$taskWindow.GetType().GetField('canvas',$taskFlags).GetValue($taskWindow)
$taskWall=$taskScheme.Members|Where-Object {$_.SourceIds.Contains('floor1-0')}
$taskWall.Included=$false;$taskWindow.GetType().GetMethod('Draw',$taskFlags).Invoke($taskWindow,@())|Out-Null
if(@($taskCanvas.Children|Where-Object {$_ -is [Windows.Controls.TextBlock] -and $_.Text -eq '联动测试洞口'}).Count -ne 0){throw 'Excluded wall left an opening label on the canvas'}
$taskWall.Included=$true;$taskScheme.Members[4].Direction='X';$taskWindow.GetType().GetMethod('Draw',$taskFlags).Invoke($taskWindow,@())|Out-Null
if(@($taskCanvas.Children|Where-Object {$_ -is [Windows.Controls.TextBlock] -and $_.Text -eq '联动测试洞口'}).Count -ne 1){throw 'Restored wall did not restore its opening'}
if(-not [Axisnetextr.ArrangementEngine]::Supports($taskProject,$taskScheme,$taskScheme.Members[4],'X').Complete){throw 'Integral panel above ordinary door failed support'}
$taskDoor.Height=$null;$taskDoor.Label='无编号洞口1';$taskDoor.Sill=$null;$taskWindow.GetType().GetMethod('Draw',$taskFlags).Invoke($taskWindow,@())|Out-Null
$taskPending=[Axisnetextr.ArrangementEngine]::Supports($taskProject,$taskScheme,$taskScheme.Members[4],'X')
if(-not $taskPending.CandidateComplete -or $taskPending.Complete){throw 'Pending aperture dimensions were misclassified'}
if(@($taskCanvas.Children|Where-Object {$_ -is [Windows.Shapes.Polyline] -and $_.Stroke -eq [Windows.Media.Brushes]::Red}).Count -ne 0){throw 'Pending unnumbered aperture height was drawn as a real support gap'}
'PASS pending unnumbered aperture dimensions retain support route without false red gap'
$taskDoor.Height=2900;$taskWindow.GetType().GetMethod('Draw',$taskFlags).Invoke($taskWindow,@())|Out-Null
if(@($taskCanvas.Children|Where-Object {$_ -is [Windows.Shapes.Polyline] -and $_.Stroke -eq [Windows.Media.Brushes]::Red}).Count -eq 0){throw 'Missing support was not highlighted'}
$taskWindow.GetType().GetMethod('BindMembers',$taskFlags).Invoke($taskWindow,@())|Out-Null
$taskWindow.GetType().GetMethod('RefreshIssues',$taskFlags).Invoke($taskWindow,@())|Out-Null
$taskRoot.UpdateLayout();$taskBmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1070,710,96,96,[Windows.Media.PixelFormats]::Pbgra32);$taskBmp.Render($taskRoot);$taskEncoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBmp));$taskStream=[IO.File]::Create((Join-Path $taskOut 'missing-support.png'));try{$taskEncoder.Save($taskStream)}finally{$taskStream.Dispose()}
'PASS actual canvas hides and restores dependent opening and highlights support gap'
$taskWindow.Close()
# Existing architectural records can repair junctions without rereading DWG or replacing user additions.
$taskProject.Items[0].Coordinates='0,100;0,5900';$taskProject.Items[1].Coordinates='4000,100;4000,5900';$taskProject.Items[2].Coordinates='100,0;3900,0';$taskProject.Items[3].Coordinates='100,6000;3900,6000'
for($i=0;$i -lt 4;$i++){$taskProject.Items[$i].Thickness=200}
$taskOtherFloor=$taskProject.Items[5].Coordinates;$taskDoorGeometry=$taskDoor.Coordinates;$taskItemCount=$taskProject.Items.Count
$taskWizard=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$taskProject,2)
$taskWizard.GetType().GetMethod('SelectFloor',$taskFlags).Invoke($taskWizard,@($taskProject.Sources[0]))|Out-Null
$taskWizard.GetType().GetMethod('RepairFloorJunctions',$taskFlags).Invoke($taskWizard,@())|Out-Null
if($taskProject.Items[0].Coordinates -ne '0,0,0,6000' -or $taskProject.Items[2].Coordinates -ne '0,0,4000,0'){throw 'Architectural repair action did not fill corners'}
if($taskProject.Items.Count -ne $taskItemCount -or $taskProject.Items[5].Coordinates -ne $taskOtherFloor -or $taskDoor.Coordinates -ne $taskDoorGeometry){throw 'Architectural repair action changed unrelated records'}
if($taskProject.ArchitectureStamp -or $taskProject.Sources[0].InventoryReviewed -or $taskProject.Items[0].Reviewed){throw 'Architectural repair failed to invalidate stale approval'}
$taskBeforeAreas=@($taskProject.Items|Where-Object Kind -eq '楼板区域').Count
foreach($taskShift in @(10000,14000)) {
 $taskWizard.GetType().GetMethod('BeginAdd',$taskFlags).Invoke($taskWizard,@('楼板区域'))|Out-Null
 $taskPoly=$taskWizard.GetType().GetField('polygon',$taskFlags).GetValue($taskWizard)
 foreach($taskPoint in @(@($taskShift,0),@(($taskShift+2000),0),@(($taskShift+2000),2000),@($taskShift,2000))){$taskPoly.Add([Windows.Point]::new($taskPoint[0],$taskPoint[1]))}
 $taskWizard.GetType().GetMethod('FinishDrawing',$taskFlags).Invoke($taskWizard,@())|Out-Null
}
if(@($taskProject.Items|Where-Object Kind -eq '楼板区域').Count -ne $taskBeforeAreas+2){throw 'Independent slab drawing overwrote an existing area'}
Write-Output 'PASS repeated drawing adds two independent slab areas without overwriting existing areas'
$taskWizard.Close()
'PASS existing-record architectural junction repair preserves doors and other floor and invalidates approval'
# Exercise the actual SDK-based binary serializers; no live document is needed.
foreach($taskKind in @('wall','slab')) {
 $taskObject=if($taskKind -eq 'wall'){[Axisnetextr.EbWallPanel]::new()}else{[Axisnetextr.EbSlab]::new()}
 $taskObject.ArrangementSchemeId='scheme';$taskObject.ArrangementMemberId='member';$taskObject.ArchitecturalSourceIds='a;b'
 if($taskKind -eq 'slab'){$taskObject.LayoutSpanDirection='Y'}
 $taskStream=[IO.MemoryStream]::new();$taskWriter=[IO.BinaryWriter]::new($taskStream)
 $taskObject.DataSave($taskWriter);$taskWriter.Flush();$taskStream.Position=0
 $taskLoaded=if($taskKind -eq 'wall'){[Axisnetextr.EbWallPanel]::new()}else{[Axisnetextr.EbSlab]::new()}
 $taskLoaded.DataLoad([IO.BinaryReader]::new($taskStream))
 if($taskLoaded.ArrangementSchemeId -ne 'scheme' -or $taskLoaded.ArrangementMemberId -ne 'member' -or $taskLoaded.ArchitecturalSourceIds -ne 'a;b'){throw 'Native identity roundtrip failed'}
 if($taskKind -eq 'slab' -and $taskLoaded.LayoutSpanDirection -ne 'Y'){throw 'Native span direction roundtrip failed'}
 $taskStream.Dispose()
 Write-Output ('PASS '+$taskKind+' v'+$taskObject.Version+' binary roundtrip')
 $taskObject.ArrangementSchemeId='';$taskObject.ArrangementMemberId='';$taskObject.ArchitecturalSourceIds='';if($taskKind -eq 'slab'){$taskObject.LayoutSpanDirection=''}
 $taskStream=[IO.MemoryStream]::new();$taskWriter=[IO.BinaryWriter]::new($taskStream);$taskObject.DataSave($taskWriter);$taskWriter.Flush()
 # Empty strings use one byte each. Strip the new tail to produce an actual v4 record.
 $taskTail=if($taskKind -eq 'wall'){3}else{4};if($taskObject.Version -ge 6){$taskTail++};if($taskKind -eq "slab" -and $taskObject.Version -ge 7){$taskTail++};$taskStream.SetLength($taskStream.Length-$taskTail);$taskStream.Position=0;$taskWriter.Write([int]4);$taskWriter.Flush();$taskStream.Position=0
 $taskOld=if($taskKind -eq 'wall'){[Axisnetextr.EbWallPanel]::new()}else{[Axisnetextr.EbSlab]::new()}
 $taskOld.DataLoad([IO.BinaryReader]::new($taskStream));if($taskOld.ArrangementSchemeId -ne ''){throw 'Legacy record incorrectly gained arrangement identity'}
 if($taskStream.Position -ne $taskStream.Length){throw 'Legacy record did not consume correct field count'}
 $taskStream.Dispose();Write-Output ('PASS '+$taskKind+' v4 backward compatibility')
}
