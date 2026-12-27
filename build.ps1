param([string]$OutputPath = (Join-Path $PSScriptRoot 'LapDance.exe'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'Не найден компилятор C# из .NET Framework 4.x.'
}

$target = [IO.Path]::GetFullPath($OutputPath)
$sources = @('LapData.cs', 'CircuitReplay.cs', 'RbrReplay.cs', 'NgpTelemetry.cs', 'IbtLap.cs', 'IbtFile.cs', 'IbtRecording.cs', 'TrackElevation.cs', 'NavarraMap.cs', 'OfficialTrackMaps.cs', 'TrackDiagram.cs', 'Preferences.cs', 'Palette.cs', 'Chrome.cs', 'RasterSurface.cs', 'Views.cs', 'ChartView.cs', 'RaceReplay.cs', 'ReplayView3D.cs', 'RaceForm.cs', 'ReleaseCheck.cs', 'WindowsUpdater.cs', 'SettingsForm.cs', 'FaqPage.cs', 'LiveTelemetry.cs', 'PedalCoach.cs', 'LiveShare.cs', 'LivePanel.cs', 'MainForm.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$manifest = Join-Path $PSScriptRoot 'app.manifest'
$icon = Join-Path $PSScriptRoot 'lapdance.ico'
$axis = Join-Path $PSScriptRoot 'maps\navarra-speedlong.axis'
$surface = Join-Path $PSScriptRoot 'maps\navarra-speedlong.surface'
$diagram = Join-Path $PSScriptRoot 'maps\navarra-speedlong.diagram'
$trackMaps = Join-Path $PSScriptRoot 'maps\iracing-maps.zip'
& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll `
    "/win32manifest:$manifest" "/win32icon:$icon" "/resource:$axis,LapDance.Navarra.Axis" `
    "/resource:$surface,LapDance.Navarra.Surface" "/resource:$diagram,LapDance.Navarra.Diagram" `
    "/resource:$trackMaps,LapDance.IRacing.TrackMaps" "/resource:$PSScriptRoot/maps/iracing-map-sources.json,LapDance.IRacing.TrackIndex" "/resource:$PSScriptRoot/docs/help/faq.json,LapDance.Faq" "/out:$target" @sources
if ($LASTEXITCODE -ne 0) { throw "Компилятор завершился с кодом $LASTEXITCODE." }
$checksum = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$target.sha256" -Value $checksum -Encoding ASCII
Get-Item -LiteralPath $target
