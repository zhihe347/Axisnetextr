# Run the desktop plug-in checks in separate STA processes without starting EasyBIM.
# Pass an archived two-storey fixture only for the four production solver comparisons.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$PluginDirectory,
    [string]$Archive,
    [string]$Services,
    [string]$OutputRoot
)
$ErrorActionPreference='Stop'
if(!$Services){$Services=Join-Path $PSScriptRoot '..\..\services'}
if(!$OutputRoot){$OutputRoot=Join-Path $PSScriptRoot '..\..\output\workflow-checks'}
$bin=(Resolve-Path -LiteralPath $PluginDirectory).Path
$backend=(Resolve-Path -LiteralPath (Join-Path $bin 'Axisnetextr.dll')).Path
$frontend=(Resolve-Path -LiteralPath (Join-Path $bin 'AxisnetextrUI.dll')).Path
$engine=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$node=(Get-Command node.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$inputs=@($backend,$frontend)
if($Archive){
    $Archive=(Resolve-Path -LiteralPath $Archive).Path
    $Services=(Resolve-Path -LiteralPath $Services).Path
    $inputs+=@((Join-Path $Archive 'input.json'),(Join-Path $Archive 'result.json'))
}
function Get-WorkflowDigest([string]$file) {
    $hash=[Security.Cryptography.SHA256]::Create()
    try {
        $stream=[IO.File]::OpenRead($file)
        try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','') }
        finally { $stream.Dispose() }
    } finally { $hash.Dispose() }
}
$original=@{}
foreach($file in $inputs){ $original[$file]=Get-WorkflowDigest $file }
$stamp=(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
$out=[IO.Directory]::CreateDirectory((Join-Path $OutputRoot $stamp)).FullName
$views=[IO.Directory]::CreateDirectory((Join-Path $out 'views')).FullName
$trials=Join-Path $out 'trials'
$summary=Join-Path $out 'checks.txt'
$utf8=[Text.UTF8Encoding]::new($true)
function Write-CheckResult([string]$message) {
    [IO.File]::AppendAllText($summary,$message+[Environment]::NewLine,$utf8)
    Write-Output $message
}
function Invoke-CheckProcess([string]$name,[string]$executable,[string[]]$arguments) {
    $log=Join-Path $out "$name.log"
    & $executable @arguments *> $log
    if($LASTEXITCODE -ne 0) {
        Write-CheckResult "FAIL $name"
        Get-Content -LiteralPath $log -Tail 12 | Write-Output
        throw "检查未完成。查看 $log"
    }
    Write-CheckResult "PASS $name"
}
function Invoke-DesktopCheck([string]$name,[string[]]$options,[string]$logName=$name) {
    $script=Join-Path $PSScriptRoot "Verify$name.ps1"
    Invoke-CheckProcess $logName $engine (@('-NoProfile','-STA','-ExecutionPolicy','Bypass','-File',$script)+$options)
}
Write-CheckResult "输出目录  $out"
Write-CheckResult "Axisnetextr.dll    $($original[$backend])"
Write-CheckResult "AxisnetextrUI.dll  $($original[$frontend])"
$base=@('-PluginDll',$backend,'-Artifacts',$views)
$fixture=@()
if($Archive){$fixture=@('-Archive',$Archive)}
Invoke-DesktopCheck InstalledEasyBim @('-BackendPath',$backend,'-FrontendPath',$frontend)
Invoke-DesktopCheck LayoutFeedback ($base+$fixture+@('-Render'))
Invoke-DesktopCheck WorkflowDesign ($base+$fixture+@('-Sections','All'))
Invoke-DesktopCheck ScanComparison $base
Invoke-CheckProcess OfflineScan $node @((Join-Path $PSScriptRoot 'VerifyOfflineScan.cjs'),(Join-Path $views 'scan-demo.html'))
if($Archive) {
    foreach($case in 'NarrowSlab','MissingDirection','MissingSupport','FewerStrips'){
        Invoke-DesktopCheck FeedbackTrial @('-PluginDll',$backend,'-Archive',$Archive,'-Artifacts',$trials,'-Scenario',$case,'-Services',$Services) $case
    }
    Invoke-DesktopCheck FeedbackViews ($base+@('-Trials',$trials))
} else { Write-CheckResult '未给定划分记录，仅执行独立检查，跳过整栋对比试排。' }
foreach($file in $inputs){
    if((Get-WorkflowDigest $file) -ne $original[$file]){throw "检查期间输入文件被更改。$file"}
}
Write-CheckResult 'PASS 输入文件复核'
