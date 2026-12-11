# Builds dist\NexoConverter-Setup-<version>.exe and dist\NexoConverter-Portable-<version>.exe
#   1. publish.ps1 -> publish-standalone\NexoConverter.exe (self-contained: .NET runtime included)
#   2. compiles Installer\*.cs with the C# compiler that ships with Windows (.NET Framework 4.x, csc.exe),
#      embedding the app, the uninstaller and the logo. No third-party installer tool is needed, and the
#      resulting Setup.exe runs on any Windows 10/11 x64 machine without installing anything first.
# -SkipPublish reuses the existing publish-standalone\NexoConverter.exe.
param([switch]$SkipPublish)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $SkipPublish) { & (Join-Path $root 'publish.ps1') }

$app = Join-Path $root 'publish-standalone\NexoConverter.exe'
if (-not (Test-Path $app)) { throw "Missing $app - run publish.ps1 first" }
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler of .NET Framework 4.x not found: $csc" }

$vi = (Get-Item $app).VersionInfo
$version = ($vi.ProductVersion -split '\+')[0]
$src = Join-Path $root 'Installer'
$obj = Join-Path $src 'obj'
$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $obj, $out | Out-Null

# keep this script ASCII-only: Windows PowerShell 5.1 reads BOM-less scripts as ANSI, so the author name
# is built from code points (T-u grave-ng H-a grave-i D-o acute-n)
$author = 'T' + [char]0x00F9 + 'ng H' + [char]0x00E0 + 'i D' + [char]0x00F3 + 'n'
$copyright = [char]0x00A9 + " 2026 $author " + [char]0x00B7 + ' youtube.com/@TungHaiDon'
$info = @"
using System.Reflection;
[assembly: AssemblyTitle("Nexo Converter Setup")]
[assembly: AssemblyProduct("Nexo Converter")]
[assembly: AssemblyCompany("$author")]
[assembly: AssemblyCopyright("$copyright")]
[assembly: AssemblyDescription("Nexo Converter installer")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyInformationalVersion("$version")]
"@
$infoFile = Join-Path $obj 'AssemblyInfo.cs'
[IO.File]::WriteAllText($infoFile, $info, (New-Object Text.UTF8Encoding $true))

$icon = Join-Path $root 'App\Assets\app.ico'
$logo = Join-Path $root 'App\Assets\logo.png'
$manifest = Join-Path $src 'installer.manifest'
$common = @('/nologo', '/codepage:65001', '/utf8output', '/optimize+', '/target:winexe', '/platform:anycpu',
    "/win32icon:$icon", "/win32manifest:$manifest",
    '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')

Write-Host '== Uninstall.exe' -ForegroundColor Cyan
$uninst = Join-Path $obj 'Uninstall.exe'
& $csc @common "/out:$uninst" (Join-Path $src 'Common.cs') (Join-Path $src 'Uninstall.cs') $infoFile
if ($LASTEXITCODE -ne 0) { throw 'Uninstall.exe build failed' }

# remove installers / portable exes (and their .sha256 files) of other versions so dist\ only holds the current release
$setupName = "NexoConverter-Setup-$version.exe"
$portableName = "NexoConverter-Portable-$version.exe"
$keep = @($setupName, "$setupName.sha256", $portableName, "$portableName.sha256")
$old = @(Get-ChildItem -Path $out -File -Filter 'NexoConverter-*.exe*' |
    Where-Object { $keep -notcontains $_.Name -and $_.Name -match '^NexoConverter-(Setup|Portable)-.+\.exe(\.sha256)?$' })
foreach ($f in $old) {
    Remove-Item -LiteralPath $f.FullName -Force
    Write-Host "removed old $($f.Name)" -ForegroundColor DarkYellow
}
if ($old.Count -eq 0) { Write-Host 'no older installers in dist\' }

Write-Host "== $setupName" -ForegroundColor Cyan
$setup = Join-Path $out $setupName
& $csc @common "/out:$setup" `
    "/resource:$app,payload.NexoConverter.exe" "/resource:$uninst,payload.Uninstall.exe" "/resource:$logo,payload.logo.png" `
    (Join-Path $src 'Common.cs') (Join-Path $src 'Setup.cs') $infoFile
if ($LASTEXITCODE -ne 0) { throw 'Setup.exe build failed' }

# portable build: the same self-contained exe, renamed (the app switches to portable mode by its file name)
Write-Host "== $portableName" -ForegroundColor Cyan
$portable = Join-Path $out $portableName
Copy-Item -LiteralPath $app -Destination $portable -Force

# checksum files in the sha256sum format: lowercase hex, two spaces, file name (ASCII, LF, no BOM)
foreach ($file in @($setup, $portable)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $leaf = Split-Path $file -Leaf
    [IO.File]::WriteAllText("$file.sha256", "$hash  $leaf`n", (New-Object Text.UTF8Encoding $false))
    Write-Host "sha256 $hash -> $leaf.sha256"
}

Get-Item $setup, $portable | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
