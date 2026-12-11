# Publishes Nexo Converter (WPF app) as single-file executables.
#   publish\             framework-dependent (needs the .NET 8 Desktop Runtime), small
#   publish-standalone\  self-contained, runs on any Windows x64 machine
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'App\NexoConverter.App.csproj'
$sdk = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk'
if (Test-Path $sdk) { $env:PATH = "$sdk;$env:PATH" }
$env:DOTNET_NOLOGO = '1'

Write-Host '== framework-dependent single file -> publish\' -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none `
    -o (Join-Path $root 'publish')
if ($LASTEXITCODE -ne 0) { throw 'framework-dependent publish failed' }

Write-Host '== self-contained single file -> publish-standalone\' -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o (Join-Path $root 'publish-standalone')
if ($LASTEXITCODE -ne 0) { throw 'self-contained publish failed' }

Get-ChildItem (Join-Path $root 'publish\NexoConverter.exe'), (Join-Path $root 'publish-standalone\NexoConverter.exe') |
    Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
