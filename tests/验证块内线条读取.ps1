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
$t=[Axisnetextr.ArchitecturalDrawingWizard].Assembly.GetType('Axisnetextr.DrawingSession')
$m=$t.GetMethod('ReadElement',[Reflection.BindingFlags]'NonPublic,Static')
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\GuiDB.dll') | Out-Null
$e=[GuiDB.DbElement]::new()
$e.Lines=[Collections.Generic.List[GuiDB.DbLine]]::new()
$e.Lines.Add([GuiDB.DbLine]::new([GuiDB.DbPt]::new(1.125,2.25),[GuiDB.DbPt]::new(1001.125,2.25)))
$s=[Axisnetextr.DrawingSheet]::new()
$m.Invoke($null,@($null,$e,$s,'A-Wall',[double]100,[double]200,[int]0))
if($s.Lines.Count -ne 1 -or $s.Lines[0].Layer -ne 'A-Wall' -or $s.Lines[0].X1 -ne 101.125 -or $s.Lines[0].Y1 -ne 202.25){throw '子线图层继承或坐标偏移错误'}
'PASS 子线保留继承图层与精确坐标偏移'
'PASS SDK 实体读取路径执行成功（合成线条，不是 DWG 端到端）'