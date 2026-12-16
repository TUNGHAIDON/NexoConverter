# Publishes a release the way it has always been done by hand:
#   1. checks: on main, tag free, gh signed in, release notes have the structure the app's update dialog reads
#   2. <Version> in Directory.Build.props -> X.Y.Z
#   3. tools\check.ps1 (build with 0 warnings, tests, regress)
#   4. commit everything, tag vX.Y.Z, push main + tag
#   5. waits for the Release workflow (GitHub Actions)
#   6. verifies the release: not a draft, Setup + Portable + .sha256 present, SHA-256 match, exe version = X.Y.Z,
#      releases/latest = vX.Y.Z
#   7. sets the bilingual release notes (+ "Full Changelog" link to the previous tag)
#
#   powershell -File tools\release.ps1 -Version 3.4.0 -NotesFile ..\notes-3.4.0.md -Message "Nexo Converter 3.4.0: ..."
#   powershell -File tools\release.ps1 -Version 3.4.0 -NotesFile ..\notes-3.4.0.md -DryRun     steps 1 only, changes nothing
#   powershell -File tools\release.ps1 -Version 3.3.0 -VerifyOnly [-NotesFile ...]             steps 6 (+7) for a published tag
#
# Release notes file (UTF-8), for example:
#   ## Tieng Viet            (with Vietnamese diacritics)
#   ### Tinh nang moi / ### Sua loi
#   - ...
#   ## English
#   ### New / ### Fixes
#   - ...
# -Message: commit message (several lines allowed with `n); default "Nexo Converter X.Y.Z".
# Keep this file ASCII.

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$NotesFile = '',
    [string]$Message = '',
    [switch]$DryRun,
    [switch]$VerifyOnly,
    [switch]$SkipChecks,
    [int]$WorkflowTimeoutMinutes = 60
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo   # gh finds the GitHub repository from the current folder
$tag = "v$Version"
$props = Join-Path $repo 'Directory.Build.props'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 3.4.0, got '$Version'" }

function Step([string]$t) { Write-Host "== $t" -ForegroundColor Cyan }
function Fail([string]$t) { Write-Host "RELEASE STOPPED: $t" -ForegroundColor Red; exit 1 }
function Run-Native([string]$exe, [string[]]$argv) {
    $ErrorActionPreference = 'Continue'
    $out = & $exe @argv 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    return [pscustomobject]@{ Code = $code; Out = ($out -join "`n") }
}
function Invoke-Git([string[]]$argv) { Run-Native 'git.exe' (@('-C', $repo) + $argv) }

# ------------------------------------------------------------------ release notes
function Get-Notes {
    if ($NotesFile -eq '') { return $null }
    if (-not (Test-Path -LiteralPath $NotesFile)) { Fail "notes file not found: $NotesFile" }
    $text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $NotesFile).Path)
    # the update dialog splits the notes at "## Tieng Viet" / "## English" and lists the "### ..." sections
    if ($text -notmatch '(?m)^## Ti.ng Vi.t\s*$') { Fail 'notes: missing the "## Tieng Viet" heading (with diacritics)' }
    if ($text -notmatch '(?m)^## English\s*$') { Fail 'notes: missing the "## English" heading' }
    $vi = $text.IndexOf('## Ti'); $en = $text.IndexOf('## English')
    if ($vi -gt $en) { Fail 'notes: the Vietnamese part must come before the English part' }
    if ($text.Substring($vi, $en - $vi) -notmatch '(?m)^### ') { Fail 'notes: the Vietnamese part has no "### ..." section' }
    if ($text.Substring($en) -notmatch '(?m)^### ') { Fail 'notes: the English part has no "### ..." section' }
    if ($text -notmatch 'Full Changelog') {
        $prev = Invoke-Git @('describe', '--tags', '--abbrev=0', "$tag^")
        if ($prev.Code -ne 0) { $prev = Invoke-Git @('describe', '--tags', '--abbrev=0') }
        $prevTag = $prev.Out.Trim()
        if ($prev.Code -eq 0 -and $prevTag -ne '' -and $prevTag -ne $tag) {
            $remote = (Invoke-Git @('remote', 'get-url', 'origin')).Out.Trim() -replace '\.git$', ''
            $text = $text.TrimEnd() + "`n`n**Full Changelog**: $remote/compare/$prevTag...$tag`n"
        }
    }
    return $text
}

function Set-Notes([string]$text) {
    if ([string]::IsNullOrWhiteSpace($text)) { Write-Host 'No -NotesFile: release notes left as they are' -ForegroundColor Yellow; return }
    Step 'release notes'
    $tmp = Join-Path $env:TEMP "nexoconv-notes-$Version.md"
    [IO.File]::WriteAllText($tmp, $text, (New-Object Text.UTF8Encoding($false)))
    $r = Run-Native 'gh' @('release', 'edit', $tag, '--notes-file', $tmp)
    Remove-Item $tmp -ErrorAction SilentlyContinue
    if ($r.Code -ne 0) { Fail "gh release edit failed: $($r.Out)" }
    Write-Host '  notes updated'
}

# ------------------------------------------------------------------ verify a published release
function Verify-Release {
    Step "verify release $tag"
    $r = Run-Native 'gh' @('release', 'view', $tag, '--json', 'isDraft,isPrerelease,assets')
    if ($r.Code -ne 0) { Fail "release $tag not found: $($r.Out)" }
    $rel = $r.Out | ConvertFrom-Json
    if ($rel.isDraft) { Fail "$tag is still a draft" }
    $names = @($rel.assets | ForEach-Object { $_.name })
    $expected = @("NexoConverter-Setup-$Version.exe", "NexoConverter-Portable-$Version.exe")
    foreach ($n in $expected + ($expected | ForEach-Object { "$_.sha256" })) {
        if ($names -notcontains $n) { Fail "asset missing: $n (have: $($names -join ', '))" }
    }
    $dl = Join-Path $env:TEMP "nexoconv-release-$Version"
    if (Test-Path $dl) { Remove-Item $dl -Recurse -Force }
    New-Item -ItemType Directory $dl | Out-Null
    $d = Run-Native 'gh' @('release', 'download', $tag, '-D', $dl)
    if ($d.Code -ne 0) { Fail "download failed: $($d.Out)" }
    foreach ($n in $expected) {
        $file = Join-Path $dl $n
        $want = ((Get-Content (Join-Path $dl "$n.sha256") -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
        $have = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($want -ne $have) { Fail "SHA-256 mismatch for $n" }
        Write-Host ("  {0,-40} {1,6:n1} MB  SHA-256 OK" -f $n, ((Get-Item $file).Length / 1MB))
    }
    $fv = (Get-Item (Join-Path $dl $expected[1])).VersionInfo.FileVersion
    if (-not $fv -or -not $fv.StartsWith($Version)) { Fail "portable exe has version '$fv', expected $Version" }
    Write-Host "  exe version $fv"
    $latest = Run-Native 'gh' @('api', 'repos/{owner}/{repo}/releases/latest', '-q', '.tag_name')
    if ($latest.Out.Trim() -ne $tag) { Fail "releases/latest is '$($latest.Out.Trim())', expected $tag" }
    Write-Host "  releases/latest = $tag"
    Remove-Item $dl -Recurse -Force -ErrorAction SilentlyContinue
}

# ------------------------------------------------------------------ main
Step 'preconditions'
if ((Run-Native 'gh' @('auth', 'status')).Code -ne 0) { Fail 'gh is not signed in (gh auth login)' }
$notes = Get-Notes
if ($VerifyOnly) {
    Verify-Release
    Set-Notes $notes
    Write-Host "RELEASE $tag VERIFIED" -ForegroundColor Green
    exit 0
}
if ($NotesFile -eq '') { Fail 'a new release needs -NotesFile' }
$branch = (Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD')).Out.Trim()
if ($branch -ne 'main') { Fail "not on main (on '$branch')" }
if ((Invoke-Git @('rev-parse', '-q', '--verify', "refs/tags/$tag")).Code -eq 0) { Fail "tag $tag already exists locally" }
if ((Invoke-Git @('ls-remote', '--tags', 'origin', "refs/tags/$tag")).Out.Trim() -ne '') { Fail "tag $tag already exists on origin" }
$propsText = [IO.File]::ReadAllText($props)
$m = [regex]::Match($propsText, '<Version>([^<]+)</Version>')
if (-not $m.Success) { Fail 'no <Version> in Directory.Build.props' }
$current = $m.Groups[1].Value
if ([version]$Version -le [version]$current -and $current -ne $Version) { Fail "version $Version is not above the current $current" }
$status = (Invoke-Git @('status', '--short')).Out
Write-Host "  version $current -> $Version, tag $tag"
Write-Host '  changes that will be committed:'
if ($status.Trim() -eq '') { Write-Host '    (none besides the version)' } else { $status -split "`n" | ForEach-Object { Write-Host "    $_" } }
Write-Host '  release notes: structure OK'
if ($DryRun) { Write-Host 'DRY RUN: nothing changed' -ForegroundColor Green; exit 0 }

Step "version $Version"
if ($current -ne $Version) {
    $propsText = $propsText.Substring(0, $m.Index) + "<Version>$Version</Version>" + $propsText.Substring($m.Index + $m.Length)
    [IO.File]::WriteAllText($props, $propsText, (New-Object Text.UTF8Encoding($false)))
}

if (-not $SkipChecks) {
    Step 'checks'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check.ps1')
    if ($LASTEXITCODE -ne 0) { Fail 'checks failed (Directory.Build.props already says the new version; nothing was committed)' }
}

Step 'commit, tag, push'
if ($Message -eq '') { $Message = "Nexo Converter $Version" }
$msgFile = Join-Path $env:TEMP "nexoconv-commit-$Version.txt"
[IO.File]::WriteAllText($msgFile, ($Message -replace '`n', "`n"), (New-Object Text.UTF8Encoding($false)))
foreach ($argv in @(@('add', '-A'), @('commit', '-q', '-F', $msgFile), @('tag', $tag), @('push', 'origin', 'main', $tag))) {
    $r = Invoke-Git $argv
    if ($r.Code -ne 0) { Remove-Item $msgFile -ErrorAction SilentlyContinue; Fail "git $($argv -join ' ') failed: $($r.Out)" }
}
Remove-Item $msgFile -ErrorAction SilentlyContinue
Write-Host "  pushed $((Invoke-Git @('rev-parse', '--short', 'HEAD')).Out.Trim()) + $tag"

Step 'Release workflow'
$runId = $null
for ($i = 0; $i -lt 30 -and -not $runId; $i++) {
    Start-Sleep -Seconds 5
    $l = Run-Native 'gh' @('run', 'list', '--workflow', 'release.yml', '--branch', $tag, '--limit', '1', '--json', 'databaseId', '-q', '.[0].databaseId')
    if ($l.Code -eq 0 -and $l.Out.Trim() -ne '') { $runId = $l.Out.Trim() }
}
if (-not $runId) { Fail "no Release workflow run started for $tag" }
Write-Host "  run $runId, waiting (up to $WorkflowTimeoutMinutes min)..."
$deadline = (Get-Date).AddMinutes($WorkflowTimeoutMinutes)
do {
    Start-Sleep -Seconds 20
    $v = (Run-Native 'gh' @('run', 'view', $runId, '--json', 'status,conclusion')).Out | ConvertFrom-Json
} while ($v.status -ne 'completed' -and (Get-Date) -lt $deadline)
if ($v.status -ne 'completed') { Fail "workflow run $runId still $($v.status) after $WorkflowTimeoutMinutes min" }
if ($v.conclusion -ne 'success') { Fail "workflow run $runId ended with '$($v.conclusion)' (gh run view $runId --log-failed)" }
Write-Host '  workflow succeeded'

Verify-Release
Set-Notes $notes
Write-Host "RELEASE $tag PUBLISHED AND VERIFIED" -ForegroundColor Green
exit 0
