[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler of .NET Framework 4.x was not found." }
Push-Location $root
try {
  & $csc /nologo /target:winexe /optimize+ /out:HarnessOverlay.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /win32icon:app\icon.ico app\Theme.cs app\Controls.cs app\OverlayBridge.cs app\HarnessOverlay.cs
  if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
  Write-Host "Built HarnessOverlay.exe"
  if ($Test) {
    & node --test tests\validation.test.mjs tests\mcp-contract.test.mjs tests\bridge.test.mjs
    if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE." }
  }
} finally { Pop-Location }
