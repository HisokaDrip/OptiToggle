param(
    [Parameter(Mandatory=$true)]
    [ValidateRange(1, 5)]
    [int]$Choice
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$variantsDir = Join-Path $root "assets\variants"
$map = @{
    1 = "1-stealth-carbon"
    2 = "2-quantum-cpu"
    3 = "3-minimalist-blade"
    4 = "4-obsidian-tachometer"
    5 = "5-mechanical-switch"
}

$name = $map[$Choice]
Copy-Item (Join-Path $variantsDir "$name.png") (Join-Path $root "assets\logo.png") -Force
Copy-Item (Join-Path $variantsDir "$name.ico") (Join-Path $root "assets\OptiToggle.ico") -Force
Write-Host "Switched active assets to: $name"

if (Get-Process OptiToggle -ErrorAction SilentlyContinue) {
    Write-Warning "Close the running OptiToggle window first, then re-run build.ps1 to update OptiToggle.exe."
} else {
    & (Join-Path $root "build.ps1")
}
