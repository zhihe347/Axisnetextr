$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
public static class ArchitecturePreviewResolver {
 public static void Install() {
  AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
   string p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");
   return File.Exists(p)?Assembly.LoadFrom(p):null;
  };
 }
}
"@
[ArchitecturePreviewResolver]::Install()
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\Newtonsoft.Json.dll') | Out-Null
[Reflection.Assembly]::LoadFrom('F:\EasyBIM\Axisnetextr\bin\三阶段重构验证\Axisnetextr.dll') | Out-Null
$taskProject=[Axisnetextr.ArchitecturalProject]::new()
$taskSource=[Axisnetextr.DrawingSource]::new()
$taskSource.Id='floor1';$taskSource.Path='隔离预览夹具.dwg';$taskSource.FileHash='preview';$taskSource.FloorName='首层';$taskSource.MillimetresPerUnit=1
$taskSource.BaseX=0;$taskSource.BaseY=0;$taskSource.MappingReviewed=$true;$taskSource.InventoryReviewed=$true;$taskSource.Evidence='仅供离线 UI 验证'
$taskProject.Sources.Add($taskSource)
$taskShapes=@('0,0;0,6000','4000,0;4000,6000','0,0;4000,0','0,6000;4000,6000','0,0;4000,0;4000,6000;0,6000')
for($i=0;$i -lt 5;$i++){
 $x=[Axisnetextr.ArchitecturalItem]::new();$x.Id='preview-'+$i;$x.SourceId='floor1'
 $x.SourceRevision=[Axisnetextr.ArchitecturalWorkflow]::SourceRevision($taskSource)
 $x.Kind=if($i -eq 4){'楼板区域'}else{'墙体'};$x.Coordinates=$taskShapes[$i];$x.Evidence='已核对的隔离测试数据';$x.Reviewed=$true
 $taskProject.Items.Add($x)
}
[Axisnetextr.ArchitecturalWorkflow]::ConfirmArchitecture($taskProject)
[Axisnetextr.ArchitecturalWorkflow]::Generate($taskProject)
$taskOut='F:\EasyBIM\Axisnetextr\tests\三阶段界面验证'
[IO.Directory]::CreateDirectory($taskOut) | Out-Null
for($i=0;$i -lt 3;$i++){
 $w=[Axisnetextr.ArchitecturalWorkflowWindow]::new($null,$i,$taskProject)
 $root=$w.Content
 $root.Measure([Windows.Size]::new(1300,790));$root.Arrange([Windows.Rect]::new(0,0,1300,790));$root.UpdateLayout()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1300,790,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $bmp.Render($root)
 $enc=[Windows.Media.Imaging.PngBitmapEncoder]::new();$enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
 $p=Join-Path $taskOut ('阶段'+($i+1)+'.png')
 $stream=[IO.File]::Create($p);try{$enc.Save($stream)}finally{$stream.Dispose()}
 $w.Close();Write-Output $p
}
$roundtrip=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($taskProject),[Axisnetextr.ArchitecturalProject])
if(-not [Axisnetextr.ArchitecturalWorkflow]::ArchitectureCurrent($roundtrip)){throw 'JSON roundtrip invalidated architectural state'}
'PASS: deployed-framework JSON roundtrip'