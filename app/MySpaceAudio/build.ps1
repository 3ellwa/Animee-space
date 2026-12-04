# Builds MySpaceAudio.dll (the player's audio boost effect) with the Visual Studio C++ tools.
# Needs Visual Studio or its Build Tools with "Desktop development with C++" (MSVC + Windows SDK).
#   .\build.ps1 [-OutDir <folder>]      (default: .\bin)
param([string]$OutDir = (Join-Path $PSScriptRoot "bin"))
$ErrorActionPreference = "Stop"
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "Visual Studio (or its Build Tools) isn't installed: needed to build MySpaceAudio.dll" }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "The Visual Studio C++ tools aren't installed: needed to build MySpaceAudio.dll" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$obj = Join-Path $OutDir "obj"
New-Item -ItemType Directory -Force $obj | Out-Null
$src = Join-Path $PSScriptRoot "BoostEffect.cpp"
$def = Join-Path $PSScriptRoot "MySpaceAudio.def"
$dll = Join-Path $OutDir "MySpaceAudio.dll"
$cmd = "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cl /nologo /std:c++20 /EHsc /O2 /MT /W4 /permissive- /DNOMINMAX /Fo`"$obj\\`" /LD `"$src`" /link /NOLOGO /DEF:`"$def`" /OUT:`"$dll`" /IMPLIB:`"$obj\MySpaceAudio.lib`" windowsapp.lib"
cmd /c $cmd
if ($LASTEXITCODE -ne 0) { throw "MySpaceAudio.dll failed to build" }
Write-Host "Built $dll"
