param([string]$BackendPath='F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll',[string]$FrontendPath='F:\EasyBIM\AxisnetextrUI\bin\x64\Debug\AxisnetextrUI.dll')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class InstalledSdkResolver {
 public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
  string p=Path.Combine(@"D:\EasyBIM\CSWADI EasyBIM",new AssemblyName(e.Name).Name+".dll");
  return File.Exists(p)?Assembly.LoadFrom(p):null;
 }; }
}
"@
[InstalledSdkResolver]::Install()
$backend=[Reflection.Assembly]::LoadFrom($BackendPath)
$frontend=[Reflection.Assembly]::LoadFrom($FrontendPath)
try{$backendTypes=$backend.GetTypes();$frontendTypes=$frontend.GetTypes()}catch [Reflection.ReflectionTypeLoadException]{
 $_.Exception.LoaderExceptions | ForEach-Object {Write-Output $_.Message};throw
}
$source=[IO.File]::ReadAllText('F:\EasyBIM\AxisnetextrUI\APIUI.cs')
foreach($match in [regex]::Matches($source,'"(Axisnetextr\.Cmd_[^"]+)"')){
 $type=$backend.GetType($match.Groups[1].Value,$true)
 if($null -eq $type.GetInterface('EBAPI.Core.IExternalCommand')){throw "Not an external command: $type"}
}
if($null -eq $frontend.GetType('AxisnetextrUI.APIUI',$true).GetInterface('EBAPI.Core.IExternalApplication')){throw 'Plugin entry interface mismatch'}
foreach($name in @('EBAPI','GuiDB','GuiUI','EBCore','Fluent','Newtonsoft.Json')){
 $assembly=[Reflection.Assembly]::LoadFrom("D:\EasyBIM\CSWADI EasyBIM\$name.dll")
 Write-Output "$name : $($assembly.GetName().Version) : $($assembly.Location)"
}
Write-Output "PASS: backend $($backendTypes.Count) types, frontend $($frontendTypes.Count) types and all registered commands resolve against installed EasyBIM"
