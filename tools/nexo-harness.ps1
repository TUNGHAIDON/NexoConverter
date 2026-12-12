# Runs Nexo's OWN converter (inside a real nexo.jar) on a local, offline Paper test server and collects what it
# produced. Used to check the app's --literal output against any Nexo version.
#
#   powershell -File tools\nexo-harness.ps1 -NexoJar <nexo.jar> -Plugin ItemsAdder -Source <plugins\ItemsAdder> -Out <dir> -AcceptEula
#
# -AcceptEula  required: writes eula=true, i.e. YOU accept the Minecraft EULA (https://aka.ms/MinecraftEULA).
# -Work        server folder, reused between runs (default %LOCALAPPDATA%\NexoConverter\harness\<paper version>).
# The first run downloads Paper (fill.papermc.io, SHA-256 checked); Paper downloads the Mojang server and Nexo
# downloads its libraries from Maven. Needs Java 21+ (JAVA_HOME, PATH or -Java).
#
# How it works: Nexo converts plugins/Nexo/converter/<Plugin> while it enables. Everything under plugins/Nexo that
# is new or changed after that start (except caches) is the converter's output and is copied to <Out>\Nexo.
# CustomArmor.auto_assign_settings is switched off so Nexo does not also edit item files while loading them.
# converter.yml is Nexo's full default file with the converter's changes merged in.
# Keep this file ASCII: Windows PowerShell 5.1 reads files without BOM as ANSI.

param(
    [Parameter(Mandatory = $true)][string]$NexoJar,
    [Parameter(Mandatory = $true)][ValidateSet('ItemsAdder', 'Oraxen')][string]$Plugin,
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Out,
    [switch]$AcceptEula,
    [string]$PaperVersion = '1.21.11',
    [string]$Work = '',
    [string]$Java = '',
    [int]$TimeoutSec = 600
)
$ErrorActionPreference = 'Stop'
if (-not $AcceptEula) { throw 'Pass -AcceptEula to accept the Minecraft EULA (https://aka.ms/MinecraftEULA); the test server cannot start otherwise.' }
if (-not (Test-Path $NexoJar)) { throw "nexo.jar not found: $NexoJar" }
if (-not (Test-Path $Source)) { throw "Source folder not found: $Source" }
if ($Work -eq '') { $Work = Join-Path $env:LOCALAPPDATA "NexoConverter\harness\$PaperVersion" }
if ($Java -eq '') {
    if ($env:JAVA_HOME -and (Test-Path (Join-Path $env:JAVA_HOME 'bin\java.exe'))) { $Java = Join-Path $env:JAVA_HOME 'bin\java.exe' }
    else { $Java = (Get-Command java -ErrorAction Stop).Source }
}
New-Item -ItemType Directory -Force $Work | Out-Null
$plugins = Join-Path $Work 'plugins'
$nexo = Join-Path $plugins 'Nexo'
New-Item -ItemType Directory -Force $plugins | Out-Null

# ---- Paper
$paper = Join-Path $Work 'paper.jar'
if (-not (Test-Path $paper)) {
    Write-Host "Downloading Paper $PaperVersion ..."
    $build = Invoke-RestMethod "https://fill.papermc.io/v3/projects/paper/versions/$PaperVersion/builds/latest"
    $dl = $build.downloads.'server:default'
    Invoke-WebRequest $dl.url -OutFile "$paper.part" -UseBasicParsing
    $h = (Get-FileHash "$paper.part" -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($h -ne $dl.checksums.sha256) { Remove-Item "$paper.part"; throw "Paper SHA-256 mismatch" }
    Move-Item "$paper.part" $paper
}
Set-Content (Join-Path $Work 'eula.txt') 'eula=true' -Encoding ASCII
$props = @('online-mode=false', 'server-ip=127.0.0.1', 'server-port=25599', 'level-type=minecraft\:flat',
    'generate-structures=false', 'spawn-protection=0', 'view-distance=2', 'simulation-distance=2', 'enable-query=false', 'enable-rcon=false')
Set-Content (Join-Path $Work 'server.properties') $props -Encoding ASCII

# ---- the Nexo version under test (any other nexo*.jar is removed)
Get-ChildItem $plugins -Filter 'nexo*.jar' | Remove-Item -Force
Copy-Item $NexoJar (Join-Path $plugins (Split-Path $NexoJar -Leaf))

function Start-TestServer {
    $logs = Join-Path $Work 'logs'
    if (Test-Path $logs) { Remove-Item $logs -Recurse -Force }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Java
    $psi.Arguments = '-Xmx2G -jar paper.jar --nogui'
    $psi.WorkingDirectory = $Work
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $p.BeginOutputReadLine(); $p.BeginErrorReadLine()
    $log = Join-Path $logs 'latest.log'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        if ($p.HasExited) { throw "Test server exited early (code $($p.ExitCode)); see $log" }
        if ($sw.Elapsed.TotalSeconds -gt $TimeoutSec) { $p.Kill(); throw "Test server did not start within $TimeoutSec s; see $log" }
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'Done \(' -Quiet)) { break }
        Start-Sleep -Milliseconds 500
    }
    Start-Sleep -Seconds 5   # let Nexo's async pack generation settle
    $p.StandardInput.WriteLine('stop')
    if (-not $p.WaitForExit(120000)) { $p.Kill() }
    return $log
}

function Get-Snapshot([string]$dir) {
    $map = @{}
    if (-not (Test-Path $dir)) { return $map }
    $root = (Resolve-Path $dir).Path.TrimEnd('\') + '\'
    Get-ChildItem $dir -Recurse -File | ForEach-Object {
        $map[$_.FullName.Substring($root.Length).Replace('\', '/')] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
    return $map
}

# ---- first start: Nexo writes its default configs
if (-not (Test-Path (Join-Path $nexo 'settings.yml'))) {
    Write-Host 'First start: creating Nexo default files ...'
    Start-TestServer | Out-Null
}
# no load-time edits of item files (equippable auto-assign), so the files are exactly what the converter wrote
$settings = Join-Path $nexo 'settings.yml'
(Get-Content $settings) -replace '^  auto_assign_settings: true', '  auto_assign_settings: false' | Set-Content $settings -Encoding UTF8

# ---- reset what earlier conversions left, then convert
foreach ($d in @('items\itemsadder', 'items\oraxen_items', 'glyphs\itemsadder', 'glyphs\oraxen_glyphs', 'pack\external_packs\ItemsAdder',
                 'pack\external_packs\Oraxen', 'converter', 'converter.yml', 'recipes')) {
    $p = Join-Path $nexo $d
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}
Write-Host 'Preparing Nexo defaults ...'
Start-TestServer | Out-Null
$before = Get-Snapshot $nexo
$target = Join-Path $nexo "converter\$Plugin"
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
Copy-Item $Source $target -Recurse
Write-Host "Converting with $(Split-Path $NexoJar -Leaf) ..."
$log = Start-TestServer
$lines = Select-String -Path $log -Pattern 'conversion of|Nexo \|.*(ERROR|Failed|Exception)' | ForEach-Object { $_.Line }
$lines | ForEach-Object { Write-Host "  $_" }
if (-not ($lines -match 'Finished conversion')) { throw "Nexo did not finish a conversion; see $log" }

# ---- collect new/changed files
$after = Get-Snapshot $nexo
$dest = Join-Path $Out 'Nexo'
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
$n = 0
foreach ($rel in $after.Keys) {
    if ($rel.StartsWith('converter/') -or $rel.StartsWith('pack/.deobfCachedPacks/') -or $rel -eq 'pack/pack.zip') { continue }
    if ($before.ContainsKey($rel) -and $before[$rel] -eq $after[$rel]) { continue }
    $to = Join-Path $dest $rel
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    Copy-Item (Join-Path $nexo $rel) $to
    $n++
}
Copy-Item $log (Join-Path $Out 'server.log') -Force
Write-Host "Collected $n file(s) in $dest"
