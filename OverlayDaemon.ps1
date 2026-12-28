#requires -Version 5.1
# Harness Overlay - local WPF overlay host (Windows PowerShell 5.1, STA).
# Draws click-through, non-activating, topmost teaching captions and arrows.
param()

$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
# Local non-roaming temp directory via the standard OS API; never inside the synced project.
$sha = [System.Security.Cryptography.SHA256]::Create()
try {
    $normalizedRoot = $ProjectRoot.TrimEnd('\').ToLowerInvariant()
    $digest = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($normalizedRoot))
    $runtimeKey = (-join ($digest[0..5] | ForEach-Object { $_.ToString('x2') }))
} finally { $sha.Dispose() }
$RuntimeDir = Join-Path ([System.IO.Path]::GetTempPath()) ('HarnessOverlay-' + $runtimeKey)
$LogPath = Join-Path $RuntimeDir 'daemon.log'
$PidPath = Join-Path $RuntimeDir 'daemon.pid'
[void][System.IO.Directory]::CreateDirectory($RuntimeDir)

function Write-DaemonLog([string]$Message) {
    try {
        $line = '{0} {1}' -f ([DateTime]::Now.ToString('yyyy-MM-dd HH:mm:ss.fff')), $Message
        [System.IO.File]::AppendAllText($LogPath, $line + [Environment]::NewLine, [System.Text.Encoding]::UTF8)
    } catch { }
}

try {
    if ((Test-Path -LiteralPath $LogPath) -and ((Get-Item -LiteralPath $LogPath).Length -gt 262144)) {
        [System.IO.File]::WriteAllText($LogPath, '', [System.Text.Encoding]::UTF8)
    }
} catch { }

$createdNew = $false
$script:Mutex = $null
try {
    # One helper per project runtime key. This matches the per-project IPC directory.
    $mutexName = 'Local\HarnessOverlaySingleInstance_' + $runtimeKey
    $script:Mutex = New-Object System.Threading.Mutex($true, $mutexName, [ref]$createdNew)
} catch {
    $createdNew = $false
}
if (-not $createdNew) { exit 0 }
$script:HasMutex = $true

Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

if (-not ('NativeOverlay' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
public static class NativeOverlay {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }
    private static IntPtr FindHarnessWindow() {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hWnd, IntPtr unused) {
            if (!IsWindowVisible(hWnd)) return true;
            var title = new StringBuilder(512);
            GetWindowText(hWnd, title, title.Capacity);
            string value = title.ToString();
            if (value.EndsWith("DeepSeek Harness", StringComparison.OrdinalIgnoreCase)) { found = hWnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    // Legacy v0.1.1 helper kept for source compatibility. The v0.1.2 Next button
    // is local-only and never calls this method or activates a chat window.
    public static bool SendToHarnessChat(string text) {
        if (String.IsNullOrWhiteSpace(text)) return false;
        IntPtr target = FindHarnessWindow();
        if (target == IntPtr.Zero) return false;
        if (IsIconic(target)) ShowWindowAsync(target, 9);
        bool foreground = false;
        for (int i = 0; i < 12; i++) {
            SetForegroundWindow(target);
            Thread.Sleep(100);
            if (GetForegroundWindow() == target) { foreground = true; break; }
        }
        if (!foreground) return false;
        RECT rect;
        if (!GetWindowRect(target, out rect)) return false;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        if (width < 640 || height < 480) return false;
        // Harness Desktop composer: the empty input sits at the bottom of the conversation pane.
        int x = rect.Left + (int)Math.Round(width * 0.609);
        int y = rect.Top + (int)Math.Round(height * 0.884);
        if (!SetCursorPos(x, y)) return false;
        Thread.Sleep(90);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(55);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(240);
        var keys = new List<INPUT>();
        foreach (char ch in text) {
            if (ch == '\r' || ch == '\n') continue;
            keys.Add(new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = 0x0004 } });
            keys.Add(new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = 0x0006 } });
        }
        if (keys.Count == 0) return false;
        uint typed = SendInput((uint)keys.Count, keys.ToArray(), Marshal.SizeOf(typeof(INPUT)));
        if (typed != keys.Count) return false;
        Thread.Sleep(220);
        var enter = new INPUT[] {
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0x0D, wScan = 0, dwFlags = 0 } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0x0D, wScan = 0, dwFlags = 0x0002 } }
        };
        uint submitted = SendInput((uint)enter.Length, enter, Marshal.SizeOf(typeof(INPUT)));
        Thread.Sleep(260);
        return submitted == enter.Length;
    }
}
'@
}

$dpiMode = 'system'
try {
    if ([NativeOverlay]::SetProcessDpiAwarenessContext([IntPtr](-4))) { $dpiMode = 'per-monitor-v2' }
    else { [void][NativeOverlay]::SetProcessDPIAware(); $dpiMode = 'system-fallback' }
} catch {
    try { [void][NativeOverlay]::SetProcessDPIAware() } catch { }
    $dpiMode = 'system-fallback'
}

$script:VirtualLeft = [NativeOverlay]::GetSystemMetrics(76)
$script:VirtualTop = [NativeOverlay]::GetSystemMetrics(77)
$script:VirtualWidth = [NativeOverlay]::GetSystemMetrics(78)
$script:VirtualHeight = [NativeOverlay]::GetSystemMetrics(79)
if ($script:VirtualWidth -le 0 -or $script:VirtualHeight -le 0) { throw 'Could not read the desktop bounds.' }

# Win32 bounds and input coordinates are physical pixels; WPF uses DIPs.
# DpiScale is DIPs per physical pixel (0.6667 at 150% scaling), so physical -> DIP
# conversions multiply by it and DIP -> physical conversions divide by it.
$physicalPrimaryWidth = [NativeOverlay]::GetSystemMetrics(0)
$dipPrimaryWidth = [double][System.Windows.SystemParameters]::PrimaryScreenWidth
$script:DpiScale = 1.0
if ($physicalPrimaryWidth -gt 0 -and $dipPrimaryWidth -gt 0) {
    $script:DpiScale = [math]::Round($dipPrimaryWidth / $physicalPrimaryWidth, 4)
    if ($script:DpiScale -le 0.1 -or $script:DpiScale -gt 8) { $script:DpiScale = 1.0 }
}

$script:Hints = @{}
$script:NextId = 1
$script:Closing = $false
$script:Timer = $null
$script:Window = $null
$script:Canvas = $null
$script:Application = $null
$script:ActionWindow = $null
$script:ActionState = $null
$script:AmbientLayer = $null
$script:AmbientActive = $false
$script:AmbientMode = 'idle'
$script:CursorLayer = $null
$script:CursorVisible = $false
$script:CursorX = 0.0
$script:CursorY = 0.0
$script:CursorPosInitialized = $false
$script:CursorTag = $null

function Get-Brush([string]$Hex) {
    $brush = [System.Windows.Media.BrushConverter]::new().ConvertFromString($Hex)
    if ($null -eq $brush) { throw "Invalid brush: $Hex" }
    return $brush
}

function Convert-X([double]$PhysicalX) { return ($PhysicalX - $script:VirtualLeft) * $script:DpiScale }
function Convert-Y([double]$PhysicalY) { return ($PhysicalY - $script:VirtualTop) * $script:DpiScale }

function Has-Value($Object, [string]$Name) {
    if ($null -eq $Object) { return $false }
    $prop = $Object.PSObject.Properties[$Name]
    return ($null -ne $prop) -and ($null -ne $prop.Value)
}

function Get-Number($Object, [string]$Name, [double]$Default, [double]$Min, [double]$Max) {
    if (-not (Has-Value $Object $Name)) { return $Default }
    try { $value = [double]$Object.$Name } catch { throw "$Name must be a number." }
    if ([double]::IsNaN($value) -or [double]::IsInfinity($value)) { throw "$Name must be finite." }
    if ($value -lt $Min -or $value -gt $Max) { throw "$Name must be between $Min and $Max." }
    return $value
}

function Remove-HintLayer([string]$Id) {
    if ($script:Hints.ContainsKey($Id)) {
        $entry = $script:Hints[$Id]
        if ($null -ne $entry.Layer) { [void]$script:Canvas.Children.Remove($entry.Layer) }
        $script:Hints.Remove($Id)
    }
    if ($null -ne $script:ActionState -and $script:ActionState.Id -eq $Id) { Close-ActionWindow }
}

function Update-OverlayWindowVisibility {
    if ($null -eq $script:Window) { return }
    $shouldShow = ($script:Hints.Count -gt 0) -or $script:AmbientActive -or $script:CursorVisible
    if ($shouldShow) {
        if (-not $script:Window.IsVisible) { $script:Window.Show() }
        $script:Window.Topmost = $true
    } elseif ($script:Window.IsVisible) {
        $script:Window.Hide()
    }
}

function Hide-AiCursor {
    if ($null -ne $script:CursorLayer -and $null -ne $script:Canvas) {
        [void]$script:Canvas.Children.Remove($script:CursorLayer)
    }
    $script:CursorLayer = $null
    $script:CursorTag = $null
    $script:CursorVisible = $false
}

function Set-AmbientGlow($Cmd) {
    $active = $false
    if (Has-Value $Cmd 'active') { $active = [bool]$Cmd.active }
    $mode = 'listening'
    if (Has-Value $Cmd 'mode') { $mode = ([string]$Cmd.mode).Trim().ToLowerInvariant() }
    if ($mode -notin @('listening', 'thinking', 'acting', 'idle')) { $mode = 'listening' }

    if ($null -ne $script:AmbientLayer -and $null -ne $script:Canvas) {
        [void]$script:Canvas.Children.Remove($script:AmbientLayer)
    }
    $script:AmbientLayer = $null
    $script:AmbientActive = $active
    $script:AmbientMode = $(if ($active) { $mode } else { 'idle' })

    if ($active) {
        $scale = $script:DpiScale
        $w = $script:VirtualWidth * $scale
        $h = $script:VirtualHeight * $scale
        $strokeHex = '#CC38BDF8'
        $glowHex = '#FF38BDF8'
        $innerHex = '#2238BDF8'
        if ($mode -eq 'thinking') {
            $strokeHex = '#CC818CF8'; $glowHex = '#FF818CF8'; $innerHex = '#22818CF8'
        } elseif ($mode -eq 'acting') {
            $strokeHex = '#CC34D399'; $glowHex = '#FF34D399'; $innerHex = '#2234D399'
        }

        $layer = [System.Windows.Controls.Canvas]::new()
        $layer.Width = $w; $layer.Height = $h; $layer.IsHitTestVisible = $false
        [System.Windows.Controls.Panel]::SetZIndex($layer, 10)

        # Soft outer screen-edge aura + crisp luminous hairline, like Skydive active screen sharing.
        $outer = [System.Windows.Shapes.Rectangle]::new()
        $outer.Width = [math]::Max(10, $w - 4 * $scale)
        $outer.Height = [math]::Max(10, $h - 4 * $scale)
        $outer.RadiusX = 14 * $scale; $outer.RadiusY = 14 * $scale
        $outer.Fill = [System.Windows.Media.Brushes]::Transparent
        $outer.Stroke = Get-Brush $innerHex
        $outer.StrokeThickness = 14 * $scale
        $outer.IsHitTestVisible = $false
        [System.Windows.Controls.Canvas]::SetLeft($outer, 2 * $scale)
        [System.Windows.Controls.Canvas]::SetTop($outer, 2 * $scale)
        [void]$layer.Children.Add($outer)

        $rim = [System.Windows.Shapes.Rectangle]::new()
        $rim.Width = [math]::Max(10, $w - 3 * $scale)
        $rim.Height = [math]::Max(10, $h - 3 * $scale)
        $rim.RadiusX = 12 * $scale; $rim.RadiusY = 12 * $scale
        $rim.Fill = [System.Windows.Media.Brushes]::Transparent
        $rim.Stroke = Get-Brush $strokeHex
        $rim.StrokeThickness = 3.2 * $scale
        $rim.IsHitTestVisible = $false
        $eff = [System.Windows.Media.Effects.DropShadowEffect]::new()
        $eff.BlurRadius = 22 * $scale; $eff.ShadowDepth = 0; $eff.Direction = 0
        $eff.Color = [System.Windows.Media.ColorConverter]::ConvertFromString($glowHex)
        $eff.Opacity = 0.85
        $rim.Effect = $eff
        [System.Windows.Controls.Canvas]::SetLeft($rim, 1.5 * $scale)
        [System.Windows.Controls.Canvas]::SetTop($rim, 1.5 * $scale)
        [void]$layer.Children.Add($rim)

        $pulse = [System.Windows.Media.Animation.DoubleAnimation]::new(0.42, 0.92, [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(1300)))
        $pulse.AutoReverse = $true
        $pulse.RepeatBehavior = [System.Windows.Media.Animation.RepeatBehavior]::Forever
        $layer.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $pulse)

        $script:AmbientLayer = $layer
        [void]$script:Canvas.Children.Add($layer)
    }
    Update-OverlayWindowVisibility
    Write-DaemonLog ("ambient active={0} mode={1}" -f $script:AmbientActive, $script:AmbientMode)
    return @{ ok = $true; action = 'ambient'; active = $script:AmbientActive; mode = $script:AmbientMode }
}

function Set-AiCursor($Cmd) {
    $visible = $true
    if (Has-Value $Cmd 'visible') { $visible = [bool]$Cmd.visible }
    if (-not $visible) {
        Hide-AiCursor
        Update-OverlayWindowVisibility
        Write-DaemonLog 'cursor visible=False'
        return @{ ok = $true; action = 'cursor'; visible = $false }
    }
    $tx = Get-Number $Cmd 'x' ($script:VirtualLeft + $script:VirtualWidth / 2.0) -100000 100000
    $ty = Get-Number $Cmd 'y' ($script:VirtualTop + $script:VirtualHeight / 2.0) -100000 100000
    $tagText = 'Sky'
    if (Has-Value $Cmd 'label') {
        $rawTag = ([string]$Cmd.label).Trim()
        if ($rawTag.Length -gt 0) { $tagText = $rawTag.Substring(0, [math]::Min(28, $rawTag.Length)) }
    }
    $ripple = $false
    if (Has-Value $Cmd 'ripple') { $ripple = [bool]$Cmd.ripple }
    $colorMode = 'guide'
    if (Has-Value $Cmd 'mode') { $colorMode = ([string]$Cmd.mode).Trim().ToLowerInvariant() }

    $scale = $script:DpiScale
    $accentHex = $(if ($colorMode -eq 'act') { '#FF34D399' } else { '#FF38BDF8' })
    $badgeBgHex = $(if ($colorMode -eq 'act') { '#EB064E3B' } else { '#EB0C1A2E' })

    if ($null -eq $script:CursorLayer) {
        $holder = [System.Windows.Controls.Canvas]::new()
        $holder.IsHitTestVisible = $false
        [System.Windows.Controls.Panel]::SetZIndex($holder, 900)

        # Vector AI pointer cursor (tip at 0,0)
        $ptrGeo = [System.Windows.Media.StreamGeometry]::new()
        $pc = $ptrGeo.Open()
        $pc.BeginFigure([System.Windows.Point]::new(0, 0), $true, $true)
        $pc.LineTo([System.Windows.Point]::new(0, 24 * $scale), $true, $true)
        $pc.LineTo([System.Windows.Point]::new(6.8 * $scale, 18.2 * $scale), $true, $true)
        $pc.LineTo([System.Windows.Point]::new(11.6 * $scale, 27.5 * $scale), $true, $true)
        $pc.LineTo([System.Windows.Point]::new(15.2 * $scale, 25.6 * $scale), $true, $true)
        $pc.LineTo([System.Windows.Point]::new(10.5 * $scale, 16.5 * $scale), $true, $true)
        $pc.LineTo([System.Windows.Point]::new(18.5 * $scale, 16.2 * $scale), $true, $true)
        $pc.Close()
        $ptrGeo.Freeze()

        $ptr = [System.Windows.Shapes.Path]::new()
        $ptr.Data = $ptrGeo
        $ptr.Fill = Get-Brush '#FFFFFFFF'
        $ptr.Stroke = Get-Brush $accentHex
        $ptr.StrokeThickness = 2.0 * $scale
        $ptr.StrokeLineJoin = [System.Windows.Media.PenLineJoin]::Round
        $ptr.IsHitTestVisible = $false
        $ptrGlow = [System.Windows.Media.Effects.DropShadowEffect]::new()
        $ptrGlow.BlurRadius = 12 * $scale; $ptrGlow.ShadowDepth = 1; $ptrGlow.Opacity = 0.85
        $ptrGlow.Color = [System.Windows.Media.ColorConverter]::ConvertFromString($accentHex)
        $ptr.Effect = $ptrGlow
        [void]$holder.Children.Add($ptr)

        $badge = [System.Windows.Controls.Border]::new()
        $badge.CornerRadius = [System.Windows.CornerRadius]::new(9 * $scale)
        $badge.Padding = [System.Windows.Thickness]::new(9 * $scale, 3 * $scale, 9 * $scale, 4 * $scale)
        $badge.Background = Get-Brush $badgeBgHex
        $badge.BorderBrush = Get-Brush $accentHex
        $badge.BorderThickness = [System.Windows.Thickness]::new(1.2)
        $badge.IsHitTestVisible = $false
        $tb = [System.Windows.Controls.TextBlock]::new()
        $tb.Text = $tagText
        $tb.Foreground = Get-Brush '#FFF8FAFC'
        $tb.FontFamily = [System.Windows.Media.FontFamily]::new('Segoe UI')
        $tb.FontSize = 12.5 * $scale
        $tb.FontWeight = [System.Windows.FontWeights]::SemiBold
        $badge.Child = $tb
        [System.Windows.Controls.Canvas]::SetLeft($badge, 18 * $scale)
        [System.Windows.Controls.Canvas]::SetTop($badge, 18 * $scale)
        [void]$holder.Children.Add($badge)

        $script:CursorLayer = $holder
        $script:CursorTag = $tb
        [void]$script:Canvas.Children.Add($holder)
    } else {
        if ($null -ne $script:CursorTag) { $script:CursorTag.Text = $tagText }
    }

    $destX = Convert-X $tx
    $destY = Convert-Y $ty
    if (-not $script:CursorPosInitialized) {
        [System.Windows.Controls.Canvas]::SetLeft($script:CursorLayer, $destX)
        [System.Windows.Controls.Canvas]::SetTop($script:CursorLayer, $destY)
        $script:CursorPosInitialized = $true
    } else {
        $fromX = Convert-X $script:CursorX
        $fromY = Convert-Y $script:CursorY
        $ease = [System.Windows.Media.Animation.CubicEase]::new()
        $ease.EasingMode = [System.Windows.Media.Animation.EasingMode]::EaseOut
        $dur = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(320))
        $ax = [System.Windows.Media.Animation.DoubleAnimation]::new($fromX, $destX, $dur)
        $ax.EasingFunction = $ease
        $ay = [System.Windows.Media.Animation.DoubleAnimation]::new($fromY, $destY, $dur)
        $ay.EasingFunction = $ease
        $script:CursorLayer.BeginAnimation([System.Windows.Controls.Canvas]::LeftProperty, $ax)
        $script:CursorLayer.BeginAnimation([System.Windows.Controls.Canvas]::TopProperty, $ay)
    }
    $script:CursorX = $tx; $script:CursorY = $ty; $script:CursorVisible = $true

    if ($ripple) {
        $ring = [System.Windows.Shapes.Ellipse]::new()
        $ring.Width = 14 * $scale; $ring.Height = 14 * $scale
        $ring.Fill = [System.Windows.Media.Brushes]::Transparent
        $ring.Stroke = Get-Brush $accentHex
        $ring.StrokeThickness = 3.0 * $scale
        $ring.IsHitTestVisible = $false
        $ring.RenderTransformOrigin = [System.Windows.Point]::new(0.5, 0.5)
        $st = [System.Windows.Media.ScaleTransform]::new(1.0, 1.0)
        $ring.RenderTransform = $st
        [System.Windows.Controls.Canvas]::SetLeft($ring, $destX - 7 * $scale)
        [System.Windows.Controls.Canvas]::SetTop($ring, $destY - 7 * $scale)
        [System.Windows.Controls.Panel]::SetZIndex($ring, 880)
        [void]$script:Canvas.Children.Add($ring)

        $rdur = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(650))
        $sAnim = [System.Windows.Media.Animation.DoubleAnimation]::new(1.0, 4.2, $rdur)
        $oAnim = [System.Windows.Media.Animation.DoubleAnimation]::new(0.95, 0.0, $rdur)
        $canvasRef = $script:Canvas
        $ringRef = $ring
        $oAnim.Add_Completed({ try { [void]$canvasRef.Children.Remove($ringRef) } catch { } })
        $st.BeginAnimation([System.Windows.Media.ScaleTransform]::ScaleXProperty, $sAnim)
        $st.BeginAnimation([System.Windows.Media.ScaleTransform]::ScaleYProperty, $sAnim)
        $ring.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $oAnim)
    }

    Update-OverlayWindowVisibility
    Write-DaemonLog ("cursor visible=True x={0} y={1} ripple={2}" -f [int]$tx, [int]$ty, $ripple)
    return @{ ok = $true; action = 'cursor'; visible = $true; x = [int][math]::Round($tx); y = [int][math]::Round($ty) }
}

function Clear-Hints {
    $ids = @($script:Hints.Keys)
    foreach ($hintId in $ids) { Remove-HintLayer ([string]$hintId) }
    Close-ActionWindow
    Hide-AiCursor
    Update-OverlayWindowVisibility
}

function New-Dash([double]$Len) {
    $dc = [System.Windows.Media.DoubleCollection]::new()
    [void]$dc.Add($Len)
    [void]$dc.Add($Len)
    return ,$dc
}

function New-ArrowGeometry([double]$X1, [double]$Y1, [double]$X2, [double]$Y2) {
    $dx = $X2 - $X1
    $dy = $Y2 - $Y1
    $length = [math]::Sqrt($dx * $dx + $dy * $dy)
    if ($length -lt 18) { throw 'Arrow is too short; move the card or arrow target farther apart.' }
    $ux = $dx / $length
    $uy = $dy / $length
    $perpX = -$uy
    $perpY = $ux
    $scale = $script:DpiScale

    # Graceful hand-drawn curve: bow slightly perpendicular to the shaft (organic pencil sweep)
    $curveMag = [math]::Min(36.0, [math]::Max(10.0, $length * 0.16))
    # Prefer bowing slightly upward when mostly horizontal for a natural wrist arc
    if ($perpY -gt 0) { $bowSign = -1.0 } else { $bowSign = 1.0 }
    $ctrlX = ($X1 + $X2) / 2.0 + $perpX * $curveMag * $bowSign
    $ctrlY = ($Y1 + $Y2) / 2.0 + $perpY * $curveMag * $bowSign

    # Tangent at the tip (t = 1 on quadratic Bezier: P2 - P1)
    $tdx = $X2 - $ctrlX
    $tdy = $Y2 - $ctrlY
    $tlen = [math]::Sqrt($tdx * $tdx + $tdy * $tdy)
    if ($tlen -lt 0.001) { $tux = $ux; $tuy = $uy } else { $tux = $tdx / $tlen; $tuy = $tdy / $tlen }
    $tpx = -$tuy; $tpy = $tux

    $headLength = [math]::Min(22.0, $length * 0.40)
    $headSpread = $headLength * 0.56
    $tip = [System.Windows.Point]::new((Convert-X $X2), (Convert-Y $Y2))
    $start = [System.Windows.Point]::new((Convert-X $X1), (Convert-Y $Y1))
    $ctrl = [System.Windows.Point]::new((Convert-X $ctrlX), (Convert-Y $ctrlY))

    # Hand-drawn open chevron wings (slight organic asymmetry like a real pencil stroke)
    $wingL = [System.Windows.Point]::new((Convert-X ($X2 - $tux * $headLength + $tpx * $headSpread)), (Convert-Y ($Y2 - $tuy * $headLength + $tpy * $headSpread)))
    $wingR = [System.Windows.Point]::new((Convert-X ($X2 - $tux * ($headLength * 0.94) - $tpx * ($headSpread * 0.96))), (Convert-Y ($Y2 - $tuy * ($headLength * 0.94) - $tpy * ($headSpread * 0.96))))
    $wingLCtrl = [System.Windows.Point]::new((Convert-X ($X2 - $tux * ($headLength * 0.48) + $tpx * ($headSpread * 0.38))), (Convert-Y ($Y2 - $tuy * ($headLength * 0.48) + $tpy * ($headSpread * 0.38))))
    $wingRCtrl = [System.Windows.Point]::new((Convert-X ($X2 - $tux * ($headLength * 0.46) - $tpx * ($headSpread * 0.34))), (Convert-Y ($Y2 - $tuy * ($headLength * 0.46) - $tpy * ($headSpread * 0.34))))

    $shaftGeo = [System.Windows.Media.StreamGeometry]::new()
    $sc = $shaftGeo.Open()
    $sc.BeginFigure($start, $false, $false)
    $sc.QuadraticBezierTo($ctrl, $tip, $true, $true)
    $sc.Close()
    $shaftGeo.Freeze()

    $headGeo = [System.Windows.Media.StreamGeometry]::new()
    $hc = $headGeo.Open()
    $hc.BeginFigure($wingL, $false, $false)
    $hc.QuadraticBezierTo($wingLCtrl, $tip, $true, $true)
    $hc.QuadraticBezierTo($wingRCtrl, $wingR, $true, $true)
    $hc.Close()
    $headGeo.Freeze()

    # Dash units in WPF are multiples of StrokeThickness; animate StrokeDashOffset to draw the pencil stroke live!
    $approxDipLen = ($length * 1.15) * $scale
    $shaftThick = 4.2 * $scale
    $haloThick = 9.2 * $scale
    $dashUnits = [math]::Max(12.0, ($approxDipLen / $shaftThick) + 4.0)
    $haloDashUnits = [math]::Max(8.0, ($approxDipLen / $haloThick) + 4.0)
    $headDashUnits = [math]::Max(10.0, (($headLength * 2.5 * $scale) / $shaftThick) + 4.0)

    $ease = [System.Windows.Media.Animation.CubicEase]::new()
    $ease.EasingMode = [System.Windows.Media.Animation.EasingMode]::EaseOut
    $drawDur = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(320))
    $headDur = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(180))

    $halo = [System.Windows.Shapes.Path]::new()
    $halo.Data = $shaftGeo
    $halo.Stroke = Get-Brush '#D80B1220'
    $halo.StrokeThickness = $haloThick
    $halo.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $halo.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $halo.StrokeDashArray = New-Dash $haloDashUnits
    $halo.StrokeDashOffset = $haloDashUnits
    $halo.IsHitTestVisible = $false
    $ha = [System.Windows.Media.Animation.DoubleAnimation]::new($haloDashUnits, 0.0, $drawDur)
    $ha.EasingFunction = $ease
    $halo.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $ha)

    $shaft = [System.Windows.Shapes.Path]::new()
    $shaft.Data = $shaftGeo
    $shaft.Stroke = Get-Brush '#FFFFD769'
    $shaft.StrokeThickness = $shaftThick
    $shaft.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $shaft.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $shaft.StrokeDashArray = New-Dash $dashUnits
    $shaft.StrokeDashOffset = $dashUnits
    $shaft.IsHitTestVisible = $false
    $sglow = [System.Windows.Media.Effects.DropShadowEffect]::new()
    $sglow.BlurRadius = 10 * $scale; $sglow.ShadowDepth = 0; $sglow.Opacity = 0.72
    $sglow.Color = [System.Windows.Media.ColorConverter]::ConvertFromString('#FFFFC857')
    $shaft.Effect = $sglow
    $sa = [System.Windows.Media.Animation.DoubleAnimation]::new($dashUnits, 0.0, $drawDur)
    $sa.EasingFunction = $ease
    $shaft.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $sa)

    $outline = [System.Windows.Shapes.Path]::new()
    $outline.Data = $headGeo
    $outline.Stroke = Get-Brush '#D80B1220'
    $outline.StrokeThickness = 8.4 * $scale
    $outline.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $outline.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $outline.StrokeLineJoin = [System.Windows.Media.PenLineJoin]::Round
    $outline.StrokeDashArray = New-Dash $headDashUnits
    $outline.StrokeDashOffset = $headDashUnits
    $outline.IsHitTestVisible = $false
    $oa = [System.Windows.Media.Animation.DoubleAnimation]::new($headDashUnits, 0.0, $headDur)
    $oa.BeginTime = [TimeSpan]::FromMilliseconds(220)
    $oa.EasingFunction = $ease
    $outline.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $oa)

    $head = [System.Windows.Shapes.Path]::new()
    $head.Data = $headGeo
    $head.Stroke = Get-Brush '#FFFFDF7E'
    $head.StrokeThickness = $shaftThick
    $head.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $head.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $head.StrokeLineJoin = [System.Windows.Media.PenLineJoin]::Round
    $head.StrokeDashArray = New-Dash $headDashUnits
    $head.StrokeDashOffset = $headDashUnits
    $head.IsHitTestVisible = $false
    $hda = [System.Windows.Media.Animation.DoubleAnimation]::new($headDashUnits, 0.0, $headDur)
    $hda.BeginTime = [TimeSpan]::FromMilliseconds(220)
    $hda.EasingFunction = $ease
    $head.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $hda)

    return @{ Halo = $halo; Shaft = $shaft; Outline = $outline; Head = $head }
}

function Get-TargetFrame([double]$RectX, [double]$RectY, [double]$RectW, [double]$RectH) {
    # Keep the centreline inside the desktop even when an element touches or extends past an edge.
    # Two physical pixels leave room for the rim stroke and its antialiasing on every side.
    $inset = 2.0
    $minLeft = [double]$script:VirtualLeft + $inset
    $minTop = [double]$script:VirtualTop + $inset
    $maxRight = [double]$script:VirtualLeft + [double]$script:VirtualWidth - $inset
    $maxBottom = [double]$script:VirtualTop + [double]$script:VirtualHeight - $inset
    $left = [math]::Max($minLeft, [math]::Min($RectX - 6.0, $maxRight))
    $top = [math]::Max($minTop, [math]::Min($RectY - 6.0, $maxBottom))
    $right = [math]::Max($left + 1.0, [math]::Min($RectX + $RectW + 6.0, $maxRight))
    $bottom = [math]::Max($top + 1.0, [math]::Min($RectY + $RectH + 6.0, $maxBottom))
    return @{ Left = $left; Top = $top; Right = $right; Bottom = $bottom }
}

function New-SketchLoopGeometry([double]$L, [double]$T, [double]$W, [double]$H, [double]$Jitter) {
    # Hand-drawn organic pencil loop around a UI button with natural curved sides and slight end overlap.
    $r = $L + $W; $b = $T + $H
    $cx = $L + $W * 0.5; $cy = $T + $H * 0.5
    $bw = [math]::Min(10.0, [math]::Max(2.2, $W * 0.045))
    $bh = [math]::Min(10.0, [math]::Max(2.2, $H * 0.09))
    $j = $Jitter

    $geo = [System.Windows.Media.StreamGeometry]::new()
    $ctx = $geo.Open()
    # Start near top-left with slight natural hand entry
    $p0 = [System.Windows.Point]::new($L + $W * 0.14 - $j, $T - 1.5 * $j)
    $ctx.BeginFigure($p0, $false, $false)
    # Top sweep -> top-right corner
    $ctx.BezierTo(
        [System.Windows.Point]::new($cx - $W * 0.10, $T - $bh * 0.55 - $j),
        [System.Windows.Point]::new($r - $W * 0.04, $T - $bh * 0.35 + $j),
        [System.Windows.Point]::new($r + $bw * 0.35, $T + $H * 0.18), $true, $true)
    # Right sweep -> bottom-right corner
    $ctx.BezierTo(
        [System.Windows.Point]::new($r + $bw * 0.65 + $j, $cy + $H * 0.06),
        [System.Windows.Point]::new($r + $bw * 0.25, $b + $bh * 0.35),
        [System.Windows.Point]::new($r - $W * 0.16, $b + $bh * 0.30 + $j), $true, $true)
    # Bottom sweep -> bottom-left corner
    $ctx.BezierTo(
        [System.Windows.Point]::new($cx + $W * 0.08, $b + $bh * 0.55),
        [System.Windows.Point]::new($L + $W * 0.04, $b + $bh * 0.30 - $j),
        [System.Windows.Point]::new($L - $bw * 0.40, $b - $H * 0.18), $true, $true)
    # Left sweep -> back past start with hand-sketched overshoot!
    $ctx.BezierTo(
        [System.Windows.Point]::new($L - $bw * 0.65 - $j, $cy - $H * 0.08),
        [System.Windows.Point]::new($L - $bw * 0.15, $T - $bh * 0.45 + $j),
        [System.Windows.Point]::new($L + $W * 0.28 + $j, $T + 1.8 * $j), $true, $true)
    $ctx.Close()
    $geo.Freeze()
    return $geo
}

function New-TargetHighlight([double]$RectX, [double]$RectY, [double]$RectW, [double]$RectH) {
    # Hand-drawn glowing pencil circle/loop around the button, animated stroke-by-stroke like Skydive!
    $visual = [System.Windows.Controls.Canvas]::new()
    $visual.IsHitTestVisible = $false
    $scale = $script:DpiScale
    $frame = Get-TargetFrame $RectX $RectY $RectW $RectH
    $frameW = ($frame.Right - $frame.Left) * $scale
    $frameH = ($frame.Bottom - $frame.Top) * $scale
    $left = Convert-X $frame.Left
    $top = Convert-Y $frame.Top
    $radius = [math]::Min(14.0 * $scale, [math]::Min($frameW, $frameH) * 0.38)

    # 1. Soft warm tint inside the circled button
    $wash = [System.Windows.Shapes.Rectangle]::new()
    $wash.Width = $frameW; $wash.Height = $frameH
    $wash.RadiusX = $radius; $wash.RadiusY = $radius
    $wash.Fill = Get-Brush '#16FFD769'
    $wash.StrokeThickness = 0
    $wash.IsHitTestVisible = $false
    [System.Windows.Controls.Canvas]::SetLeft($wash, $left)
    [System.Windows.Controls.Canvas]::SetTop($wash, $top)
    [void]$visual.Children.Add($wash)

    $loop1 = New-SketchLoopGeometry $left $top $frameW $frameH (1.6 * $scale)
    $loop2 = New-SketchLoopGeometry ($left - 1.2 * $scale) ($top + 1.0 * $scale) ($frameW + 2.4 * $scale) ($frameH - 1.6 * $scale) (-1.8 * $scale)

    $perim = 2.0 * ($frameW + $frameH) * 1.25
    $thickMain = 3.6 * $scale
    $thickBack = 7.4 * $scale
    $thickSecond = 2.1 * $scale
    $dashMain = [math]::Max(16.0, ($perim / $thickMain) + 6.0)
    $dashBack = [math]::Max(12.0, ($perim / $thickBack) + 6.0)
    $dashSecond = [math]::Max(20.0, ($perim / $thickSecond) + 6.0)

    $ease = [System.Windows.Media.Animation.CubicEase]::new()
    $ease.EasingMode = [System.Windows.Media.Animation.EasingMode]::EaseOut
    $dur1 = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(440))
    $dur2 = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(380))

    # 2. Dark contrast sketch backing so the pencil line pops on light & dark apps
    $backing = [System.Windows.Shapes.Path]::new()
    $backing.Data = $loop1
    $backing.Stroke = Get-Brush '#CC0B1220'
    $backing.StrokeThickness = $thickBack
    $backing.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $backing.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $backing.StrokeDashArray = New-Dash $dashBack
    $backing.StrokeDashOffset = $dashBack
    $backing.IsHitTestVisible = $false
    $ba = [System.Windows.Media.Animation.DoubleAnimation]::new($dashBack, 0.0, $dur1)
    $ba.EasingFunction = $ease
    $backing.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $ba)
    [void]$visual.Children.Add($backing)

    # 3. Primary luminous hand-drawn pencil loop
    $rim = [System.Windows.Shapes.Path]::new()
    $rim.Data = $loop1
    $rim.Stroke = Get-Brush '#FFFFD769'
    $rim.StrokeThickness = $thickMain
    $rim.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $rim.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $rim.StrokeDashArray = New-Dash $dashMain
    $rim.StrokeDashOffset = $dashMain
    $rim.IsHitTestVisible = $false
    $glow = [System.Windows.Media.Effects.DropShadowEffect]::new()
    $glow.BlurRadius = 15 * $scale; $glow.ShadowDepth = 0; $glow.Direction = 0
    $glow.Color = [System.Windows.Media.ColorConverter]::ConvertFromString('#FFFFC857')
    $glow.Opacity = 0.90
    $rim.Effect = $glow
    $ra = [System.Windows.Media.Animation.DoubleAnimation]::new($dashMain, 0.0, $dur1)
    $ra.EasingFunction = $ease
    $rim.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $ra)
    [void]$visual.Children.Add($rim)

    # 4. Second delicate pencil over-stroke (sketched 130ms later for authentic hand-drawn feel)
    $sketch2 = [System.Windows.Shapes.Path]::new()
    $sketch2.Data = $loop2
    $sketch2.Stroke = Get-Brush '#B8FFE8A3'
    $sketch2.StrokeThickness = $thickSecond
    $sketch2.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $sketch2.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $sketch2.StrokeDashArray = New-Dash $dashSecond
    $sketch2.StrokeDashOffset = $dashSecond
    $sketch2.IsHitTestVisible = $false
    $s2a = [System.Windows.Media.Animation.DoubleAnimation]::new($dashSecond, 0.0, $dur2)
    $s2a.BeginTime = [TimeSpan]::FromMilliseconds(130)
    $s2a.EasingFunction = $ease
    $sketch2.BeginAnimation([System.Windows.Shapes.Shape]::StrokeDashOffsetProperty, $s2a)
    [void]$visual.Children.Add($sketch2)

    # Subtle living glow pulse on the second pass
    $breath = [System.Windows.Media.Animation.DoubleAnimation]::new(0.45, 0.92, [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(1200)))
    $breath.AutoReverse = $true
    $breath.RepeatBehavior = [System.Windows.Media.Animation.RepeatBehavior]::Forever
    $sketch2.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $breath)
    return $visual
}

function Get-RegionTip([double]$CardCenterX, [double]$CardCenterY, [double]$Left, [double]$Top, [double]$Right, [double]$Bottom) {
    # Nearest point on the outlined frame to the card centre. Outside the frame this is
    # the perpendicular clamp, so a card to the left meets the middle of the left rim.
    if ($CardCenterX -lt $Left -or $CardCenterX -gt $Right -or $CardCenterY -lt $Top -or $CardCenterY -gt $Bottom) {
        return @{ X = [math]::Max($Left, [math]::Min($CardCenterX, $Right)); Y = [math]::Max($Top, [math]::Min($CardCenterY, $Bottom)) }
    }
    $toLeft = $CardCenterX - $Left; $toRight = $Right - $CardCenterX
    $toTop = $CardCenterY - $Top; $toBottom = $Bottom - $CardCenterY
    $nearest = [math]::Min([math]::Min($toLeft, $toRight), [math]::Min($toTop, $toBottom))
    if ($nearest -eq $toLeft) { return @{ X = $Left; Y = $CardCenterY } }
    if ($nearest -eq $toRight) { return @{ X = $Right; Y = $CardCenterY } }
    if ($nearest -eq $toTop) { return @{ X = $CardCenterX; Y = $Top } }
    return @{ X = $CardCenterX; Y = $Bottom }
}

function Get-CardPlacement([double]$RectX, [double]$RectY, [double]$RectW, [double]$RectH, [double]$CardW, [double]$CardH, [double]$Dx, [double]$Dy, $ExistingHints) {
    # Four sides of the real element plus quiet screen corners. Prefer no overlap with
    # the target or another caption, a short readable arrow and good orthogonal alignment.
    $vx = [double]$script:VirtualLeft; $vy = [double]$script:VirtualTop
    $edge = 24.0; $gap = 52.0
    $minX = $vx + $edge; $maxX = [math]::Max($minX, $vx + $script:VirtualWidth - $CardW - $edge)
    $minY = $vy + $edge; $maxY = [math]::Max($minY, $vy + $script:VirtualHeight - $CardH - $edge)
    $tcx = $RectX + $RectW / 2.0; $tcy = $RectY + $RectH / 2.0; $tb = $RectY + $RectH; $tr = $RectX + $RectW
    $candidates = @()
    $candidates += @{ Name = 'above'; X = $tcx - $CardW / 2.0; Y = $RectY - $gap - $CardH; Pref = 0.0 }
    $candidates += @{ Name = 'below'; X = $tcx - $CardW / 2.0; Y = $tb + $gap; Pref = 5.0 }
    $candidates += @{ Name = 'right'; X = $tr + $gap; Y = $tcy - $CardH / 2.0; Pref = 3.0 }
    $candidates += @{ Name = 'left'; X = $RectX - $gap - $CardW; Y = $tcy - $CardH / 2.0; Pref = 3.0 }
    $candidates += @{ Name = 'corner-top-left'; X = $minX; Y = $minY; Pref = 6.0 }
    $candidates += @{ Name = 'corner-top-right'; X = $maxX; Y = $minY; Pref = 6.0 }
    $candidates += @{ Name = 'corner-bottom-left'; X = $minX; Y = $maxY; Pref = 6.0 }
    $candidates += @{ Name = 'corner-bottom-right'; X = $maxX; Y = $maxY; Pref = 6.0 }

    $best = $null; $bestScore = [double]::PositiveInfinity
    foreach ($c in $candidates) {
        $cx = [math]::Max($minX, [math]::Min($c.X + $Dx, $maxX))
        $cy = [math]::Max($minY, [math]::Min($c.Y + $Dy, $maxY))
        $frame = Get-TargetFrame $RectX $RectY $RectW $RectH
        $tip = Get-RegionTip ($cx + $CardW / 2.0) ($cy + $CardH / 2.0) $frame.Left $frame.Top $frame.Right $frame.Bottom
        $adx = $tip.X - ($cx + $CardW / 2.0); $ady = $tip.Y - ($cy + $CardH / 2.0)
        if ([math]::Abs($adx) -lt 0.001 -and [math]::Abs($ady) -lt 0.001) { continue }
        $txs = [double]::PositiveInfinity; $tys = [double]::PositiveInfinity
        if ([math]::Abs($adx) -gt 0.000001) { $txs = ($CardW / 2.0) / [math]::Abs($adx) }
        if ([math]::Abs($ady) -gt 0.000001) { $tys = ($CardH / 2.0) / [math]::Abs($ady) }
        $t = [math]::Min($txs, $tys)
        if ($t -ge 0.999) { continue }
        $arrowLen = [math]::Sqrt($adx * $adx + $ady * $ady) * (1.0 - $t)
        if ($arrowLen -lt 20.0) { continue }
        $ix = [math]::Max(0.0, [math]::Min($cx + $CardW, $tr) - [math]::Max($cx, $RectX))
        $iy = [math]::Max(0.0, [math]::Min($cy + $CardH, $tb) - [math]::Max($cy, $RectY))
        $overlap = $ix * $iy
        $otherOverlap = 0.0
        foreach ($other in $ExistingHints) {
            $ox = [math]::Max(0.0, [math]::Min($cx + $CardW, [double]$other.X + [double]$other.Width) - [math]::Max($cx, [double]$other.X))
            $oy = [math]::Max(0.0, [math]::Min($cy + $CardH, [double]$other.Y + [double]$other.Height) - [math]::Max($cy, [double]$other.Y))
            $otherOverlap += $ox * $oy
        }
        $orth = 0.0
        if ($c.Name -eq 'above' -or $c.Name -eq 'below') { $orth = [math]::Abs(($cx + $CardW / 2.0) - $tcx) }
        elseif ($c.Name -eq 'left' -or $c.Name -eq 'right') { $orth = [math]::Abs(($cy + $CardH / 2.0) - $tcy) }
        # An overlap costs thousands; a clean adjacent candidate scores well under a thousand.
        $score = $arrowLen + $orth * 0.22 + [double]$c.Pref + ($overlap + $otherOverlap) * 1000.0
        if ($score -lt $bestScore) {
            $bestScore = $score
            $best = @{ X = $cx; Y = $cy; Side = $c.Name; ArrowLength = [math]::Round($arrowLen, 1) }
        }
    }
    if ($null -eq $best) { throw 'No room for a caption arrow beside target_rect; provide an explicit x,y or arrow_from.' }
    return $best
}

function Close-ActionWindow {
    $window = $script:ActionWindow
    $script:ActionWindow = $null
    $script:ActionState = $null
    if ($null -ne $window) { try { $window.Close() } catch { } }
}

function Invoke-OverlayAction {
    $state = $script:ActionState
    if ($null -eq $state -or -not $state.Active -or $state.Busy) { return }
    $state.Busy = $true
    try {
        $state.Button.IsEnabled = $false
        $pages = @($state.Pages)
        if ($state.PageIndex -ge $pages.Count) { throw 'No local pages remain.' }
        $hint = $script:Hints[$state.Id]
        if ($null -eq $hint -or $null -eq $hint.Label) { throw 'Hint is unavailable.' }
        $hint.Label.Text = [string]$pages[$state.PageIndex]
        $state.PageIndex++
        $state.Sent = $true
        $state.Busy = $false
        if ($state.PageIndex -ge $pages.Count) {
            $state.Active = $false
            try { $state.Window.Hide() } catch { }
        } else {
            $state.Button.Content = $state.Label
            $state.Button.IsEnabled = $true
        }
        Write-DaemonLog ("action page id={0} page={1} pages={2}" -f $state.Id, $state.PageIndex, $pages.Count)
    } catch {
        $state.Busy = $false
        $state.Button.Content = 'Не применено · повторить'
        $state.Button.IsEnabled = $true
        Write-DaemonLog ("action error id={0} code=E_ACTION" -f $state.Id)
    }
}

function Show-ActionButton([string]$Id, [string]$Label, [string]$Prompt, [int]$CardX, [int]$CardY, [int]$CardWidth, [int]$CardHeight) {
    Close-ActionWindow
    $scale = $script:DpiScale
    $button = [System.Windows.Controls.Button]::new()
    $button.Content = $Label
    $button.FontFamily = [System.Windows.Media.FontFamily]::new('Segoe UI')
    $button.FontSize = 21 * $scale
    $button.FontWeight = [System.Windows.FontWeights]::SemiBold
    $button.Foreground = Get-Brush '#FF122033'
    $button.Background = Get-Brush '#FFFFD166'
    $button.BorderBrush = Get-Brush '#FFFFE7A3'
    $button.BorderThickness = [System.Windows.Thickness]::new(1.5)
    $button.Padding = [System.Windows.Thickness]::new((24 * $scale), (11 * $scale), (24 * $scale), (12 * $scale))
    $button.Cursor = [System.Windows.Input.Cursors]::Hand
    $templateText = @'
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Button}">
  <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="13" Padding="{TemplateBinding Padding}">
    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#FFFFE394"/></Trigger>
    <Trigger Property="IsPressed" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#FFF2BE56"/></Trigger>
    <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Chrome" Property="Opacity" Value="0.68"/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>
'@
    $button.Template = [System.Windows.Markup.XamlReader]::Parse($templateText)
    $button.Measure([System.Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
    $awDip = [math]::Ceiling($button.DesiredSize.Width)
    $ahDip = [math]::Ceiling($button.DesiredSize.Height)
    $aw = [int][math]::Ceiling($awDip / $scale)
    $ah = [int][math]::Ceiling($ahDip / $scale)
    $vx = [double]$script:VirtualLeft; $vy = [double]$script:VirtualTop
    $vw = [double]$script:VirtualWidth; $vh = [double]$script:VirtualHeight
    $gap = 10.0; $edge = 8.0
    $side = 'right'
    $x = $CardX + $CardWidth + $gap
    $y = $CardY + $CardHeight - $ah
    if ($x + $aw -gt $vx + $vw - $edge) {
        $x = $CardX + $CardWidth - $aw
        $y = $CardY + $CardHeight + $gap
        $side = 'below'
        if ($y + $ah -gt $vy + $vh - $edge) {
            $y = $CardY - $ah - $gap
            $side = 'above'
        }
    }
    $minX = $vx + $edge; $maxX = [math]::Max($minX, $vx + $vw - $aw - $edge)
    $minY = $vy + $edge; $maxY = [math]::Max($minY, $vy + $vh - $ah - $edge)
    $x = [math]::Round([math]::Max($minX, [math]::Min($x, $maxX)))
    $y = [math]::Round([math]::Max($minY, [math]::Min($y, $maxY)))
    $window = [System.Windows.Window]::new()
    $window.Title = 'Harness Overlay Action'
    $window.WindowStyle = [System.Windows.WindowStyle]::None
    $window.AllowsTransparency = $true
    $window.Background = [System.Windows.Media.Brushes]::Transparent
    $window.ResizeMode = [System.Windows.ResizeMode]::NoResize
    $window.ShowInTaskbar = $false
    $window.ShowActivated = $false
    $window.Topmost = $true
    $window.Focusable = $true
    $window.WindowStartupLocation = [System.Windows.WindowStartupLocation]::Manual
    $window.Width = $awDip
    $window.Height = $ahDip
    $window.Left = $x * $scale
    $window.Top = $y * $scale
    $window.Content = $button
    $pages = @([regex]::Split($Prompt, ' \|\|\| ') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($pages.Count -lt 1) { throw 'action_text must contain a non-empty local caption.' }
    $state = @{ Id = $Id; Label = $Label; Pages = $pages; PageIndex = 0; Window = $window; Button = $button; X = [int]$x; Y = [int]$y; Width = $aw; Height = $ah; Side = $side; Active = $true; Busy = $false; Sent = $false }
    $script:ActionWindow = $window
    $script:ActionState = $state
    $button.Add_Click({ try { Invoke-OverlayAction } catch { Write-DaemonLog 'action error code=E_HANDLER' } })
    $window.Show()
    return $state
}

function Show-Hint($Cmd) {
    if (-not (Has-Value $Cmd 'text')) { throw 'text is required.' }
    $text = [string]$Cmd.text
    if ([string]::IsNullOrWhiteSpace($text)) { throw 'text must not be empty.' }
    $text = $text.Trim()
    if ($text.Length -gt 1500) { throw 'text must be at most 1500 characters.' }

    $id = $null
    if (Has-Value $Cmd 'id') {
        $id = [string]$Cmd.id
        if ($id -notmatch '^[A-Za-z0-9_-]{1,32}$') { throw 'id must match [A-Za-z0-9_-]{1,32}.' }
    }

    $hasActionLabel = Has-Value $Cmd 'action_label'
    $hasActionText = Has-Value $Cmd 'action_text'
    if ($hasActionLabel -ne $hasActionText) { throw 'Provide action_label and action_text together.' }
    $hasAction = $false
    $actionLabel = ''
    $actionText = ''
    if ($hasActionLabel) {
        $actionLabel = ([string]$Cmd.action_label).Trim()
        $actionText = ([string]$Cmd.action_text).Trim()
        if ([string]::IsNullOrWhiteSpace($actionLabel) -or $actionLabel.Length -gt 48 -or $actionLabel.IndexOfAny([char[]]@([char]13, [char]10)) -ge 0) { throw 'action_label must be one line of 1 to 48 characters.' }
        if ([string]::IsNullOrWhiteSpace($actionText) -or $actionText.Length -gt 1500 -or $actionText.IndexOfAny([char[]]@([char]13, [char]10)) -ge 0) { throw 'action_text must be one line of 1 to 1500 characters.' }
        $hasAction = $true
    }

    $width = [int][math]::Round((Get-Number $Cmd 'width' 440 260 900))
    $fontSize = Get-Number $Cmd 'font_size' 21 14 40
    $dx = Get-Number $Cmd 'dx' 0 -100000 100000
    $dy = Get-Number $Cmd 'dy' 0 -100000 100000
    $hasX = Has-Value $Cmd 'x'
    $hasY = Has-Value $Cmd 'y'
    if ($hasX -ne $hasY) { throw 'Provide x and y together, or omit both to use an anchor.' }
    $inputX = 0.0
    $inputY = 0.0
    if ($hasX) {
        $inputX = Get-Number $Cmd 'x' 0 -100000 100000
        $inputY = Get-Number $Cmd 'y' 0 -100000 100000
    }
    $anchor = 'top-center'
    $hasAnchor = Has-Value $Cmd 'anchor'
    if (Has-Value $Cmd 'anchor') {
        $anchor = [string]$Cmd.anchor
        if ($anchor -notin @('top-left','top-center','top-right','center','bottom-left','bottom-center','bottom-right')) { throw 'Unknown anchor.' }
    }

    $hasRect = $false
    $rectX = 0.0; $rectY = 0.0; $rectW = 0.0; $rectH = 0.0
    if (Has-Value $Cmd 'target_rect') {
        $rect = $Cmd.target_rect
        if ($null -eq $rect -or $rect -is [string] -or $rect -is [ValueType]) { throw 'target_rect must contain x, y, width and height.' }
        $names = @($rect.PSObject.Properties | ForEach-Object { $_.Name })
        if ($names.Count -ne 4 -or -not ($names -contains 'x' -and $names -contains 'y' -and $names -contains 'width' -and $names -contains 'height')) { throw 'target_rect must contain exactly x, y, width and height.' }
        $rectX = [math]::Round((Get-Number $rect 'x' 0 -100000 100000))
        $rectY = [math]::Round((Get-Number $rect 'y' 0 -100000 100000))
        $rectW = [math]::Round((Get-Number $rect 'width' 1 1 100000))
        $rectH = [math]::Round((Get-Number $rect 'height' 1 1 100000))
        if ($rectW -lt 1 -or $rectH -lt 1) { throw 'target_rect width and height must be at least 1 pixel.' }
        if ($rectX + $rectW -le $script:VirtualLeft -or $rectX -ge $script:VirtualLeft + $script:VirtualWidth -or $rectY + $rectH -le $script:VirtualTop -or $rectY -ge $script:VirtualTop + $script:VirtualHeight) { throw 'target_rect must overlap the desktop.' }
        $hasRect = $true
    }
    $autoPlace = $false
    if (Has-Value $Cmd 'placement') {
        if ([string]$Cmd.placement -ne 'auto') { throw 'placement must be auto.' }
        if (-not $hasRect) { throw 'placement: auto requires target_rect.' }
        if ($hasX -or $hasAnchor) { throw 'placement: auto cannot be combined with anchor or x,y.' }
        $autoPlace = $true
    }
    if ($hasRect -and -not $hasX -and -not $hasAnchor) { $autoPlace = $true }

    $hasToX = Has-Value $Cmd 'arrow_to_x'
    $hasToY = Has-Value $Cmd 'arrow_to_y'
    if ($hasToX -ne $hasToY) { throw 'Provide arrow_to_x and arrow_to_y together.' }
    if (-not $hasToX -and -not $hasRect -and ((Has-Value $Cmd 'arrow_from_x') -or (Has-Value $Cmd 'arrow_from_y'))) { throw 'arrow_from_x/arrow_from_y require arrow_to_x/arrow_to_y or target_rect.' }
    $arrowToX = 0.0; $arrowToY = 0.0
    if ($hasToX) {
        $arrowToX = Get-Number $Cmd 'arrow_to_x' 0 -100000 100000
        $arrowToY = Get-Number $Cmd 'arrow_to_y' 0 -100000 100000
    }
    $hasFrom = $false
    $arrowFromX = 0.0; $arrowFromY = 0.0
    if ($hasToX -or $hasRect) {
        $hasFromX = Has-Value $Cmd 'arrow_from_x'
        $hasFromY = Has-Value $Cmd 'arrow_from_y'
        if ($hasFromX -ne $hasFromY) { throw 'Provide arrow_from_x and arrow_from_y together.' }
        if ($hasFromX) {
            $hasFrom = $true
            $arrowFromX = Get-Number $Cmd 'arrow_from_x' 0 -100000 100000
            $arrowFromY = Get-Number $Cmd 'arrow_from_y' 0 -100000 100000
        }
    }
    $hasArrow = $hasToX -or $hasRect

    if (-not $id) {
        do { $id = 'h' + $script:NextId; $script:NextId++ } while ($script:Hints.ContainsKey($id))
    }

    $scale = $script:DpiScale
    $widthDip = $width * $scale
    $fontDip = $fontSize * $scale

    $card = [System.Windows.Controls.Border]::new()
    $card.Width = $widthDip
    $card.CornerRadius = [System.Windows.CornerRadius]::new(18)
    $card.Padding = [System.Windows.Thickness]::new(20, 16, 22, 17)
    $cardBg = [System.Windows.Media.LinearGradientBrush]::new()
    $cardBg.StartPoint = [System.Windows.Point]::new(0, 0)
    $cardBg.EndPoint = [System.Windows.Point]::new(0, 1)
    [void]$cardBg.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.ColorConverter]::ConvertFromString('#F4151E30'), 0.0))
    [void]$cardBg.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.ColorConverter]::ConvertFromString('#F50B111E'), 1.0))
    $card.Background = $cardBg
    $card.BorderBrush = Get-Brush '#807DD3FC'
    $card.BorderThickness = [System.Windows.Thickness]::new(1.25)
    $card.SnapsToDevicePixels = $true
    $shadow = [System.Windows.Media.Effects.DropShadowEffect]::new()
    $shadow.BlurRadius = 32
    $shadow.ShadowDepth = 8
    $shadow.Direction = 270
    $shadow.Opacity = 0.62
    $shadow.Color = [System.Windows.Media.Colors]::Black
    $card.Effect = $shadow

    $grid = [System.Windows.Controls.Grid]::new()
    $colRail = [System.Windows.Controls.ColumnDefinition]::new()
    $colRail.Width = [System.Windows.GridLength]::new(4)
    $colText = [System.Windows.Controls.ColumnDefinition]::new()
    $colText.Width = [System.Windows.GridLength]::new(1, [System.Windows.GridUnitType]::Star)
    [void]$grid.ColumnDefinitions.Add($colRail)
    [void]$grid.ColumnDefinitions.Add($colText)

    $rail = [System.Windows.Controls.Border]::new()
    $railBg = [System.Windows.Media.LinearGradientBrush]::new()
    $railBg.StartPoint = [System.Windows.Point]::new(0, 0)
    $railBg.EndPoint = [System.Windows.Point]::new(0, 1)
    [void]$railBg.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.ColorConverter]::ConvertFromString('#FFFFE082'), 0.0))
    [void]$railBg.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.ColorConverter]::ConvertFromString('#FFFFB74D'), 1.0))
    $rail.Background = $railBg
    $rail.CornerRadius = [System.Windows.CornerRadius]::new(2)
    $rail.Margin = [System.Windows.Thickness]::new(0, 3, 0, 3)
    [System.Windows.Controls.Grid]::SetColumn($rail, 0)
    [void]$grid.Children.Add($rail)

    $label = [System.Windows.Controls.TextBlock]::new()
    $label.Text = $text
    $label.TextWrapping = [System.Windows.TextWrapping]::Wrap
    $label.Foreground = Get-Brush '#FFF8FAFC'
    $label.FontFamily = [System.Windows.Media.FontFamily]::new('Segoe UI')
    $label.FontSize = $fontDip
    $label.FontWeight = [System.Windows.FontWeights]::SemiBold
    $label.LineHeight = $fontDip * 1.36
    $label.LineStackingStrategy = [System.Windows.LineStackingStrategy]::BlockLineHeight
    $label.Margin = [System.Windows.Thickness]::new(15, 0, 0, 0)
    [System.Windows.Controls.Grid]::SetColumn($label, 1)
    [void]$grid.Children.Add($label)
    $card.Child = $grid

    $card.Measure([System.Windows.Size]::new($widthDip, [double]::PositiveInfinity))
    $height = [int][math]::Ceiling($card.DesiredSize.Height / $scale)

    $vx = [double]$script:VirtualLeft
    $vy = [double]$script:VirtualTop
    $vw = [double]$script:VirtualWidth
    $vh = [double]$script:VirtualHeight
    $edge = 24.0
    $placed = $null
    if ($autoPlace) {
        $otherHints = @($script:Hints.GetEnumerator() | Where-Object { $_.Key -ne $id } | ForEach-Object { $_.Value })
        $placed = Get-CardPlacement $rectX $rectY $rectW $rectH $width $height $dx $dy $otherHints
        $x = $placed.X
        $y = $placed.Y
    } else {
        $baseX = 0.0; $baseY = 0.0
        if ($hasX) {
            $baseX = $inputX
            $baseY = $inputY
        } else {
            switch ($anchor) {
                'top-left'     { $baseX = $vx + $edge; $baseY = $vy + $edge }
                'top-center'   { $baseX = $vx + ($vw - $width) / 2; $baseY = $vy + $edge }
                'top-right'    { $baseX = $vx + $vw - $width - $edge; $baseY = $vy + $edge }
                'center'       { $baseX = $vx + ($vw - $width) / 2; $baseY = $vy + ($vh - $height) / 2 }
                'bottom-left'  { $baseX = $vx + $edge; $baseY = $vy + $vh - $height - $edge }
                'bottom-center'{ $baseX = $vx + ($vw - $width) / 2; $baseY = $vy + $vh - $height - $edge }
                'bottom-right' { $baseX = $vx + $vw - $width - $edge; $baseY = $vy + $vh - $height - $edge }
            }
        }
        $x = $baseX + $dx
        $y = $baseY + $dy
        $minX = $vx + 8.0
        $minY = $vy + 8.0
        $maxX = $vx + $vw - $width - 8.0
        $maxY = $vy + $vh - $height - 8.0
        if ($maxX -lt $minX) { $maxX = $minX }
        if ($maxY -lt $minY) { $maxY = $minY }
        $x = [math]::Max($minX, [math]::Min($x, $maxX))
        $y = [math]::Max($minY, [math]::Min($y, $maxY))
    }

    $arrowResult = $null
    $arrowParts = $null
    if ($hasArrow) {
        $tipX = $arrowToX; $tipY = $arrowToY
        if (-not $hasToX) {
            # target_rect implies a real element. Aim at the nearest point of the actual gold
            # contour, including when it is inset to remain visible at a desktop edge.
            $frame = Get-TargetFrame $rectX $rectY $rectW $rectH
            $tip = Get-RegionTip ($x + $width / 2.0) ($y + $height / 2.0) $frame.Left $frame.Top $frame.Right $frame.Bottom
            $tipX = $tip.X; $tipY = $tip.Y
        }
        $sx = 0.0; $sy = 0.0
        if ($hasFrom) {
            $sx = $arrowFromX; $sy = $arrowFromY
        } else {
            $cx = $x + $width / 2.0
            $cy = $y + $height / 2.0
            $adx = $tipX - $cx
            $ady = $tipY - $cy
            if ([math]::Abs($adx) -lt 0.0001 -and [math]::Abs($ady) -lt 0.0001) { throw 'Arrow target must differ from the card center.' }
            $txScale = [double]::PositiveInfinity
            $tyScale = [double]::PositiveInfinity
            if ([math]::Abs($adx) -gt 0.000001) { $txScale = ($width / 2.0) / [math]::Abs($adx) }
            if ([math]::Abs($ady) -gt 0.000001) { $tyScale = ($height / 2.0) / [math]::Abs($ady) }
            $t = [math]::Min($txScale, $tyScale)
            if ($t -ge 1.0) { throw 'Arrow target must lie outside the caption card (or provide an explicit arrow_from).' }
            $sx = $cx + $adx * $t
            $sy = $cy + $ady * $t
        }
        $arrowParts = New-ArrowGeometry $sx $sy $tipX $tipY
        $arrowResult = @{
            from_x = [int][math]::Round($sx); from_y = [int][math]::Round($sy)
            to_x = [int][math]::Round($tipX); to_y = [int][math]::Round($tipY)
        }
    }

    Remove-HintLayer $id
    $layer = [System.Windows.Controls.Canvas]::new()
    # Explicit size keeps the overlay layer in layout even if the window is resized by DPI changes.
    $layer.Width = $script:Canvas.Width
    $layer.Height = $script:Canvas.Height
    $layer.IsHitTestVisible = $false
    if ($hasRect) {
        $outline = New-TargetHighlight $rectX $rectY $rectW $rectH
        [void]$layer.Children.Add($outline)
    }
    if ($null -ne $arrowParts) {
        [void]$layer.Children.Add($arrowParts.Halo)
        [void]$layer.Children.Add($arrowParts.Shaft)
        [void]$layer.Children.Add($arrowParts.Outline)
        [void]$layer.Children.Add($arrowParts.Head)
    }
    [System.Windows.Controls.Canvas]::SetLeft($card, (Convert-X $x))
    [System.Windows.Controls.Canvas]::SetTop($card, (Convert-Y $y))
    [void]$layer.Children.Add($card)
    $layer.Opacity = 0.0
    [void]$script:Canvas.Children.Add($layer)
    $fadeIn = [System.Windows.Media.Animation.DoubleAnimation]::new(0.0, 1.0, [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(180)))
    $layer.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $fadeIn)
    $script:Hints[$id] = @{ Layer = $layer; Label = $label; X = [int][math]::Round($x); Y = [int][math]::Round($y); Width = $width; Height = $height; HasArrow = $hasToX }

    Update-OverlayWindowVisibility
    [void]$script:Window.UpdateLayout()

    $actionResult = $null
    if ($hasAction) {
        $actionResult = Show-ActionButton $id $actionLabel $actionText ([int][math]::Round($x)) ([int][math]::Round($y)) $width $height
    }

    $result = @{
        ok = $true; action = 'show'; id = $id
        x = [int][math]::Round($x); y = [int][math]::Round($y); width = $width; height = $height
        count = $script:Hints.Count; ids = @($script:Hints.Keys)
        positioning = $(if ($autoPlace) { 'auto' } elseif ($hasX) { 'absolute' } else { 'anchor:' + $anchor })
        display = @{ virtual_left = $script:VirtualLeft; virtual_top = $script:VirtualTop; virtual_width = $script:VirtualWidth; virtual_height = $script:VirtualHeight; dpi_scale = $scale }
    }
    if ($hasRect) { $result.target_rect = @{ x = [int]$rectX; y = [int]$rectY; width = [int]$rectW; height = [int]$rectH } }
    if ($null -ne $placed) { $result.auto_side = $placed.Side; $result.auto_arrow_length = $placed.ArrowLength }
    if ($null -ne $arrowResult) { $result.arrow = $arrowResult }
    if ($null -ne $actionResult) { $result.action_button = @{ label = $actionLabel; x = $actionResult.X; y = $actionResult.Y; width = $actionResult.Width; height = $actionResult.Height; side = $actionResult.Side } }
    Write-DaemonLog ("shown id={0} x={1} y={2} w={3} h={4} arrow={5} count={6} outline={7} side={8} button={9}" -f $id, $result.x, $result.y, $width, $height, $hasArrow, $script:Hints.Count, $hasRect, $(if ($null -eq $placed) { 'manual' } else { $placed.Side }), $hasAction)
    return $result
}

function Invoke-OverlayCommand($Cmd) {
    $action = [string]$Cmd.action
    switch ($action) {
        'show' { return Show-Hint $Cmd }
        'ambient' { return Set-AmbientGlow $Cmd }
        'cursor' { return Set-AiCursor $Cmd }
        'clear' {
            $n = $script:Hints.Count
            Clear-Hints
            Write-DaemonLog ("cleared count={0}" -f $n)
            return @{ ok = $true; action = 'clear'; count = $n; running = $true; visible = $false }
        }
        'status' {
            $state = @{ ok = $true; action = 'status'; running = $true; visible = [bool]$script:Hints.Count; count = $script:Hints.Count; ids = @($script:Hints.Keys); ambient = [bool]$script:AmbientActive; ambient_mode = $script:AmbientMode; cursor_visible = [bool]$script:CursorVisible }
            if ($null -ne $script:ActionState) {
                $a = $script:ActionState
                $state.action_button = @{ id = $a.Id; label = $a.Label; active = [bool]$a.Active; sent = [bool]$a.Sent; x = $a.X; y = $a.Y; width = $a.Width; height = $a.Height }
            }
            return $state
        }
        'close' {
            $n = $script:Hints.Count
            $script:AmbientActive = $false
            if ($null -ne $script:AmbientLayer -and $null -ne $script:Canvas) { [void]$script:Canvas.Children.Remove($script:AmbientLayer) }
            $script:AmbientLayer = $null
            Clear-Hints
            $script:Closing = $true
            Write-DaemonLog ("closing count={0}" -f $n)
            return @{ ok = $true; action = 'close'; count = $n; running = $false; stopped = $true; visible = $false }
        }
        default { throw "Unknown overlay action: $action" }
    }
}

function Invoke-OverlayTick {
    try {
        $files = @(Get-ChildItem -LiteralPath $RuntimeDir -Filter '*.cmd.json' -File -ErrorAction SilentlyContinue | Sort-Object Name)
        foreach ($file in $files) {
            $response = $null
            try {
                $raw = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
                try { $cmd = $raw | ConvertFrom-Json } catch { throw [System.IO.InvalidDataException]::new('Invalid overlay command JSON.') }
                $response = Invoke-OverlayCommand $cmd
            } catch {
                $message = $_.Exception.Message
                # Privacy: log only a fixed event code, exception type, and line number.
                # Never log exception messages, raw commands, response bodies, or caption text.
                $lineNumber = $_.InvocationInfo.ScriptLineNumber
                $exceptionType = $_.Exception.GetType().Name
                Write-DaemonLog ("command error code=E_COMMAND line={0} type={1}" -f $lineNumber, $exceptionType)
                $response = @{ ok = $false; error = $message }
            }
            $rspName = $file.Name -replace '\.cmd\.json$', '.rsp.json'
            $rspPath = Join-Path $RuntimeDir $rspName
            $tmpPath = $rspPath + '.tmp'
            $json = $response | ConvertTo-Json -Compress -Depth 8
            [System.IO.File]::WriteAllText($tmpPath, $json, [System.Text.UTF8Encoding]::new($false))
            Move-Item -LiteralPath $tmpPath -Destination $rspPath -Force
            Remove-Item -LiteralPath $file.FullName -Force -ErrorAction SilentlyContinue
        }
    } catch {
        Write-DaemonLog ("tick error code=E_TICK type={0}" -f $_.Exception.GetType().Name)
    }
    if ($script:Closing) {
        try {
            if ($null -ne $script:Timer) { $script:Timer.Stop() }
            if ($null -ne $script:Window) { $script:Window.Close() }
            if ($null -ne $script:Application) { $script:Application.Shutdown() }
        } catch { Write-DaemonLog ("shutdown error code=E_SHUTDOWN type={0}" -f $_.Exception.GetType().Name) }
    }
}

try {
    [System.IO.File]::WriteAllText($PidPath, [string]$PID, [System.Text.Encoding]::ASCII)
    Write-DaemonLog ("starting pid={0} dpi={1} scale={2} virtual={3},{4} {5}x{6}" -f $PID, $dpiMode, $script:DpiScale, $script:VirtualLeft, $script:VirtualTop, $script:VirtualWidth, $script:VirtualHeight)

    $script:Application = [System.Windows.Application]::new()
    $script:Application.ShutdownMode = [System.Windows.ShutdownMode]::OnExplicitShutdown

    $script:Window = [System.Windows.Window]::new()
    $script:Window.Title = 'Harness Overlay'
    $script:Window.WindowStyle = [System.Windows.WindowStyle]::None
    $script:Window.AllowsTransparency = $true
    $script:Window.Background = [System.Windows.Media.Brushes]::Transparent
    $script:Window.ResizeMode = [System.Windows.ResizeMode]::NoResize
    $script:Window.ShowInTaskbar = $false
    $script:Window.ShowActivated = $false
    $script:Window.Topmost = $true
    $script:Window.Focusable = $false
    $script:Window.IsHitTestVisible = $false
    $script:Window.WindowStartupLocation = [System.Windows.WindowStartupLocation]::Manual
    $script:Window.Left = $script:VirtualLeft * $script:DpiScale
    $script:Window.Top = $script:VirtualTop * $script:DpiScale
    $script:Window.Width = $script:VirtualWidth * $script:DpiScale
    $script:Window.Height = $script:VirtualHeight * $script:DpiScale

    $script:Canvas = [System.Windows.Controls.Canvas]::new()
    $script:Canvas.Background = [System.Windows.Media.Brushes]::Transparent
    $script:Canvas.IsHitTestVisible = $false
    $script:Canvas.Width = $script:VirtualWidth * $script:DpiScale
    $script:Canvas.Height = $script:VirtualHeight * $script:DpiScale
    $script:Window.Content = $script:Canvas

    $helper = [System.Windows.Interop.WindowInteropHelper]::new($script:Window)
    $handle = $helper.EnsureHandle()
    $exStyle = [NativeOverlay]::GetWindowLongPtr($handle, -20).ToInt64()
    $exStyle = $exStyle -bor 0x00000020 -bor 0x00000080 -bor 0x00080000 -bor 0x08000000
    [void][NativeOverlay]::SetWindowLongPtr($handle, -20, [IntPtr]$exStyle)

    $script:Timer = [System.Windows.Threading.DispatcherTimer]::new()
    $script:Timer.Interval = [TimeSpan]::FromMilliseconds(12)
    $script:Timer.Add_Tick({ Invoke-OverlayTick })
    $script:Timer.Start()
    Write-DaemonLog 'ready'
    [void]$script:Application.Run($script:Window)
} catch {
    Write-DaemonLog ("fatal code=E_STARTUP type={0} line={1}" -f $_.Exception.GetType().Name, $_.InvocationInfo.ScriptLineNumber)
} finally {
    try {
        if ($null -ne $script:Timer) { $script:Timer.Stop() }
    } catch { }
    try {
        if (Test-Path -LiteralPath $PidPath) {
            $owner = ([System.IO.File]::ReadAllText($PidPath, [System.Text.Encoding]::ASCII)).Trim()
            if ($owner -eq [string]$PID) { Remove-Item -LiteralPath $PidPath -Force -ErrorAction SilentlyContinue }
        }
    } catch { }
    try {
        if ($script:HasMutex -and $null -ne $script:Mutex) { $script:Mutex.ReleaseMutex() }
    } catch { }
    try { if ($null -ne $script:Mutex) { $script:Mutex.Dispose() } } catch { }
    Write-DaemonLog 'stopped'
}
