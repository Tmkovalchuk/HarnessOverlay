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
        Write-Host "=== 5. LIVE DEEPSEEK FLASH 100% HIT-BOX ACCURACY (5 DIVERSE TARGETS) ==="
        $W = 1280; $H = 853
        $bmp = New-Object System.Drawing.Bitmap $W, $H
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::FromArgb(245,247,250))
        $g.FillRectangle([System.Drawing.Brushes]::White, 0, 0, $W, 110)
        $font = New-Object System.Drawing.Font("Segoe UI", 13, [System.Drawing.FontStyle]::Bold)
        $targets = @(
            @{ task = "Click Sketch";   rx = 95;   ry = 50;  rw = 72;  rh = 48; brush = [System.Drawing.Brushes]::LightSkyBlue;   fg = [System.Drawing.Brushes]::Black; label = "Sketch" },
            @{ task = "Click Extrude";  rx = 185;  ry = 50;  rw = 78;  rh = 48; brush = [System.Drawing.Brushes]::LightCoral;     fg = [System.Drawing.Brushes]::Black; label = "Extrude" },
            @{ task = "Click Settings"; rx = 1068; ry = 50;  rw = 84;  rh = 48; brush = [System.Drawing.Brushes]::LightGray;      fg = [System.Drawing.Brushes]::Black; label = "Settings" },
            @{ task = "Click Save";     rx = 160;  ry = 680; rw = 90;  rh = 44; brush = [System.Drawing.Brushes]::Goldenrod;      fg = [System.Drawing.Brushes]::Black; label = "Save" },
            @{ task = "Click Submit";   rx = 769;  ry = 594; rw = 104; rh = 44; brush = [System.Drawing.Brushes]::MediumSeaGreen; fg = [System.Drawing.Brushes]::White; label = "Submit" }
        )
        foreach ($t in $targets) {
            $g.FillRectangle($t.brush, $t.rx, $t.ry, $t.rw, $t.rh)
            $g.DrawString($t.label, $font, $t.fg, $t.rx + 8, $t.ry + 12)
        }
        [HarnessOverlayApp.SkydiveNative]::DrawCoordinateRuler($g, $W, $H)
        $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Jpeg)
        $b64 = [Convert]::ToBase64String($ms.ToArray())
        $key = (Get-Content "app\deepseek.key" -Raw).Trim()

        $hits = 0
        foreach ($t in $targets) {
            $body = @{
                model = "deepseek-flash"
                thinking = @{ type = "disabled" }
                tool_choice = "required"
                max_tokens = 180
                temperature = 0.0
                messages = @(
                    @{ role = "system"; content = "The image has a cyan dotted 0..1000 coordinate grid (major lines every 100 labeled 100..900, minor lines every 50). Read the exact center (x,y) in 0..1000 of the requested button and call click." },
                    @{ role = "user"; content = @(
                        @{ type = "text"; text = $t.task },
                        @{ type = "image_url"; image_url = @{ url = "data:image/jpeg;base64,$b64" } }
                    )}
                )
                tools = @(@{ type = "function"; function = @{ name = "click"; description = "Click"; parameters = @{ type = "object"; properties = @{ reason = @{ type = "string" }; x = @{ type = "integer" }; y = @{ type = "integer" } }; required = @("reason","x","y") } } })
            } | ConvertTo-Json -Depth 12
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $r = Invoke-RestMethod -Uri "https://api.deepseek.com/chat/completions" -Method Post -Headers @{ Authorization = "Bearer $key" } -ContentType "application/json" -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec 30
            $a2 = $r.choices[0].message.tool_calls[0].function.arguments | ConvertFrom-Json
            $px = [math]::Round($a2.x * $W / 1000.0)
            $py = [math]::Round($a2.y * $H / 1000.0)
            $inside = ($px -ge $t.rx -and $px -le ($t.rx + $t.rw) -and $py -ge $t.ry -and $py -le ($t.ry + $t.rh))
            if ($inside) { $hits++ }
            Write-Host ("[{0}] {1}ms | norm=({2},{3}) -> px=({4},{5}) box=({6}..{7}, {8}..{9}) HIT={10}" -f $t.task, $sw.ElapsedMilliseconds, $a2.x, $a2.y, $px, $py, $t.rx, ($t.rx+$t.rw), $t.ry, ($t.ry+$t.rh), $inside)
        }
        Write-Host ("VISION HIT RATE: {0}/{1} ({2:0.0}%)" -f $hits, $targets.Count, ($hits * 100.0 / $targets.Count))
        if ($hits -ne $targets.Count) { throw "Hit rate was $hits/$($targets.Count), expected 100%!" }
    }

    Write-Host "=== ALL E2E TESTS PASSED ==="
} finally {
    Pop-Location
}
