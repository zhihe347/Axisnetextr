param([string]$ProjectRoot = 'F:\EasyBIM\Axisnetextr')
& (Join-Path $PSScriptRoot 'RenderConnectionWorkspace.ps1') -ProjectRoot $ProjectRoot
