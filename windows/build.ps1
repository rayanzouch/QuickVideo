param([switch]$Tests, [switch]$Nvenc, [switch]$Ffmpeg, [switch]$Bench)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'Requires .NET Framework 4.8 (Windows x64)' }
$out = Join-Path $root 'build'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$flags = @('/nologo','/platform:x64','/optimize+','/codepage:65001','/r:System.Web.Extensions.dll',
    '/r:System.Windows.Forms.dll','/r:System.Drawing.dll',"/resource:$root\shared\policy.json,policy.json",
    '/r:System.Runtime.dll','/r:System.Runtime.WindowsRuntime.dll','/r:System.Runtime.InteropServices.WindowsRuntime.dll')
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
if (!(Test-Path -LiteralPath "$metadata\Windows.Graphics.winmd")) { throw 'Build on 64-bit Windows 10/11 with Windows metadata.' }
$flags += @(Get-ChildItem -LiteralPath $metadata -Filter '*.winmd' | ForEach-Object { "/r:$($_.FullName)" })
$files = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object { $_.FullName })
if ($Tests) {
    & $compiler @flags '/target:winexe' '/main:QuickVideo.Tests' "/out:$out\QuickVideo.TestWorker.exe" @files "$root\tests\Windows.cs"
    if ($LASTEXITCODE) { throw 'Worker test compilation failed' }
    & $compiler @flags '/target:exe' '/main:QuickVideo.Tests' "/out:$out\QuickVideo.Tests.exe" @files "$root\tests\Windows.cs"
    if ($LASTEXITCODE) { throw 'Test compilation failed' }
    $mode = if ($Nvenc) { 'nvenc' } elseif ($Ffmpeg) { 'cpu' } elseif ($Bench) { 'bench' } else { 'native' }
    & "$out\QuickVideo.Tests.exe" $mode
    if ($LASTEXITCODE) { throw 'Tests failed' }
} else {
    & $compiler @flags '/target:winexe' '/main:QuickVideo.App' "/out:$out\QuickVideo.exe" @files
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    Write-Output "$out\QuickVideo.exe"
}
