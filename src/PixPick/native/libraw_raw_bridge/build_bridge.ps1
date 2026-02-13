Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\\..\\..")).Path
$librawRoot = Join-Path $repoRoot "LibRaw-0.22.0"
$librawBuildDir = Join-Path $librawRoot "buildfiles\\release-x86_64"
$sourcePath = Join-Path $PSScriptRoot "libraw_raw_bridge.cpp"
$buildDir = Join-Path $PSScriptRoot "build"
$outputDir = Join-Path $repoRoot "ImageViewerMvp\\third_party_runtime\\libraw\\bin"
$outputDll = Join-Path $outputDir "libraw_raw_bridge.dll"

if (-not (Test-Path $sourcePath)) { throw "Source file not found: $sourcePath" }
if (-not (Test-Path (Join-Path $librawBuildDir "libraw.lib"))) { throw "libraw.lib not found: $librawBuildDir" }
if (-not (Test-Path (Join-Path $librawBuildDir "libraw.dll"))) { throw "libraw.dll not found: $librawBuildDir" }

if (-not (Test-Path $buildDir)) { New-Item -ItemType Directory -Path $buildDir | Out-Null }
if (-not (Test-Path $outputDir)) { New-Item -ItemType Directory -Path $outputDir -Force | Out-Null }

$vswhere = "${env:ProgramFiles(x86)}\\Microsoft Visual Studio\\Installer\\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found: $vswhere" }

$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ([string]::IsNullOrWhiteSpace($vsPath)) { throw "Visual C++ Build Tools not found." }

$vcvars = Join-Path $vsPath "VC\\Auxiliary\\Build\\vcvars64.bat"
if (-not (Test-Path $vcvars)) { throw "vcvars64.bat not found: $vcvars" }

cmd /c "`"$vcvars`" >nul && set" | ForEach-Object {
    $pair = $_.Split("=", 2)
    if ($pair.Length -eq 2)
    {
        [Environment]::SetEnvironmentVariable($pair[0], $pair[1], "Process")
    }
}

Push-Location $buildDir
try
{
    & cl /nologo /LD /EHsc /std:c++17 /I"$librawRoot" "$sourcePath" /link /NOLOGO /LIBPATH:"$librawBuildDir" libraw.lib /OUT:"$outputDll"
}
finally
{
    Pop-Location
}

Copy-Item (Join-Path $librawBuildDir "libraw.dll") (Join-Path $outputDir "libraw.dll") -Force
Write-Host "Built: $outputDll"
