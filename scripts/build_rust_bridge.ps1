$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$CrateDir = Join-Path $RepoRoot "mcp_bridge_rs"

if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    Write-Warning "Rust toolchain (cargo) belum terpasang di mesin ini."
    Write-Host "Install Rust terlebih dahulu dengan: winget install Rustlang.Rustup"
    exit 1
}

Push-Location $CrateDir
try {
    Write-Host "Compiling ultra-lightweight Rust MCP stdio binary (release, LTO, size-optimized)..."
    cargo build --release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $ExePath = Join-Path $CrateDir "target\release\arcgis-pro-mcp.exe"
    $SizeKB = [math]::Round((Get-Item $ExePath).Length / 1KB, 1)
    Write-Host "[OK] Built $ExePath ($SizeKB KB)"
    Write-Host "Run 'python .\scripts\configure_clients.py' to switch VS Code, Claude, & Antigravity to the native Rust binary."
}
finally {
    Pop-Location
}
