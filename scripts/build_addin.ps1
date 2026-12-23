param(
    [string]$ArcGISProPath = "",
    [string]$TargetFramework = "net10.0-windows",
    [switch]$Install
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$ProjDir = Join-Path $RepoRoot "ArcGISProMcpAddIn"
$ProjFile = Join-Path $ProjDir "ArcGISProMcpAddIn.csproj"

if (-not $ArcGISProPath) {
    $reg = Get-ItemProperty "HKLM:\SOFTWARE\ESRI\ArcGISPro" -ErrorAction SilentlyContinue
    if ($reg -and $reg.InstallDir) {
        $ArcGISProPath = $reg.InstallDir
    } else {
        $ArcGISProPath = "C:\Program Files\ArcGIS\Pro\"
    }
}

if (-not $ArcGISProPath.EndsWith("\")) { $ArcGISProPath += "\" }

$fwDll = Join-Path $ArcGISProPath "bin\ArcGIS.Desktop.Framework.dll"
if (-not (Test-Path $fwDll)) {
    Write-Error "ArcGIS.Desktop.Framework.dll not found at '$fwDll'. Pass -ArcGISProPath '<path-to-ArcGIS-Pro>'."
}

$ArcGISProPathArg = $ArcGISProPath.TrimEnd('\', '/')
Write-Host "Building ArcGISProMcpAddIn ($TargetFramework) using ArcGISProPath=$ArcGISProPath ..."
dotnet build $ProjFile -c Release -p:TargetFramework="$TargetFramework" -p:ArcGISProPath="$ArcGISProPathArg"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$OutDir = Join-Path $ProjDir "bin\Release\$TargetFramework"
$StageDir = Join-Path $RepoRoot "dist\stage"
$DistDir = Join-Path $RepoRoot "dist"
$AddInFile = Join-Path $DistDir "ArcGISProMcpAddIn.esriAddinX"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $StageDir "Install") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $StageDir "Images") -Force | Out-Null

Copy-Item (Join-Path $OutDir "Config.daml") $StageDir
Copy-Item (Join-Path $OutDir "Images\*") (Join-Path $StageDir "Images") -Recurse
Copy-Item (Join-Path $OutDir "*.dll") (Join-Path $StageDir "Install")

if (Test-Path $AddInFile) { Remove-Item $AddInFile -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $AddInFile)
Remove-Item $StageDir -Recurse -Force

Write-Host "Created Add-In package: $AddInFile"

if ($Install) {
    $TargetDir = Join-Path $env:USERPROFILE "Documents\ArcGIS\AddIns\ArcGISPro\{a7b8c9d0-1234-4e56-9abc-def012345678}"
    New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
    Copy-Item $AddInFile (Join-Path $TargetDir "ArcGISProMcpAddIn.esriAddinX") -Force
    Write-Host "Installed Add-In to: $TargetDir"
}
