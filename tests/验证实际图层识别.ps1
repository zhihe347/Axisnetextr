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
foreach($floor in @('首层','二层')){
 $path='F:\EasyBIM\Axisnetextr\tests\精度修复验证\'+$floor+'_图层线条.json'
 $lines=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($path),[System.Collections.Generic.List[Axisnetextr.DrawingStroke]])
 $axes=[System.Collections.Generic.List[Axisnetextr.DrawingStroke]]::new()
 $walls=[System.Collections.Generic.List[Axisnetextr.DrawingStroke]]::new()
 foreach($l in $lines){if([Axisnetextr.DrawingPrecision]::AxisLayer($l.Layer)){$axes.Add($l)};if([Axisnetextr.DrawingPrecision]::WallLayer($l.Layer)){$walls.Add($l)}}
 $a=[Axisnetextr.DrawingPrecision]::Axes($axes)
 $w=[Axisnetextr.DrawingPrecision]::Walls($walls)
 Write-Output ($floor+': total='+$lines.Count+' axes='+$a.Count+' wall-pairs='+$w.Count)
 [IO.File]::WriteAllText(('F:\EasyBIM\Axisnetextr\tests\精度修复验证\'+$floor+'_识别结果.json'),[Newtonsoft.Json.JsonConvert]::SerializeObject(@{Axes=$a;Walls=$w}),[Text.UTF8Encoding]::new($false))
}