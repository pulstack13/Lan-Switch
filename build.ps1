# Builds LanSwitchApp.exe with the .NET Framework C# compiler.
# Run from the repository root:  powershell -ExecutionPolicy Bypass -File .\build.ps1
#
# Requirements: Windows 10/11 with .NET Framework 4.x (csc.exe ships with Windows).

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$dist = Join-Path $root 'dist'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) {
    throw 'csc.exe (.NET Framework 4.x) was not found. Enable .NET Framework 4.x on this machine.'
}

New-Item -ItemType Directory -Force -Path $dist | Out-Null

$out = Join-Path $dist 'LanSwitchApp.exe'

& $csc /nologo /target:winexe /optimize+ `
    "/out:$out" `
    "/win32icon:$(Join-Path $src 'app.ico')" `
    "/win32manifest:$(Join-Path $src 'app.manifest')" `
    /reference:System.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Management.dll `
    (Join-Path $src 'LanSwitchApp.cs')

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}

Write-Host ''
Write-Host "Build complete: $out" -ForegroundColor Green
Write-Host ("Size: {0:N0} bytes" -f (Get-Item $out).Length)
