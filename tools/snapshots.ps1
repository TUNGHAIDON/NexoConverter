# Renders screenshots of every page of the app (NexoConverter.exe --render-snapshots) with temporary data:
# the real settings, history and output folders are not touched.
#
#   powershell -File tools\snapshots.ps1
#   powershell -File tools\snapshots.ps1 -Sample "D:\packs\ItemsAdder" -Loose "D:\packs\loose_set" -Log "D:\latest.log"
#   powershell -File tools\snapshots.ps1 -NoBuild -Out C:\temp\shots
#
# -Sample  pack scanned and converted on Quick convert (default: env NEXOCONV_SAMPLE)
# -Loose   folder of loose model .json + .png for the 32-loose-* shots (default: env NEXOCONV_SNAPSHOT_LOOSE)
# -Log     a server latest.log for the Pack check > Server log shots (default: env NEXOCONV_SNAPSHOT_LOG)
# -Out     where the PNGs go (default: <repo>\..\snapshots\<date-time>)
# Prints the render report and the list of PNGs; exit code 1 when the app did not finish. Keep this file ASCII.

param(
    [string]$Sample = $env:NEXOCONV_SAMPLE,
    [string]$Loose = $env:NEXOCONV_SNAPSHOT_LOOSE,
    [string]$Log = $env:NEXOCONV_SNAPSHOT_LOG,
    [string]$Out = '',
    [int]$TimeoutSeconds = 600,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$sdk = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk'
if (Test-Path $sdk) { $env:PATH = "$sdk;$env:PATH" }
$env:DOTNET_NOLOGO = '1'
if ($Out -eq '') { $Out = Join-Path (Split-Path -Parent $repo) ('snapshots\' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force $Out | Out-Null

if (-not $NoBuild) {
    Write-Host '== build app' -ForegroundColor Cyan
    & dotnet build (Join-Path $repo 'App\NexoConverter.App.csproj') -v q --nologo | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'App build failed' }
}
$exe = Join-Path $repo 'App\bin\Debug\net8.0-windows\NexoConverter.exe'
if (-not (Test-Path $exe)) { throw "App not built: $exe" }

$argList = @('--render-snapshots', "`"$Out`"")
if ($Sample) {
    if (-not (Test-Path -LiteralPath $Sample)) { throw "Sample not found: $Sample" }
    $argList += @('--sample', "`"$Sample`"")
} else { Write-Host 'No -Sample: the Quick convert scan/convert shots are skipped' -ForegroundColor Yellow }
# the app reads these two from the environment
if ($Loose) { if (-not (Test-Path -LiteralPath $Loose)) { throw "Loose folder not found: $Loose" }; $env:NEXOCONV_SNAPSHOT_LOOSE = $Loose }
else { Remove-Item Env:NEXOCONV_SNAPSHOT_LOOSE -ErrorAction SilentlyContinue }
if ($Log) { if (-not (Test-Path -LiteralPath $Log)) { throw "Log not found: $Log" }; $env:NEXOCONV_SNAPSHOT_LOG = $Log }
else { Remove-Item Env:NEXOCONV_SNAPSHOT_LOG -ErrorAction SilentlyContinue }

Write-Host "== render -> $Out" -ForegroundColor Cyan
$p = Start-Process -FilePath $exe -ArgumentList $argList -PassThru
if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
    try { $p.Kill() } catch { }
    Write-Host "The app did not finish within $TimeoutSeconds s" -ForegroundColor Red
    exit 1
}
$report = Join-Path $Out 'render-report.txt'
if (Test-Path $report) { Get-Content $report -Encoding UTF8 | Where-Object { $_ -notmatch '^rendered ' } | ForEach-Object { Write-Host "  $_" } }
$pngs = @(Get-ChildItem $Out -Filter *.png | Sort-Object Name)
Write-Host ("{0} screenshot(s):" -f $pngs.Count) -ForegroundColor Green
$pngs | ForEach-Object { Write-Host "  $($_.Name)" }
if ($pngs.Count -eq 0) { exit 1 }
exit 0
