# Builds app\Sweep.exe (small; needs the .NET 10 Desktop Runtime on the PC that runs it).
# -Portable also builds dist\Sweep-portable.exe: one self-contained file that runs on any 64-bit Windows 10/11 PC with nothing installed.
# -Version sets the version shown in the exe's properties (the release workflow passes the tag's version).
# Building needs the .NET 10 SDK.
param([switch]$Portable, [string]$Version)
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$out = Join-Path $PSScriptRoot 'app'
# The 64-bit SDK: where setup-dotnet put it (CI), else the usual place. PATH may find the 32-bit host first.
$candidates = @()
if ($env:DOTNET_ROOT) { $candidates += Join-Path $env:DOTNET_ROOT 'dotnet.exe' }
$candidates += Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$dotnet = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $dotnet) { $dotnet = (Get-Command dotnet).Source }
$common = @('-c', 'Release', '--nologo', '-v', 'quiet')
if ($Version) { $common += "-p:Version=$Version" }
if (-not (Test-Path (Join-Path $src 'sweep.ico'))) { & (Join-Path $PSScriptRoot 'make-icon.ps1') }

& $dotnet publish (Join-Path $src 'Sweep.csproj') @common -o $out
if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
Get-Item (Join-Path $out 'Sweep.exe') | Select-Object FullName, Length, LastWriteTime

if ($Portable) {
    $tmp = Join-Path $PSScriptRoot 'src\bin\portable'
    & $dotnet publish (Join-Path $src 'Sweep.csproj') @common -o $tmp `
        --self-contained true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
    if ($LASTEXITCODE -ne 0) { throw "portable build failed ($LASTEXITCODE)" }
    $dist = Join-Path $PSScriptRoot 'dist'
    New-Item -ItemType Directory -Force $dist | Out-Null
    Copy-Item (Join-Path $tmp 'Sweep.exe') (Join-Path $dist 'Sweep-portable.exe') -Force
    Remove-Item $tmp -Recurse -Force
    Get-Item (Join-Path $dist 'Sweep-portable.exe') | Select-Object FullName, Length, LastWriteTime
}
