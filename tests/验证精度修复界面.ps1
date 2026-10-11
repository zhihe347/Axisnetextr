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
[Reflection.Assembly]::LoadFrom('F:\EasyBIM\Axisnetextr\bin\精度修复验证\Axisnetextr.dll') | Out-Null
$taskOut='F:\EasyBIM\Axisnetextr\tests\图纸向导界面验证'
$taskProject=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText((Join-Path $taskOut '离线界面示例.json')),[Axisnetextr.ArchitecturalProject])
foreach($x in $taskProject.Items){
 $s=$taskProject.Sources | Where-Object Id -eq $x.SourceId | Select-Object -First 1
 $x.SourceRevision=[Axisnetextr.ArchitecturalWorkflow]::SourceRevision($s)
}
$taskFlags=[Reflection.BindingFlags]'Instance,NonPublic'
function Invoke-Private($w,[string]$name,[object[]]$values){
 $method=$w.GetType().GetMethod($name,$taskFlags)
 return $method.Invoke($w,$values)
}
function Get-Private($w,[string]$name){return ,($w.GetType().GetField($name,$taskFlags).GetValue($w))}
function Set-Private($w,[string]$name,$value){$w.GetType().GetField($name,$taskFlags).SetValue($w,$value)}
$taskResults=[Collections.Generic.List[string]]::new()
function Assert-Test([bool]$ok,[string]$name){if(-not $ok){throw ('FAIL: '+$name)};$taskResults.Add('PASS: '+$name)}
for($i=0;$i -lt 3;$i++){
 $w=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$taskProject,$i)
 $root=$w.Content
 $root.Measure([Windows.Size]::new(1320,790));$root.Arrange([Windows.Rect]::new(0,0,1320,790));$root.UpdateLayout()
 Invoke-Private $w 'Fit' @([bool]($i -ne 0)) | Out-Null
 if($i -eq 2){Invoke-Private $w 'SelectItem' @($taskProject.Items[0]) | Out-Null}
 (Get-Private $w 'status').Text='离线界面示例：DXF 线稿与核对样例，不是宿主提取结果'
 $root.UpdateLayout()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1320,790,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
 $enc=[Windows.Media.Imaging.PngBitmapEncoder]::new();$enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
 $p=Join-Path $taskOut ('向导步骤'+($i+1)+'.png')
 $stream=[IO.File]::Create($p);try{$enc.Save($stream)}finally{$stream.Dispose()}
 Assert-Test ((Get-Private $w 'steps').Children.Count -eq 3) ('步骤'+($i+1)+'显示三步指引')
 if($i -eq 1){
  (Get-Private $w 'floorName').Text='待完成楼层'
  Invoke-Private $w 'StoreDraft' @() | Out-Null
  Assert-Test ($taskProject.WizardDraft.FloorName -eq '待完成楼层') '框选草稿保存名称'
  Assert-Test ($taskProject.WizardDraft.Scope.Length -eq 4) '框选草稿保存范围'
 }
 if($i -eq 2){
  $point=[Windows.Point]::new(129813.232559,203123.205381)
  $screen=Invoke-Private $w 'Screen' @($point)
  $world=Invoke-Private $w 'World' @($screen)
  Assert-Test ([Math]::Abs($point.X-$world.X) -lt 0.000001 -and [Math]::Abs($point.Y-$world.Y) -lt 0.000001) '画布正反坐标变换一致'
  Assert-Test ((Get-Private $w 'selected').Id -eq $taskProject.Items[0].Id) '对象选择与右侧核对同步'
  Assert-Test ((Get-Private $w 'primary').Content -eq '确认此项，处理下一项') '主要按钮随当前核对任务变化'
  Assert-Test ((Get-Private $w 'requireCapture').IsChecked -eq $true) '默认必须捕捉'
  Assert-Test ((Get-Private $w 'showText').IsChecked -eq $false) '默认隐藏文字参考'
  Set-Private $w 'mode' 'editline'
  Invoke-Private $w 'Draw' @() | Out-Null
  Set-Private $w 'cursor' ([Nullable[Windows.Point]]$point)
  $hit=Invoke-Private $w 'Capture' @($point)
  Assert-Test ($null -ne $hit) '实际底图交点可捕捉'
  Set-Private $w 'hoverSnap' $hit
  Invoke-Private $w 'PaintCapture' @() | Out-Null
  Assert-Test ((Get-Private $w 'interaction').Children.Count -gt 0) '捕捉标记可见'
  $root.UpdateLayout()
  $b=[Windows.Media.Imaging.RenderTargetBitmap]::new(1320,790,96,96,[Windows.Media.PixelFormats]::Pbgra32);$b.Render($root)
  $e=[Windows.Media.Imaging.PngBitmapEncoder]::new();$e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
  $f=[IO.File]::Create((Join-Path $taskOut '精确捕捉示例.png'));try{$e.Save($f)}finally{$f.Dispose()}
  $before=$taskProject.Items.Count
  Set-Private $w 'mode' 'polygon';Set-Private $w 'drawKind' '楼板区域'
  $points=Get-Private $w 'polygon'
  $points.Add([Windows.Point]::new(129813.232559,203123.205381))
  $points.Add([Windows.Point]::new(133813.232559,203123.205381))
  $points.Add([Windows.Point]::new(133813.232559,207123.205381))
  $points.Add([Windows.Point]::new(129813.232559,207123.205381))
  Invoke-Private $w 'FinishDrawing' @() | Out-Null
  Assert-Test ($taskProject.Items.Count -eq $before+1) '图上补画创建建筑对象'
  $new=$taskProject.Items[$taskProject.Items.Count-1]
  $coords=[Axisnetextr.ArchitecturalWorkflow]::Points($new.Coordinates)
  Assert-Test ([Math]::Abs($coords[0]) -lt 0.000001 -and [Math]::Abs($coords[2]-4000) -lt 0.000001) '补画坐标自动转换为楼层局部坐标'
  Assert-Test (-not $new.Reviewed) '补画结果不会自动确认'
 }
 $w.Close();Write-Output $p
}
$roundtrip=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($taskProject),[Axisnetextr.ArchitecturalProject])
Assert-Test ($roundtrip.Drawings[0].Lines.Count -eq $taskProject.Drawings[0].Lines.Count) '底图线稿可恢复'
Assert-Test ($roundtrip.WizardDraft.FloorName -eq '待完成楼层') '未完成楼层草稿可恢复'
Assert-Test ($roundtrip.Items.Count -eq $taskProject.Items.Count) '建筑核对对象可恢复'
$taskResults
[IO.File]::WriteAllLines((Join-Path $taskOut '向导验证结果.txt'),$taskResults,[Text.UTF8Encoding]::new($true))