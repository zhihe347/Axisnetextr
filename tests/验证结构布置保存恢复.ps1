$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\Newtonsoft.Json.dll') | Out-Null
$taskDll='F:\EasyBIM\Axisnetextr\bin\x64\Debug\Axisnetextr.dll'
[Reflection.Assembly]::LoadFrom($taskDll) | Out-Null
$taskJson=Get-Content -LiteralPath 'F:\EasyBIM\Axisnetextr\tests\ui-artifacts\结构布置界面样例.json' -Raw -Encoding UTF8
$taskInputs=[Newtonsoft.Json.JsonConvert]::DeserializeObject($taskJson,[System.Collections.Generic.List[Axisnetextr.LayoutInputElement]])
$taskResults=[Collections.Generic.List[string]]::new()
function Assert-Case([bool]$ok,[string]$label) {
 if(-not $ok){throw "FAIL: $label"}
 $taskResults.Add("PASS: $label")
}
function Can-Slice($package,$inputs) {
 $reason=''
 return [Axisnetextr.StructuralLayoutWorkflow]::CanSlice($package,$inputs,[ref]$reason)
}
$taskPackage=[Axisnetextr.StructuralLayoutWorkflow]::Create($taskInputs)
Assert-Case (-not (Can-Slice $taskPackage $taskInputs)) '未确认草稿阻止划分'
foreach($d in $taskPackage.Decisions){$d.Reviewed=$true}
$taskPackage.SupportReviewCompleted=$true
$taskPackage.SupportReviewNote='仅供离线序列化测试，不代表真实支承或工程审核结论'
$taskErrors=[Axisnetextr.StructuralLayoutWorkflow]::Confirm($taskPackage,$taskInputs)
Assert-Case ($taskErrors.Count -eq 0) '测试夹具确认成功'
$taskOutput='F:\EasyBIM\Axisnetextr\tests\离线联调记录'
[IO.Directory]::CreateDirectory($taskOutput) | Out-Null
$taskRoundTrip=Join-Path $taskOutput '仅测试用_布置方案往返.json'
[IO.File]::WriteAllText($taskRoundTrip,[Newtonsoft.Json.JsonConvert]::SerializeObject($taskPackage),[Text.UTF8Encoding]::new($false))
$taskRestored=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($taskRoundTrip),[Axisnetextr.LayoutReviewPackage])
Assert-Case (Can-Slice $taskRestored $taskInputs) '保存至磁盘并载入后确认有效'
$taskChanged=[Newtonsoft.Json.JsonConvert]::DeserializeObject($taskJson,[System.Collections.Generic.List[Axisnetextr.LayoutInputElement]])
$taskChanged[0].Geometry[0]+=0.00001
Assert-Case (-not (Can-Slice $taskRestored $taskChanged)) '微小几何变化使旧确认失效'
$taskChanged=[Newtonsoft.Json.JsonConvert]::DeserializeObject($taskJson,[System.Collections.Generic.List[Axisnetextr.LayoutInputElement]])
$taskOpening=$taskChanged | Where-Object Kind -eq 'opening' | Select-Object -First 1
if($null -eq $taskOpening){throw 'Fixture has no opening'}
$taskOpening.Content+=';offline_test_height_change'
Assert-Case (-not (Can-Slice $taskRestored $taskChanged)) '洞口属性变化使旧确认失效'
$taskRestored.SupportReviewNote+='修改'
Assert-Case (-not (Can-Slice $taskRestored $taskInputs)) '支承审核记录变化使旧确认失效'
$taskReport=@(
 '# 结构布置离线联调记录'
 ''
 ('运行时间：'+(Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
 ('实际加载程序集：'+$taskDll)
 ('程序集 SHA256：'+(Get-FileHash -LiteralPath $taskDll -Algorithm SHA256).Hash)
 ('测试输入数量：'+$taskInputs.Count)
 ''
 '本次仅验证已部署 .NET Framework 插件的布置工作流与 Newtonsoft.Json 磁盘往返，不构成 EasyBIM 宿主联调或结构安全验证。测试确认仅用于隔离夹具。'
 ''
)+$taskResults.ToArray()+@(
 ''
 '待验证：实际模型捕获、窗口交互、模型内确认、划分写回、排除构件保留及划分后确认失效。'
 '当前阻碍：桌面自动化初始化连续超时；尚未收到已保存的案例模型路径。'
)
[IO.File]::WriteAllLines((Join-Path $taskOutput '结构布置离线联调结果.md'),$taskReport,[Text.UTF8Encoding]::new($true))
$taskResults
'REPORT: '+(Join-Path $taskOutput '结构布置离线联调结果.md')