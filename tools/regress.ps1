# Local regression check on real packs (copyrighted, so neither the packs nor the results go to GitHub).
#
#   powershell -File tools\regress.ps1            compare every case with its recorded baseline
#   powershell -File tools\regress.ps1 -Record    (re)record the baselines from the current code
#   powershell -File tools\regress.ps1 -Only pixelmine-ia-literal
#
# Cases come from a JSON file outside the repo (default: <repo>\..\regress\cases.json):
#   [ { "name": "pixelmine-ia-literal", "input": "C:\\...\\PixelMine\\ItemsAdder", "args": "--literal",
#       "java": true } ]
# A baseline is a text list "<sha256>  <relative path>" of every file in the output Nexo folder.
# "java": true also converts the input with the Java reference (NexoConverter.jar --literal) and requires
# the app output to be byte-identical to it.
# A case whose input folder does not exist on this machine is reported as SKIP and does not fail the run.
# Keep this file ASCII: Windows PowerShell 5.1 reads files without BOM as ANSI.

param(
    [switch]$Record,
    [string]$Only = '',
    [string]$Cases = '',
    [string]$JavaJar = '',
    # cases with "nexo": true run Nexo's own converter on a local Minecraft test server (nexoconv --reference):
    # -AcceptEula means you accept the Minecraft EULA (https://aka.ms/MinecraftEULA); without it those checks are skipped
    [switch]$AcceptEula,
    [string]$NexoJar = '',
    [string]$ReferenceWork = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$regressDir = Join-Path (Split-Path -Parent $repo) 'regress'
if ($Cases -eq '') { $Cases = Join-Path $regressDir 'cases.json' }
if ($JavaJar -eq '') { $JavaJar = Join-Path $env:USERPROFILE 'Desktop\Nexo Converter v1.0 Jar\NexoConverter.jar' }
if ($NexoJar -eq '') { $NexoJar = Join-Path (Split-Path -Parent $repo) 'nexo\nexo-1.19.1.jar' }
if ($ReferenceWork -eq '') { $ReferenceWork = Join-Path $env:LOCALAPPDATA 'NexoConverter\reference' }
if (-not (Test-Path $Cases)) { throw "Cases file not found: $Cases" }
$baselineDir = Join-Path $regressDir 'baseline'
$work = Join-Path $regressDir 'out'
New-Item -ItemType Directory -Force $baselineDir, $work | Out-Null

$sdk = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk'
if (Test-Path $sdk) { $env:PATH = "$sdk;$env:PATH" }

Write-Host 'Building CLI...'
$cliOut = Join-Path $work '_cli'
& dotnet build (Join-Path $repo 'Cli\NexoConverter.Cli.csproj') -c Release -o $cliOut --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'CLI build failed' }
$cli = Join-Path $cliOut 'nexoconv.exe'

function Get-TreeList([string]$dir) {
    $lines = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path $dir)) { return $lines }
    $root = (Resolve-Path $dir).Path.TrimEnd('\') + '\'
    Get-ChildItem $dir -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($root.Length).Replace('\', '/')
        if ($rel.StartsWith('.nexoconverter/')) { return }  # app metadata (manifest), compared separately
        $h = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
        $lines.Add("$h  $rel")
    }
    $sorted = $lines.ToArray()
    [Array]::Sort($sorted, [StringComparer]::Ordinal)
    return ,$sorted
}

function Compare-Lists([string[]]$expected, [string[]]$actual) {
    $e = @{}; foreach ($l in $expected) { $e[$l.Substring(66)] = $l.Substring(0, 64) }
    $a = @{}; foreach ($l in $actual) { $a[$l.Substring(66)] = $l.Substring(0, 64) }
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($k in $e.Keys) { if (-not $a.ContainsKey($k)) { $out.Add("missing  $k") } elseif ($a[$k] -ne $e[$k]) { $out.Add("changed  $k") } }
    foreach ($k in $a.Keys) { if (-not $e.ContainsKey($k)) { $out.Add("extra    $k") } }
    $arr = $out.ToArray(); [Array]::Sort($arr, [StringComparer]::Ordinal)
    return ,$arr
}

$list = Get-Content $Cases -Raw | ConvertFrom-Json
$failed = 0
$skipped = 0
foreach ($c in $list) {
    if ($Only -ne '' -and $c.name -ne $Only) { continue }
    if (-not (Test-Path -LiteralPath $c.input)) {
        $skipped++
        Write-Host ('SKIP {0,-32} input not found: {1}' -f $c.name, $c.input) -ForegroundColor DarkYellow
        continue
    }
    $out = Join-Path $work $c.name
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    $caseArgs = @()
    if ($c.args) { $caseArgs = $c.args -split ' ' | Where-Object { $_ -ne '' } }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $all = @($c.input, $out) + $caseArgs
    $ErrorActionPreference = 'Continue'
    $log = & $cli $all 2>&1 | ForEach-Object { "$_" } | Out-String
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $summary = ($log -split "`n" | Where-Object { $_ -match '^written=' } | Select-Object -Last 1)
    $nexo = Join-Path $out 'Nexo'
    $tree = Get-TreeList $nexo
    $line = '{0,-32} exit={1} files={2,5} {3,6:n1}s  {4}' -f $c.name, $code, $tree.Count, $sw.Elapsed.TotalSeconds, ($summary -replace '\s+$', '')
    $baseline = Join-Path $baselineDir ($c.name + '.txt')
    $problems = New-Object System.Collections.Generic.List[string]
    if ($code -ne 0 -and $code -ne 3) { $problems.Add("CLI failed (exit $code)") }

    if ($Record) {
        [IO.File]::WriteAllLines($baseline, $tree)
        Set-Content -Path (Join-Path $baselineDir ($c.name + '.log')) -Value $log -Encoding UTF8
        Write-Host "REC  $line"
    } elseif (-not (Test-Path $baseline)) {
        $problems.Add('no baseline (run with -Record)')
    } else {
        $diff = Compare-Lists ([IO.File]::ReadAllLines($baseline)) $tree
        foreach ($d in $diff) { $problems.Add($d) }
    }

    if ($c.nexo) {
        if (-not $AcceptEula) { $line += '  [nexo: skipped, needs -AcceptEula]' }
        elseif (-not (Test-Path $NexoJar)) { $problems.Add("nexo.jar not found: $NexoJar") }
        else {
            $ErrorActionPreference = 'Continue'
            $rlog = & $cli @('--reference', $c.input, '--jar', $NexoJar, '--accept-eula', '--work', $ReferenceWork) 2>&1 | ForEach-Object { "$_" } | Out-String
            $rcode = $LASTEXITCODE
            $ErrorActionPreference = 'Stop'
            Set-Content -Path (Join-Path $work ($c.name + '.reference.txt')) -Value $rlog -Encoding UTF8
            if ($rcode -eq 0) { $line += '  [= nexo]' }
            else {
                $problems.Add("vs nexo (exit $rcode), see $(Join-Path $work ($c.name + '.reference.txt'))")
                $rlog -split "`n" | Where-Object { $_ -match '^\s+(Different|OnlyApp|OnlyReference)\s' } | Select-Object -First 20 |
                    ForEach-Object { $problems.Add('vs nexo: ' + $_.Trim()) }
            }
        }
    }

    if ($c.java) {
        if (-not (Test-Path $JavaJar)) { $problems.Add("java reference jar not found: $JavaJar") }
        else {
            $jout = Join-Path $work ($c.name + '_java')
            if (Test-Path $jout) { Remove-Item $jout -Recurse -Force }
            $jargs = @('-jar', $JavaJar, $c.input, $jout, '--literal')
            if ($c.javaArgs) { $jargs += ($c.javaArgs -split ' ' | Where-Object { $_ -ne '' }) }
            $ErrorActionPreference = 'Continue'
            & java $jargs 2>&1 | Out-Null
            $ErrorActionPreference = 'Stop'
            $jdiff = Compare-Lists (Get-TreeList (Join-Path $jout 'Nexo')) $tree
            foreach ($d in $jdiff) { $problems.Add("vs java: $d") }
            if ($jdiff.Count -eq 0) { $line += '  [= java]' }
        }
    }

    if (-not $Record) {
        if ($problems.Count -eq 0) { Write-Host "OK   $line" -ForegroundColor Green }
        else {
            $failed++
            Write-Host "FAIL $line" -ForegroundColor Red
            $problems | Select-Object -First 40 | ForEach-Object { Write-Host "       $_" }
            if ($problems.Count -gt 40) { Write-Host "       ... $($problems.Count - 40) more" }
        }
    } elseif ($problems.Count -gt 0) {
        $problems | ForEach-Object { Write-Host "       $_" -ForegroundColor Yellow }
    }
}
if ($Record) { Write-Host "Baselines written to $baselineDir"; exit 0 }
if ($failed -gt 0) { Write-Host "$failed case(s) differ" -ForegroundColor Red; exit 1 }
if ($skipped -gt 0) { Write-Host "All cases that could run match their baselines ($skipped skipped: input not found)" -ForegroundColor Green; exit 0 }
Write-Host 'All cases match their baselines' -ForegroundColor Green
exit 0
