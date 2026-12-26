param(
    [Parameter(Mandatory=$true)][string]$Jdk,
    [Parameter(Mandatory=$true)][string]$AndroidJar,
    [Parameter(Mandatory=$true)][string]$BuildTools,
    [Parameter(Mandatory=$true)][string]$KeyStore,
    [string]$KeyAlias = 'lapdance',
    [string]$OutputPath = (Join-Path $PSScriptRoot 'build/LapDance-Android-1.7.1.apk')
)

$ErrorActionPreference = 'Stop'
if (-not $env:LAPDANCE_SIGNING_PASSWORD) {
    throw 'Supply the APK signing password in LAPDANCE_SIGNING_PASSWORD for this build.'
}

function Invoke-AndroidTool([string]$Tool, [string[]]$Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $Tool -Leaf) returned $LASTEXITCODE." }
}

$java = Join-Path $Jdk 'bin/java.exe'
$javac = Join-Path $Jdk 'bin/javac.exe'
$aapt = Join-Path $BuildTools 'aapt2.exe'
$signer = Join-Path $BuildTools 'lib/apksigner.jar'
$d8 = Join-Path $BuildTools 'lib/d8.jar'
$zipalign = Join-Path $BuildTools 'zipalign.exe'
$output = [IO.Path]::GetFullPath($OutputPath)
$null = New-Item -ItemType Directory -Force -Path (Split-Path $output)
$workspace = (New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot ('build/.stage-' + [Guid]::NewGuid().ToString('N')))).FullName
$classes = (New-Item -ItemType Directory -Path (Join-Path $workspace 'classes')).FullName
$dex = (New-Item -ItemType Directory -Path (Join-Path $workspace 'dex')).FullName
$compiled = Join-Path $workspace 'resources.zip'
$unpacked = Join-Path $workspace 'unsigned.apk'
$aligned = Join-Path $workspace 'aligned.apk'
$assets = (Resolve-Path (Join-Path $PSScriptRoot '../maps')).Path
$helpAssets = (Resolve-Path (Join-Path $PSScriptRoot '../docs/help')).Path
$manifest = Join-Path $workspace 'AndroidManifest.xml'
[xml]$manifestContent = Get-Content (Join-Path $PSScriptRoot 'src/main/AndroidManifest.xml') -Raw
$manifestContent.DocumentElement.SetAttribute('package','io.github.artyom0241.lapdance')
$manifestContent.Save($manifest)
$resources = Join-Path $PSScriptRoot 'src/main/res'
$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'src/main/java') -Recurse -File -Filter '*.java' | Select-Object -ExpandProperty FullName)

Invoke-AndroidTool $aapt @('compile','--dir',$resources,'-o',$compiled)
Invoke-AndroidTool $aapt @('link','-I',$AndroidJar,'--manifest',$manifest,'-A',$assets,'-A',$helpAssets,'-o',$unpacked,$compiled)
Invoke-AndroidTool $javac (@('--release','8','-encoding','UTF-8','-classpath',$AndroidJar,'-d',$classes) + $sources)
$bytecode = @(Get-ChildItem $classes -Recurse -File -Filter '*.class' | Select-Object -ExpandProperty FullName)
Invoke-AndroidTool $java (@('-cp',$d8,'com.android.tools.r8.D8','--release','--min-api','26','--lib',$AndroidJar,'--output',$dex) + $bytecode)

Add-Type -AssemblyName System.IO.Compression.FileSystem
$apk = [IO.Compression.ZipFile]::Open($unpacked,[IO.Compression.ZipArchiveMode]::Update)
try {
    Get-ChildItem $dex -Filter '*.dex' -File | ForEach-Object {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($apk,$_.FullName,$_.Name)
    }
} finally { $apk.Dispose() }

Invoke-AndroidTool $zipalign @('-f','4',$unpacked,$aligned)
Invoke-AndroidTool $java @('-jar',$signer,'sign','--ks',$KeyStore,'--ks-key-alias',$KeyAlias,'--ks-pass','env:LAPDANCE_SIGNING_PASSWORD','--out',$output,$aligned)
Invoke-AndroidTool $java @('-jar',$signer,'verify','--verbose','--print-certs',$output)
Get-Item -LiteralPath $output
