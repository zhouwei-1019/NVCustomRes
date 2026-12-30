<#
.SYNOPSIS
    Build NVIDIA自定义分辨率.exe using Windows built-in .NET Framework 4.x csc.exe (zero extra SDK needed).
#>
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$csc  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$out  = Join-Path $root 'NVIDIA自定义分辨率.exe'

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.x 编译器: $csc"
}

Write-Host "正在编译 NVIDIA自定义分辨率.exe ..." -ForegroundColor Cyan

& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /utf8output `
    "/win32icon:$root\app.ico" `
    "/win32manifest:$root\app.manifest" `
    "/out:$out" `
    "/r:$wpf\PresentationCore.dll" `
    "/r:$wpf\PresentationFramework.dll" `
    "/r:$wpf\WindowsBase.dll" `
    /r:System.Xaml.dll `
    /r:System.Drawing.dll `
    "$root\Program.cs"

if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码: $LASTEXITCODE"
}

Write-Host "编译成功: $out" -ForegroundColor Green
