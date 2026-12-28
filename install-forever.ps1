# Register or unregister HarnessOverlay Skydive for automatic startup on Windows sign-in (Current User, no admin required).
param([switch]$Uninstall)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root "HarnessOverlay.exe"
$regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$name = "HarnessOverlaySkydive"

if ($Uninstall) {
    Remove-ItemProperty -Path $regPath -Name $name -ErrorAction SilentlyContinue
    Write-Host "Removed HarnessOverlaySkydive from Windows startup."
} else {
    if (-not (Test-Path -LiteralPath $exe)) { throw "HarnessOverlay.exe not found at $exe" }
    Set-ItemProperty -Path $regPath -Name $name -Value ('"' + $exe + '"')
    Write-Host "Registered HarnessOverlaySkydive for automatic startup: $exe"
}
