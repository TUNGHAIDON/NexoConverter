# One command for the checks done before every hand-over and release:
#   1. build the whole solution (Debug) and require 0 warnings
#   2. run the unit tests
#   3. run tools\regress.ps1 (real packs, outside the repo; cases whose input is missing are skipped)
#
#   powershell -File tools\check.ps1              all three
#   powershell -File tools\check.ps1 -NoRegress   build + tests only (e.g. on a machine without the packs)
#   powershell -File tools\check.ps1 -AllowWarnings
#
# Exit code 0 only when every step passed. Keep this file ASCII.

param(
    [switch]$NoRegress,
    [switch]$AllowWarnings
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$sdk = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk'
if (Test-Path $sdk) { $env:PATH = "$sdk;$env:PATH" }
$env:DOTNET_NOLOGO = '1'
$results = New-Object System.Collections.Generic.List[object]
function Add-Result([string]$step, [bool]$ok, [string]$detail) {
    $results.Add([pscustomobject]@{ Step = $step; Result = $(if ($ok) { 'OK' } else { 'FAIL' }); Detail = $detail })
}

# ---- 1. build
Write-Host '== build' -ForegroundColor Cyan
$ErrorActionPreference = 'Continue'
$buildLog = & dotnet build (Join-Path $repo 'NexoConverter.sln') -v q --nologo 2>&1 | ForEach-Object { "$_" }
$buildCode = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
# the same warning is printed once per project that builds the file: count distinct lines
$warnings = @($buildLog | Where-Object { $_ -match ': warning [A-Z]+\d+' } | Sort-Object -Unique)
$errors = @($buildLog | Where-Object { $_ -match ': error [A-Z]+\d+' } | Sort-Object -Unique)
$warnings | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
$errors | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
$buildOk = ($buildCode -eq 0) -and ($AllowWarnings -or $warnings.Count -eq 0)
Add-Result 'build' $buildOk ("{0} error(s), {1} warning(s)" -f $errors.Count, $warnings.Count)

# ---- 2. tests
if ($buildCode -eq 0) {
    Write-Host '== tests' -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    $testLog = & dotnet test (Join-Path $repo 'Tests') --no-build -v q --nologo 2>&1 | ForEach-Object { "$_" }
    $testCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $testLog | Where-Object { $_ -match '\[FAIL\]|^\s+(Assert|Expected|Actual)' } | Select-Object -First 40 | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    $summary = ($testLog | Where-Object { $_ -match '(Passed|Failed)!' } | Select-Object -Last 1)
    if (-not $summary) { $summary = "exit $testCode" }
    Add-Result 'tests' ($testCode -eq 0) ($summary.Trim() -replace '\s+-\s+NexoConverter.*$', '')
} else {
    Add-Result 'tests' $false 'not run: build failed'
}

# ---- 3. regression on real packs
if (-not $NoRegress) {
    Write-Host '== regress' -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    $regLog = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'regress.ps1') 2>&1 | ForEach-Object { "$_" }
    $regCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $regLog | ForEach-Object { Write-Host "  $_" }
    $ok = @($regLog | Where-Object { $_ -match '^OK ' }).Count
    $skip = @($regLog | Where-Object { $_ -match '^SKIP ' }).Count
    $fail = @($regLog | Where-Object { $_ -match '^FAIL ' }).Count
    Add-Result 'regress' ($regCode -eq 0) ("{0} ok, {1} failed, {2} skipped" -f $ok, $fail, $skip)
}

Write-Host ''
$results | Format-Table -AutoSize | Out-String | Write-Host
if (@($results | Where-Object { $_.Result -ne 'OK' }).Count -gt 0) { Write-Host 'CHECK FAILED' -ForegroundColor Red; exit 1 }
Write-Host 'ALL CHECKS PASSED' -ForegroundColor Green
exit 0
