[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpf = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\WPF"
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler of .NET Framework 4.x was not found." }
Push-Location $root
try {
  & $csc /nologo /target:winexe /optimize+ /out:HarnessOverlay.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:"$wpf\WindowsBase.dll" /r:"$wpf\UIAutomationClient.dll" /r:"$wpf\UIAutomationTypes.dll" /win32icon:app\icon.ico app\Theme.cs app\Controls.cs app\PickSurface.cs app\VoiceMeter.cs app\VoiceClient.cs app\SkydiveNative.cs app\SkydiveSkills.cs app\SkydiveAgent.cs app\SkydivePill.cs app\OverlayBridge.cs app\HarnessOverlay.cs
  if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
  # A Medium integrity label lets the tray icon communicate with Windows Explorer, even when csc itself ran at Low integrity.
  $icacls = Join-Path $env:WINDIR "System32\icacls.exe"
  & $icacls (Join-Path $root "HarnessOverlay.exe") /setintegritylevel Medium | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "Could not set the executable integrity label (icacls exit code $LASTEXITCODE)." }
  Write-Host "Built HarnessOverlay.exe"
  if ($Test) {
    & node --test tests\validation.test.mjs tests\mcp-contract.test.mjs tests\bridge.test.mjs
    if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE." }
  }
} finally { Pop-Location }
