# Persistent low-latency UIA & Input daemon (NDJSON over stdin/stdout).
# Compiles Win32/UIA bindings ONCE at startup so locate/context/act run in ~20-80 ms instead of 1.5 s.
param()
$ErrorActionPreference = "Stop"
[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

public static class FastUiaNative {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, INPUT[] inputs, int size);

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint GA_ROOT = 2;

    public static bool GlideAndClick(int targetX, int targetY, bool doubleClick) {
        // Bring the target window under (targetX, targetY) to foreground first so the click activates the button, not just focus.
        try {
            IntPtr hAt = WindowFromPoint(new POINT { X = targetX, Y = targetY });
            if (hAt != IntPtr.Zero) {
                IntPtr root = GetAncestor(hAt, GA_ROOT);
                if (root != IntPtr.Zero && root != GetForegroundWindow()) {
                    SetForegroundWindow(root);
                    Thread.Sleep(70);
                }
            }
        } catch { }

        POINT start;
        if (!GetCursorPos(out start)) return false;
        int steps = 8;
        int expectedX = start.X, expectedY = start.Y;
        for (int i = 1; i <= steps; i++) {
            POINT now;
            if (i > 1 && GetCursorPos(out now)) {
                // Mouse Wins: only abort on a clear intentional physical mouse move (> 75 px)
                if (Math.Abs(now.X - expectedX) + Math.Abs(now.Y - expectedY) > 75) return false;
            }
            double t = (double)i / steps;
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
            expectedX = (int)Math.Round(start.X + (targetX - start.X) * ease);
            expectedY = (int)Math.Round(start.Y + (targetY - start.Y) * ease);
            SetCursorPos(expectedX, expectedY);
            Thread.Sleep(12);
        }
        SetCursorPos(targetX, targetY);
        Thread.Sleep(25);
        var click = new INPUT[] {
            new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } },
            new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } }
        };
        SendInput((uint)click.Length, click, Marshal.SizeOf(typeof(INPUT)));
        if (doubleClick) {
            Thread.Sleep(50);
            SendInput((uint)click.Length, click, Marshal.SizeOf(typeof(INPUT)));
        }
        return true;
    }

    public static bool PressKeyCombo(ushort vk, bool ctrl, bool alt, bool shift) {
        var seq = new List<INPUT>();
        if (ctrl) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x11 } });
        if (alt) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x12 } });
        if (shift) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x10 } });
        seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk } });
        seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } });
        if (shift) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x10, dwFlags = KEYEVENTF_KEYUP } });
        if (alt) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x12, dwFlags = KEYEVENTF_KEYUP } });
        if (ctrl) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x11, dwFlags = KEYEVENTF_KEYUP } });
        return SendInput((uint)seq.Count, seq.ToArray(), Marshal.SizeOf(typeof(INPUT))) == seq.Count;
    }

    public static bool TypeText(string text, bool pressEnter) {
        if (String.IsNullOrEmpty(text)) return false;
        var keys = new List<INPUT>();
        foreach (char ch in text) {
            if (ch == '\r' || ch == '\n') continue;
            keys.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE } });
            keys.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } });
        }
        if (pressEnter) {
            keys.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x0D, wScan = 0, dwFlags = 0 } });
            keys.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x0D, wScan = 0, dwFlags = KEYEVENTF_KEYUP } });
        }
        if (keys.Count == 0) return false;
        return SendInput((uint)keys.Count, keys.ToArray(), Marshal.SizeOf(typeof(INPUT))) == keys.Count;
    }

    public static void ScrollWheel(int delta) {
        var inp = new INPUT[] { new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } } };
        SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
    }
}
"@
try { [void][FastUiaNative]::SetProcessDpiAwarenessContext([IntPtr]-4) } catch { }

$script:Aliases = @{
    "далее" = @("далее", "next", "дальше", "продолжить")
    "next" = @("далее", "next", "дальше", "продолжить")
    "продолжить" = @("далее", "next", "продолжить", "продолжение")
    "готово" = @("готово", "done", "finish", "finish sketch")
    "ок" = @("ок", "ok", "хорошо")
    "отправить" = @("отправить", "send", "отправка")
    "сохранить" = @("сохранить", "save")
    "отмена" = @("отмена", "cancel")
    "закрыть" = @("закрыть", "close")
    "создать" = @("создать", "create", "create sketch")
    "эскиз" = @("эскиз", "sketch", "create sketch", "создать эскиз")
    "окружность" = @("окружность", "circle", "center diameter circle", "круг")
    "круг" = @("круг", "окружность", "circle", "center diameter circle")
    "линия" = @("линия", "line")
    "прямоугольник" = @("прямоугольник", "rectangle", "2-point rectangle")
    "выдавливание" = @("выдавливание", "extrude")
    "изменить" = @("изменить", "modify", "edit")
    "файл" = @("файл", "file")
    "вид" = @("вид", "view")
    "инструменты" = @("инструменты", "tools")
    "настройки" = @("настройки", "settings", "preferences")
    "вставить" = @("вставить", "insert")
    "выбрать" = @("выбрать", "select")
    "собрать" = @("собрать", "assemble")
    "построение" = @("построение", "construct")
}

$script:InteractiveTypes = @(
    [System.Windows.Automation.ControlType]::Button,
    [System.Windows.Automation.ControlType]::SplitButton,
    [System.Windows.Automation.ControlType]::MenuItem,
    [System.Windows.Automation.ControlType]::Hyperlink,
    [System.Windows.Automation.ControlType]::Edit,
    [System.Windows.Automation.ControlType]::TabItem,
    [System.Windows.Automation.ControlType]::CheckBox,
    [System.Windows.Automation.ControlType]::ComboBox,
    [System.Windows.Automation.ControlType]::ListItem,
    [System.Windows.Automation.ControlType]::Pane
)

function Fold([string]$s) {
    if ($null -eq $s) { return "" }
    return (($s.ToLowerInvariant().Replace([char]0x451, [char]0x435)) -replace "[^0-9a-zа-я]+", " ").Trim()
}

function Do-Locate([string]$Label, [int]$ExcludePid) {
    $wanted = Fold $Label
    if (-not $wanted) { return @{ found = $false } }
    $names = @($wanted)
    if ($script:Aliases.ContainsKey($wanted)) { $names = @($script:Aliases[$wanted]) }
    $best = $null; $bestScore = -1; $done = $false

    $orderedWindows = @()
    $fgHwnd = [FastUiaNative]::GetForegroundWindow()
    [uint32]$fgPid = 0
    if ($fgHwnd -ne [IntPtr]::Zero) { [void][FastUiaNative]::GetWindowThreadProcessId($fgHwnd, [ref]$fgPid) }
    $seenHwnds = @{}
    if ($fgHwnd -ne [IntPtr]::Zero -and ($ExcludePid -le 0 -or $fgPid -ne $ExcludePid)) {
        try {
            $fgEl = [System.Windows.Automation.AutomationElement]::FromHandle($fgHwnd)
            if ($null -ne $fgEl) { $orderedWindows += $fgEl; $seenHwnds[$fgHwnd.ToInt64()] = $true }
        } catch { }
    }
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $others = @()
    foreach ($win in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if ($ExcludePid -gt 0 -and $win.Current.ProcessId -eq $ExcludePid) { continue }
            $h = [int64]$win.Current.NativeWindowHandle
            if ($seenHwnds.ContainsKey($h)) { continue }
            if ($win.Current.IsOffscreen) { continue }
            $wr = $win.Current.BoundingRectangle
            if ($wr.IsEmpty -or [double]::IsInfinity($wr.Width) -or $wr.Width -lt 8 -or $wr.Height -lt 8) { continue }
            $others += @{ Element = $win; Area = [double]$wr.Width * [double]$wr.Height }
        } catch { }
    }
    foreach ($o in ($others | Sort-Object { $_.Area })) { $orderedWindows += $o.Element }

    foreach ($win in $orderedWindows) {
        if ($done) { break }
        try { $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) } catch { continue }
        foreach ($el in $all) {
            try {
                $name = Fold $el.Current.Name
                if (-not $name -or $name.Length -gt 100) { continue }
                $kind = $el.Current.ControlType
                $isButton = $kind -eq [System.Windows.Automation.ControlType]::Button
                if ($script:InteractiveTypes -notcontains $kind) { continue }
                $score = -1
                foreach ($candidate in $names) {
                    $cs = -1
                    if ($name -eq $candidate) { $cs = 10 }
                    elseif ($name.StartsWith($candidate + " ") -or $name.EndsWith(" " + $candidate)) { $cs = 8 }
                    elseif ($name.Contains($candidate)) { $cs = 2 }
                    if ($isButton -and $cs -gt 0) { $cs += 2 }
                    if ($cs -gt $score) { $score = $cs }
                }
                if ($score -lt 0 -or $score -le $bestScore) { continue }
                if ($ExcludePid -gt 0 -and $el.Current.ProcessId -eq $ExcludePid) { continue }
                if ($el.Current.IsOffscreen) { continue }
                $rect = $el.Current.BoundingRectangle
                if ($rect.IsEmpty -or [double]::IsInfinity($rect.Width) -or $rect.Width -lt 8 -or $rect.Height -lt 8) { continue }
                if ($rect.Width -gt 1600 -or $rect.Height -gt 600) { continue }
                $bestScore = $score
                $best = [ordered]@{ found = $true; name = $el.Current.Name; x = [math]::Round($rect.X + $rect.Width / 2.0); y = [math]::Round($rect.Y + $rect.Height / 2.0); width = [math]::Round($rect.Width); height = [math]::Round($rect.Height) }
                if ($bestScore -ge 10) { $done = $true; break }
            } catch { }
        }
    }
    if ($null -eq $best) { return @{ found = $false } }
    return $best
}

function Do-Context([int]$ExcludePid, [int]$MaxControls) {
    $fgHwnd = [FastUiaNative]::GetForegroundWindow()
    [uint32]$fgPid = 0
    if ($fgHwnd -ne [IntPtr]::Zero) { [void][FastUiaNative]::GetWindowThreadProcessId($fgHwnd, [ref]$fgPid) }
    $targetWin = $null
    if ($fgHwnd -ne [IntPtr]::Zero -and ($ExcludePid -le 0 -or $fgPid -ne $ExcludePid)) {
        try { $targetWin = [System.Windows.Automation.AutomationElement]::FromHandle($fgHwnd) } catch { $targetWin = $null }
    }
    if ($null -eq $targetWin) {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        foreach ($win in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                if ($ExcludePid -gt 0 -and $win.Current.ProcessId -eq $ExcludePid) { continue }
                if ($win.Current.IsOffscreen) { continue }
                $wr = $win.Current.BoundingRectangle
                if ($wr.IsEmpty -or [double]::IsInfinity($wr.Width) -or $wr.Width -lt 120 -or $wr.Height -lt 80) { continue }
                $targetWin = $win; break
            } catch { }
        }
    }
    if ($null -eq $targetWin) { return @{ ok = $false; title = ""; process = ""; controls = @() } }
    $title = ""; $procName = ""
    try { $title = [string]$targetWin.Current.Name } catch { }
    try { $p = Get-Process -Id $targetWin.Current.ProcessId -ErrorAction SilentlyContinue; if ($null -ne $p) { $procName = $p.ProcessName } } catch { }
    $controls = @(); $seen = @{}
    try {
        $all = $targetWin.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($el in $all) {
            if ($controls.Count -ge $MaxControls) { break }
            try {
                $kind = $el.Current.ControlType
                if ($kind -eq [System.Windows.Automation.ControlType]::Pane -or $script:InteractiveTypes -notcontains $kind) { continue }
                $name = ([string]$el.Current.Name).Trim()
                if (-not $name -or $name.Length -gt 70) { continue }
                if ($el.Current.IsOffscreen) { continue }
                $r = $el.Current.BoundingRectangle
                if ($r.IsEmpty -or [double]::IsInfinity($r.Width) -or $r.Width -lt 8 -or $r.Height -lt 8) { continue }
                $key = ($kind.ProgrammaticName + "|" + $name.ToLowerInvariant())
                if ($seen.ContainsKey($key)) { continue }
                $seen[$key] = $true
                $controls += [ordered]@{ name = $name; type = ($kind.ProgrammaticName -replace '^ControlType\.', ''); x = [int][math]::Round($r.X); y = [int][math]::Round($r.Y); width = [int][math]::Round($r.Width); height = [int][math]::Round($r.Height) }
            } catch { }
        }
    } catch { }
    return [ordered]@{ ok = $true; title = $title; process = $procName; controls = $controls }
}

function Do-Act($Req) {
    $a = [string]$Req.action
    if ($a -eq "click" -or $a -eq "doubleclick") {
        $ok = [FastUiaNative]::GlideAndClick([int]$Req.x, [int]$Req.y, ($a -eq "doubleclick"))
        if (-not $ok) { return @{ ok = $false; handover = $true; reason = "mouse_wins" } }
        return @{ ok = $true; action = $a; x = [int]$Req.x; y = [int]$Req.y }
    } elseif ($a -eq "type") {
        $ok = [FastUiaNative]::TypeText([string]$Req.text, [bool]$Req.enter)
        return @{ ok = $ok; action = "type" }
    } elseif ($a -eq "scroll") {
        [FastUiaNative]::ScrollWheel([int]$Req.delta)
        return @{ ok = $true; action = "scroll" }
    } elseif ($a -eq "key") {
        $raw = ([string]$Req.key).Trim().ToLowerInvariant()
        $parts = $raw -split '\+'
        $ctrl = $parts -contains 'ctrl' -or $parts -contains 'control'
        $alt = $parts -contains 'alt'
        $shift = $parts -contains 'shift'
        $main = ($parts | Where-Object { $_ -notin @('ctrl','control','alt','shift') } | Select-Object -Last 1)
        [uint16]$vk = 0
        if ($main -eq 'enter' -or $main -eq 'return') { $vk = 0x0D }
        elseif ($main -eq 'esc' -or $main -eq 'escape') { $vk = 0x1B }
        elseif ($main -eq 'tab') { $vk = 0x09 }
        elseif ($main -eq 'space') { $vk = 0x20 }
        elseif ($main -eq 'del' -or $main -eq 'delete') { $vk = 0x2E }
        elseif ($main.Length -eq 1) { $vk = [uint16][char]::ToUpperInvariant($main[0]) }
        if ($vk -eq 0) { return @{ ok = $false; error = "unsupported key" } }
        $ok = [FastUiaNative]::PressKeyCombo($vk, $ctrl, $alt, $shift)
        return @{ ok = $ok; action = "key"; key = $raw }
    }
    return @{ ok = $false; error = "unknown action" }
}

[Console]::Out.WriteLine('{"ready":true}')
[Console]::Out.Flush()

while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { break }
    $line = $line.Trim()
    if (-not $line) { continue }
    $resp = $null
    try {
        $req = $line | ConvertFrom-Json
        $cmd = [string]$req.cmd
        if ($cmd -eq "quit") { break }
        elseif ($cmd -eq "locate") { $resp = Do-Locate ([string]$req.label) ([int]$req.exclude_pid) }
        elseif ($cmd -eq "context") { $resp = Do-Context ([int]$req.exclude_pid) $(if ($req.max_controls) { [int]$req.max_controls } else { 24 }) }
        elseif ($cmd -eq "act") { $resp = Do-Act $req }
        else { $resp = @{ ok = $false; error = "unknown cmd" } }
    } catch {
        $resp = @{ ok = $false; error = $_.Exception.Message }
    }
    [Console]::Out.WriteLine(($resp | ConvertTo-Json -Compress -Depth 5))
    [Console]::Out.Flush()
}
