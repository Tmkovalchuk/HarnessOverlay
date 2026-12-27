# Locate a visible button by its spoken label using Windows UI Automation.
# Small/foreground windows are searched first; only a centre point and label are returned.
param([string]$Label = "", [int]$ExcludeProcess = 0)
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices; public static class VoiceDpi { [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value); }
"@
try { [void][VoiceDpi]::SetProcessDpiAwarenessContext([IntPtr]-4) } catch { }
function Fold([string]$s) { if ($null -eq $s) { return "" }; return (($s.ToLowerInvariant().Replace(([char]0x451), ([char]0x435))) -replace "[^0-9a-zа-я]+", " ").Trim() }
$wanted = Fold $Label
$aliases = @{ "далее" = @("далее", "next", "дальше", "продолжить"); "next" = @("далее", "next", "дальше", "продолжить"); "продолжить" = @("далее", "next", "продолжить", "продолжение"); "готово" = @("готово", "done", "finish"); "ок" = @("ок", "ok", "хорошо"); "отправить" = @("отправить", "send", "отправка") }
$names = @($wanted)
if ($aliases.ContainsKey($wanted)) { $names = @($aliases[$wanted]) }
$best = $null; $bestScore = -1; $done = $false
$root = [System.Windows.Automation.AutomationElement]::RootElement
$windows = @()
foreach ($win in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
    try {
        if ($ExcludeProcess -gt 0 -and $win.Current.ProcessId -eq $ExcludeProcess) { continue }
        if ($win.Current.IsOffscreen) { continue }
        $wr = $win.Current.BoundingRectangle
        if ($wr.IsEmpty -or [double]::IsInfinity($wr.Width) -or $wr.Width -lt 8 -or $wr.Height -lt 8) { continue }
        $windows += @{ Element = $win; Area = [double]$wr.Width * [double]$wr.Height }
    } catch { }
}
foreach ($entry in ($windows | Sort-Object { $_.Area })) {
    if ($done) { break }
    try { $all = $entry.Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) } catch { continue }
    foreach ($el in $all) {
        try {
            $name = Fold $el.Current.Name
            if (-not $name -or $name.Length -gt 100) { continue }
            $kind = $el.Current.ControlType
            $isButton = $kind -eq [System.Windows.Automation.ControlType]::Button
            if (-not $isButton -and $kind -ne [System.Windows.Automation.ControlType]::Pane -and $kind -ne [System.Windows.Automation.ControlType]::Hyperlink -and $kind -ne [System.Windows.Automation.ControlType]::ListItem -and $kind -ne [System.Windows.Automation.ControlType]::MenuItem) { continue }
            $score = -1
            foreach ($candidate in $names) {
                $candidateScore = -1
                if ($name -eq $candidate) { $candidateScore = 10 }
                elseif ($name.StartsWith($candidate + " ") -or $name.EndsWith(" " + $candidate)) { $candidateScore = 8 }
                elseif ($name.Contains($candidate)) { $candidateScore = 2 }
                if ($isButton -and $candidateScore -gt 0) { $candidateScore += 2 }
                if ($candidateScore -gt $score) { $score = $candidateScore }
            }
            if ($score -lt 0 -or $score -le $bestScore) { continue }
            if ($ExcludeProcess -gt 0 -and $el.Current.ProcessId -eq $ExcludeProcess) { continue }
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
if ($null -eq $best) { $best = [ordered]@{ found = $false } }
$best | ConvertTo-Json -Compress -Depth 3
