param([Parameter(Mandatory=$true)][string]$OutputPath)

$ErrorActionPreference = 'Stop'
$target = [IO.Path]::GetFullPath($OutputPath)
$stage = Split-Path -Parent $target
$null = New-Item -ItemType Directory -Force -Path $stage
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $locator)) { throw 'The OpenXR build requires Visual Studio C++ Build Tools.' }
$installation = & $locator -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$installation) { throw 'The OpenXR build requires the Visual Studio x64 compiler and a Windows SDK.' }
$vcvars = Join-Path $installation 'VC/Auxiliary/Build/vcvars64.bat'
$kitRoot = (Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -Name KitsRoot10)
$winrt = Get-ChildItem -LiteralPath (Join-Path $kitRoot 'Include') -Directory | Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'cppwinrt' } |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'winrt/Windows.Graphics.Capture.h') } | Select-Object -First 1
if (!$winrt) { throw 'A Windows SDK with the C++/WinRT Graphics Capture headers is required.' }

# Pin the upstream Khronos SDK headers. They are build-time dependencies only.
$tag = 'release-1.1.54'
$sdk = Join-Path $stage $tag
$headers = Join-Path $sdk 'openxr'
$null = New-Item -ItemType Directory -Force -Path $headers
foreach ($name in 'openxr.h','openxr_platform.h','openxr_platform_defines.h','openxr_loader_negotiation.h') {
    $file = Join-Path $headers $name
    if (!(Test-Path -LiteralPath $file)) {
        Invoke-WebRequest -Uri "https://raw.githubusercontent.com/KhronosGroup/OpenXR-SDK/$tag/include/openxr/$name" -OutFile "$file.download"
        Move-Item -LiteralPath "$file.download" -Destination $file
    }
}

Push-Location -LiteralPath $stage
try {
    $source = Join-Path $PSScriptRoot 'Layer.cpp'
    $captureSource = Join-Path $PSScriptRoot 'WindowCapture.cpp'
    $captureTarget = Join-Path $stage 'LapDance.WindowCapture.dll'
    # Keep Visual Studio's environment and the compiler in the same cmd process.
    $nativeCommand = 'call "' + $vcvars + '" && cl /nologo /LD /std:c++17 /EHsc /MT /O2 /W4 /I"' + $sdk + '" "' + $source + '" /link /OUT:"' + $target + '" d3d11.lib'
    $nativeCommand += ' && cl /nologo /LD /std:c++17 /EHsc /MT /O2 /W4 /I"' + $winrt + '" "' + $captureSource +
        '" /link /OUT:"' + $captureTarget + '" d3d11.lib dwmapi.lib user32.lib windowsapp.lib'
    & $env:ComSpec /d /c $nativeCommand
    if ($LASTEXITCODE -ne 0) { throw 'The OpenXR layer build failed.' }
} finally { Pop-Location }
