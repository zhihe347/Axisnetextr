$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$taskSdk='D:\EasyBIM\CSWADI EasyBIM'
[AppDomain]::CurrentDomain.add_AssemblyResolve({
 param($sender,$event)
 $taskAssemblyName=([Reflection.AssemblyName]$event.Name).Name
 $taskAssemblyFile=Join-Path 'D:\EasyBIM\CSWADI EasyBIM' ($taskAssemblyName+'.dll')
 if(Test-Path -LiteralPath $taskAssemblyFile){return [Reflection.Assembly]::LoadFrom($taskAssemblyFile)}
 return $null
})
[Reflection.Assembly]::LoadFrom((Join-Path $taskSdk 'Newtonsoft.Json.dll')) | Out-Null
[Reflection.Assembly]::LoadFrom('F:\EasyBIM\Axisnetextr\bin\结构布置验证\Axisnetextr.dll') | Out-Null
$taskJson=Get-Content -LiteralPath 'F:\EasyBIM\Axisnetextr\tests\ui-artifacts\结构布置界面样例.json' -Raw -Encoding UTF8
$taskInputs=[Newtonsoft.Json.JsonConvert]::DeserializeObject($taskJson,[System.Collections.Generic.List[Axisnetextr.LayoutInputElement]])
$taskPackage=[Axisnetextr.StructuralLayoutWorkflow]::Create($taskInputs)
$taskWindow=[Axisnetextr.StructuralLayoutWindow]::CreatePreview($taskPackage)
foreach($taskSize in @(@(1220,790),@(970,630))){
 $taskContent=$taskWindow.Content
 $taskContent.Measure([Windows.Size]::new($taskSize[0],$taskSize[1]))
 $taskContent.Arrange([Windows.Rect]::new(0,0,$taskSize[0],$taskSize[1]))
 $taskContent.UpdateLayout()
 $taskBitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($taskSize[0],$taskSize[1],96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $taskBitmap.Render($taskContent)
 $taskEncoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBitmap))
 $taskOutput='F:\EasyBIM\Axisnetextr\tests\ui-artifacts\结构布置工作台-'+$taskSize[0]+'.png'
 $taskStream=[IO.File]::Create($taskOutput)
 try{$taskEncoder.Save($taskStream)}finally{$taskStream.Dispose()}
 Write-Output $taskOutput
}
$taskWindow.Close()