# Automated E2E verification suite for HarnessOverlay Skydive Flash Native
param([switch]$SkipLiveApi)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Push-Location $root
try {
    Write-Host "=== 1. BUILD + 14 NODE TESTS ==="
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
    if ($LASTEXITCODE -ne 0) { throw "build.ps1 -Test failed" }

    Write-Host "=== 2. POWERSHELL + PYTHON SYNTAX ==="
    foreach ($f in @("OverlayDaemon.ps1", "app\uia_daemon.ps1")) {
        $t = $null; $e = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $f), [ref]$t, [ref]$e)
        if ($e.Count -gt 0) { throw "$f has $($e.Count) parse errors" }
        Write-Host "OK $f (0 errors)"
    }
    python -m py_compile app\voice_actions.py app\voice_worker.py app\voice_solver.py
    python app\voice_actions.py --self-test
    if ($LASTEXITCODE -ne 0) { throw "voice_actions self-test failed" }

    Write-Host "=== 3. NATIVE SKYDIVE SKILLS + DIFF VERIFIER ==="
    Add-Type -AssemblyName System.Drawing
    [void][System.Reflection.Assembly]::LoadFrom((Resolve-Path ".\HarnessOverlay.exe"))

    $a = [byte[]](0,0,0, 10,10,10, 20,20,20, 30,30,30)
    $b = [byte[]](0,0,0, 10,10,10, 220,220,220, 30,30,30)
    $d0 = [HarnessOverlayApp.SkydiveNative]::ComputeDiffPercent($a, $a)
    $d1 = [HarnessOverlayApp.SkydiveNative]::ComputeDiffPercent($a, $b)
    if ($d0 -ne 0.0 -or $d1 -lt 40.0) { throw "ComputeDiffPercent failed: d0=$d0 d1=$d1" }
    Write-Host ("OK ComputeDiffPercent: same={0:0.0}% diff={1:0.0}%" -f $d0, $d1)

    $tmpDir = Join-Path ([IO.Path]::GetTempPath()) ("skydive-skill-test-" + [Guid]::NewGuid().ToString("N").Substring(0,8))
    [void][IO.Directory]::CreateDirectory((Join-Path $tmpDir "app"))
    try {
        $sk = New-Object HarnessOverlayApp.SkydiveSkills $tmpDir
        $m1 = $sk.Match("создай окружность", "Fusion360")
        if ($null -eq $m1 -or $m1.Steps[0].Key -ne "c") { throw "Builtin Fusion skill failed" }
        $m2 = $sk.Match("сохрани файл", "chrome")
        if ($null -eq $m2 -or $m2.Steps[0].Key -ne "ctrl+s") { throw "Builtin universal skill failed" }
        $steps = New-Object 'System.Collections.Generic.List[HarnessOverlayApp.SkillStep]'
        $st = New-Object HarnessOverlayApp.SkillStep
        $st.Tool = "press_key"; $st.Key = "ctrl+t"; $st.Label = "CTRL+T"
        $steps.Add($st)
        $sk.RecordSuccess("мой тестовый скил", "chrome", $steps)
        $sk2 = New-Object HarnessOverlayApp.SkydiveSkills $tmpDir
        $m3 = $sk2.Match("мой тестовый скил", "chrome")
        if ($null -eq $m3 -or $m3.Source -ne "learned" -or $m3.Steps[0].Key -ne "ctrl+t") { throw "Learned skill reload failed" }
        Write-Host "OK SkydiveSkills (builtin + learn + persist + reload)"
    } finally {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "=== 4. LIVE WPF PENCIL OVERLAY + AMBIENT + CURSOR ==="
    node overlay-cli.mjs ambient --active true --mode listening | Out-Null
    node overlay-cli.mjs cursor --visible true --x 640 --y 420 --label "Sky" --ripple true | Out-Null
    $showOut = (node overlay-cli.mjs show --id e2e-pencil --text "Тест карандашной обводки" --target-rect 800,360,180,58 --width 340) -join "`n"
    if ($LASTEXITCODE -ne 0 -or $showOut -notmatch '"ok":\s*true') { throw "Overlay show failed: $showOut" }
    node overlay-cli.mjs close | Out-Null
    Write-Host "OK WPF OverlayDaemon (ambient + cursor + pencil outline + curved arrow)"

    if (-not $SkipLiveApi -and (Test-Path "app\deepseek.key")) {
        Write-Host "=== 5. LIVE DEEPSEEK FLASH VISION + COORDINATE RULER ==="
        $W = 1280; $H = 853
        $bmp = New-Object System.Drawing.Bitmap $W, $H
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::FromArgb(245,247,250))
        $g.FillRectangle([System.Drawing.Brushes]::White, 0, 0, $W, 110)
        $font = New-Object System.Drawing.Font("Segoe UI", 13, [System.Drawing.FontStyle]::Bold)
        $g.FillRectangle([System.Drawing.Brushes]::LightSkyBlue, 95, 50, 60, 50)
        $g.DrawString("Sketch", $font, [System.Drawing.Brushes]::Black, 97, 65)
        $g.FillRectangle([System.Drawing.Brushes]::LightGray, 1072, 50, 70, 50)
        $g.DrawString("Settings", $font, [System.Drawing.Brushes]::Black, 1074, 65)
        $g.FillRectangle([System.Drawing.Brushes]::MediumSeaGreen, 769, 594, 100, 40)
        $g.DrawString("Submit", $font, [System.Drawing.Brushes]::White, 787, 604)
        [HarnessOverlayApp.SkydiveNative]::DrawCoordinateRuler($g, $W, $H)
        $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Jpeg)
        $b64 = [Convert]::ToBase64String($ms.ToArray())
        $key = (Get-Content "app\deepseek.key" -Raw).Trim()

        foreach ($case in @(
            @{ task = "Click Sketch"; x = 98; y = 88 },
            @{ task = "Click Settings"; x = 865; y = 88 },
            @{ task = "Click Submit"; x = 640; y = 720 }
        )) {
            $body = @{
                model = "deepseek-flash"
                thinking = @{ type = "disabled" }
                tool_choice = "required"
                max_tokens = 180
                temperature = 0.1
                messages = @(
                    @{ role = "system"; content = "The image has a cyan dotted 0..1000 coordinate grid labeled 100..900 along top and left edges. Read exact normalized x,y (0..1000) from the cyan grid and call click." },
                    @{ role = "user"; content = @(
                        @{ type = "text"; text = $case.task },
                        @{ type = "image_url"; image_url = @{ url = "data:image/jpeg;base64,$b64" } }
                    )}
                )
                tools = @(@{ type = "function"; function = @{ name = "click"; description = "Click"; parameters = @{ type = "object"; properties = @{ reason = @{ type = "string" }; x = @{ type = "integer" }; y = @{ type = "integer" } }; required = @("reason","x","y") } } })
            } | ConvertTo-Json -Depth 12
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $r = Invoke-RestMethod -Uri "https://api.deepseek.com/chat/completions" -Method Post -Headers @{ Authorization = "Bearer $key" } -ContentType "application/json" -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec 30
            $a2 = $r.choices[0].message.tool_calls[0].function.arguments | ConvertFrom-Json
            $dx = [math]::Abs($a2.x - $case.x); $dy = [math]::Abs($a2.y - $case.y)
            Write-Host ("OK [{0}] {1}ms got=({2},{3}) exp=({4},{5}) err=({6},{7})" -f $case.task, $sw.ElapsedMilliseconds, $a2.x, $a2.y, $case.x, $case.y, $dx, $dy)
            if ($dx -gt 25 -or $dy -gt 25) { throw "Vision accuracy exceeded tolerance on $($case.task)" }
        }
    }

    Write-Host "=== ALL E2E TESTS PASSED ==="
} finally {
    Pop-Location
}
