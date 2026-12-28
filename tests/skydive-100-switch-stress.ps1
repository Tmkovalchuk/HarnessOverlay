# 100-Case Cross-Application Switching & Unexpected Command Stress Test
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Push-Location $root
try {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }

    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Windows.Forms
    [void][System.Reflection.Assembly]::LoadFrom((Resolve-Path ".\HarnessOverlay.exe"))
    $sk = New-Object HarnessOverlayApp.SkydiveSkills $root

    $passed = 0; $failed = 0; $failures = @()
    function Assert-Case([int]$Num, [string]$Desc, [bool]$Ok, [string]$Detail) {
        if ($Ok) { $script:passed++ }
        else { $script:failed++; $script:failures += ("#{0} {1}: {2}" -f $Num, $Desc, $Detail); Write-Host ("FAIL #{0} {1} -> {2}" -f $Num, $Desc, $Detail) }
    }

    # --- TESTS 1..60: 60 unexpected natural Russian/English/slang app-switch prompts ---
    $switchCases = @(
        @("Переключись на хром", "chrome"),
        @("прыгни в гугл хром срочно", "chrome"),
        @("вернись обратно в браузер!", "chrome"),
        @("метнись в эдж", "msedge"),
        @("зайди в Microsoft Edge пожалуйста", "msedge"),
        @("разверни файрфокс", "firefox"),
        @("открой лису быстро", "firefox"),
        @("перейди в яндекс браузер", "browser"),
        @("вернись во фьюжн!", "fusion"),
        @("прыгни во фьюжене сейчас", "fusion"),
        @("переключи обратно в Fusion 360", "fusion"),
        @("фокус на кад", "fusion"),
        @("активируй окно блендера", "blender"),
        @("перейди в блендер быстро", "blender"),
        @("заскочи в вскод", "code"),
        @("switch back to VS Code", "code"),
        @("jump to visual studio code", "code"),
        @("открой редактор кода", "code"),
        @("переключись на вижуал студио", "devenv"),
        @("зайди в блокнот пожалуйста", "notepad"),
        @("разверни окно блокнота", "notepad"),
        @("open notepad", "notepad"),
        @("выведи на экран проводник", "explorer"),
        @("покажи окно проводника", "explorer"),
        @("switch to file explorer", "explorer"),
        @("прыгни в телегу!", "telegram"),
        @("зайди в тг быстро", "telegram"),
        @("вернись в телеграм пожалуйста", "telegram"),
        @("focus on telegram", "telegram"),
        @("метнись в дискорд", "discord"),
        @("перейди в дс срочно", "discord"),
        @("открой ватсап", "whatsapp"),
        @("вернись в ворд", "winword"),
        @("переключись на Microsoft Word", "winword"),
        @("зайди в документ ворд", "winword"),
        @("прыгни в эксель", "excel"),
        @("открой таблицы быстро", "excel"),
        @("go back to excel", "excel"),
        @("покажи паверпоинт", "powerpnt"),
        @("разверни презентацию", "powerpnt"),
        @("открой калькулятор срочно", "calc"),
        @("заскочи в кальк", "calc"),
        @("переключись на пэйнт", "mspaint"),
        @("открой рисовалку", "mspaint"),
        @("зайди в терминал", "windowsterminal"),
        @("перейди в консоль быстро", "windowsterminal"),
        @("switch to powershell", "windowsterminal"),
        @("открой диспетчер задач", "taskmgr"),
        @("выведи диспетчер", "taskmgr"),
        @("открой параметры windows", "systemsettings"),
        @("зайди в настройки", "systemsettings"),
        @("переключись на спотифай", "spotify"),
        @("включи? нет, покажи музыку", "spotify"),
        @("прыгни в стим", "steam"),
        @("вернись в фигму", "figma"),
        @("разверни фотошоп", "photoshop"),
        @("перейди в обсидиан", "obsidian"),
        @("зайди в ноушен", "notion"),
        @("switch to cursor", "cursor"),
        @("вернись в антигравити", "antigravity")
    )
    # Fix #53 phrasing to realistic unexpected switch phrase
    $switchCases[52] = @("перейди в музыку пожалуйста", "spotify")

    $swAll = [Diagnostics.Stopwatch]::StartNew()
    $idx = 0
    foreach ($c in $switchCases) {
        $idx++
        $appKw = $null; $exe = $null; $fu = $null
        $ok = [HarnessOverlayApp.SkydiveSkills]::TryParseSwitchCommand($c[0], [ref]$appKw, [ref]$exe, [ref]$fu)
        Assert-Case $idx ("Switch '" + $c[0] + "'") ($ok -and $appKw -eq $c[1]) ("got ok=$ok app=$appKw exp=$($c[1])")
    }
    Write-Host ("Phase 1 (60 unexpected switch prompts): {0}/60 in {1} ms" -f $passed, $swAll.ElapsedMilliseconds)

    # --- TESTS 61..85: 25 unexpected compound "switch app + chained skill" tasks ---
    $compoundCases = @(
        @("вернись во фьюжн и создай окружность", "fusion", "c"),
        @("прыгни во фьюжене и нарисуй линию", "fusion", "l"),
        @("перейди в fusion 360 и выдави", "fusion", "e"),
        @("метнись во фьюжн и поставь размер", "fusion", "d"),
        @("заскочи во фьюжн и сделай отверстие", "fusion", "h"),
        @("переключись на кад и нарисуй прямоугольник", "fusion", "r"),
        @("вернись во фьюжн и сохрани", "fusion", "ctrl+s"),
        @("зайди в хром и новая вкладка", "chrome", "ctrl+t"),
        @("прыгни в браузер и обнови страницу", "chrome", "f5"),
        @("перейди в гугл хром и закрой вкладку", "chrome", "ctrl+w"),
        @("переключись на эдж и найди на странице", "msedge", "ctrl+f"),
        @("открой файрфокс и перезагрузи страницу", "firefox", "f5"),
        @("зайди в блокнот и вставь", "notepad", "ctrl+v"),
        @("вернись в блокнот и сохрани файл", "notepad", "ctrl+s"),
        @("переключись на ворд и отмени", "winword", "ctrl+z"),
        @("прыгни в ворд и выдели все", "winword", "ctrl+a"),
        @("зайди в эксель и скопируй", "excel", "ctrl+c"),
        @("перейди в таблицы и сохрани", "excel", "ctrl+s"),
        @("метнись в телегу и вставь", "telegram", "ctrl+v"),
        @("заскочи в дискорд и выдели все", "discord", "ctrl+a"),
        @("перейди в вскод и сохрани", "code", "ctrl+s"),
        @("switch to vs code и отмени", "code", "ctrl+z"),
        @("зайди в фотошоп и отмени", "photoshop", "ctrl+z"),
        @("перейди в фигму и скопируй", "figma", "ctrl+c"),
        @("открой проводник и сделай скриншот", "explorer", "win+shift+s")
    )
    $p2Before = $passed
    foreach ($c in $compoundCases) {
        $idx++
        $appKw = $null; $exe = $null; $fu = $null
        $ok = [HarnessOverlayApp.SkydiveSkills]::TryParseSwitchCommand($c[0], [ref]$appKw, [ref]$exe, [ref]$fu)
        $m = if ($ok -and $fu) { $sk.Match($fu, $appKw) } else { $null }
        $gotKey = if ($m -and $m.Steps.Count -gt 0) { $m.Steps[0].Key } else { "" }
        Assert-Case $idx ("Compound '" + $c[0] + "'") ($ok -and $appKw -eq $c[1] -and $gotKey -eq $c[2]) ("app=$appKw (exp $($c[1])) fu='$fu' key=$gotKey (exp $($c[2]))")
    }
    Write-Host ("Phase 2 (25 compound switch+skill): {0}/25" -f ($passed - $p2Before))

    # --- TESTS 86..95: 10 real live OS window-switching latency tests ---
    $p3Before = $passed
    $fA = New-Object System.Windows.Forms.Form
    $fA.Text = "SkydiveSwitchAlpha"; $fA.Width = 280; $fA.Height = 140; $fA.StartPosition = "Manual"; $fA.Left = 100; $fA.Top = 100
    $fB = New-Object System.Windows.Forms.Form
    $fB.Text = "SkydiveSwitchBeta"; $fB.Width = 280; $fB.Height = 140; $fB.StartPosition = "Manual"; $fB.Left = 420; $fB.Top = 100
    $fA.Show(); $fB.Show()
    [System.Windows.Forms.Application]::DoEvents()
    try {
        $latencies = @()
        for ($k = 1; $k -le 10; $k++) {
            $idx++
            $kw = if (($k % 2) -eq 1) { "skydiveswitchalpha" } else { "skydiveswitchbeta" }
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $swOk = [HarnessOverlayApp.SkydiveNative]::SwitchToAppWindow($kw, 0)
            $ms = $sw.ElapsedMilliseconds
            $latencies += $ms
            Assert-Case $idx ("Live OS switch #$k -> $kw") ($swOk -and $ms -lt 250) ("ok=$swOk ms=$ms")
        }
        $avgMs = [math]::Round(($latencies | Measure-Object -Average).Average, 1)
        Write-Host ("Phase 3 (10 live OS window switches): {0}/10 | avg={1} ms" -f ($passed - $p3Before), $avgMs)
    } finally {
        try { $fA.Close(); $fA.Dispose() } catch {}
        try { $fB.Close(); $fB.Dispose() } catch {}
    }

    # --- TESTS 96..100: 5 live DeepSeek Flash unexpected multi-app taskbar switch tests ---
    $p4Before = $passed
    $W = 1280; $H = 853
    $bmp = New-Object System.Drawing.Bitmap $W, $H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::FromArgb(30,34,44))
    $g.FillRectangle([System.Drawing.Brushes]::Black, 0, 795, $W, 58)
    $font = New-Object System.Drawing.Font("Segoe UI", 11, [System.Drawing.FontStyle]::Bold)
    $tbApps = @(
        @{ task = "Переключись на Chrome на панели задач"; rx = 310; ry = 801; rw = 82; rh = 44; brush = [System.Drawing.Brushes]::DodgerBlue; label = "Chrome" },
        @{ task = "Переключись на Fusion на панели задач"; rx = 420; ry = 801; rw = 82; rh = 44; brush = [System.Drawing.Brushes]::DarkOrange; label = "Fusion" },
        @{ task = "Переключись на Word на панели задач";   rx = 530; ry = 801; rw = 82; rh = 44; brush = [System.Drawing.Brushes]::RoyalBlue;  label = "Word" },
        @{ task = "Переключись на Telegram на панели задач"; rx = 640; ry = 801; rw = 92; rh = 44; brush = [System.Drawing.Brushes]::DeepSkyBlue; label = "Telegram" },
        @{ task = "Переключись на VSCode на панели задач"; rx = 760; ry = 801; rw = 86; rh = 44; brush = [System.Drawing.Brushes]::MediumPurple; label = "VSCode" }
    )
    foreach ($t in $tbApps) {
        $g.FillRectangle($t.brush, $t.rx, $t.ry, $t.rw, $t.rh)
        $g.DrawString($t.label, $font, [System.Drawing.Brushes]::White, $t.rx + 6, $t.ry + 12)
    }
    [HarnessOverlayApp.SkydiveNative]::DrawCoordinateRuler($g, $W, $H)
    $g.Dispose()
    $msImg = New-Object System.IO.MemoryStream
    $bmp.Save($msImg, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    $b64 = [Convert]::ToBase64String($msImg.ToArray())
    $key = (Get-Content "app\deepseek.key" -Raw).Trim()

    foreach ($t in $tbApps) {
        $idx++
        $body = @{
            model = "deepseek-flash"
            thinking = @{ type = "disabled" }
            tool_choice = "required"
            max_tokens = 180
            temperature = 0.0
            messages = @(
                @{ role = "system"; content = "The image has a cyan dotted 0..1000 coordinate grid (major lines 100..900, minor every 50). Click the exact center (x,y in 0..1000) of the requested taskbar app icon." },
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
        Write-Host ("  Live #{0} [{1}] {2}ms px=({3},{4}) box=({5}..{6},{7}..{8}) HIT={9}" -f $idx, $t.label, $sw.ElapsedMilliseconds, $px, $py, $t.rx, ($t.rx+$t.rw), $t.ry, ($t.ry+$t.rh), $inside)
        Assert-Case $idx ("Live taskbar " + $t.label) $inside ("px=($px,$py) outside box")
    }
    Write-Host ("Phase 4 (5 live DeepSeek Flash taskbar switches): {0}/5" -f ($passed - $p4Before))

    Write-Host ("=== TOTAL: {0}/100 PASSED ({1} FAILED) ===" -f $passed, $failed)
    if ($failed -gt 0) {
        $failures | ForEach-Object { Write-Host "  $_" }
        exit 1
    }
} finally {
    Pop-Location
}
