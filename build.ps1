# Builds both downloads into the dist folder:
#   dist\SunSnap.exe        - self-contained: includes .NET, runs on any 64-bit Windows 10/11 PC (~70 MB)
#   dist\SunSnap-small.exe  - needs the .NET 10 Desktop Runtime installed (tiny)
#
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File build.ps1

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# A running SunSnap (or the old SnapDock) locks the exe, so close it first.
Get-Process SunSnap, SnapDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

# Each build goes to its own folder under build\, then the two exes are copied into dist\.
Remove-Item build -Recurse -Force -ErrorAction SilentlyContinue

Write-Host 'Building self-contained SunSnap.exe...'
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o build\full
if ($LASTEXITCODE) { throw 'Self-contained build failed.' }

Write-Host 'Building SunSnap-small.exe...'
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o build\small
if ($LASTEXITCODE) { throw 'Small build failed.' }

New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item build\full\SunSnap.exe dist\SunSnap.exe -Force
Copy-Item build\small\SunSnap.exe dist\SunSnap-small.exe -Force

Get-ChildItem dist\*.exe | ForEach-Object { '{0,-22} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
