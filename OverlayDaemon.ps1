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
using System.Runtime.InteropServices;
public static class NativeOverlay {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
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
}

function Clear-Hints {
    $ids = @($script:Hints.Keys)
    foreach ($hintId in $ids) { Remove-HintLayer ([string]$hintId) }
    if ($null -ne $script:Window -and $script:Window.IsVisible) { $script:Window.Hide() }
}

function New-ArrowGeometry([double]$X1, [double]$Y1, [double]$X2, [double]$Y2) {
    $dx = $X2 - $X1
    $dy = $Y2 - $Y1
    $length = [math]::Sqrt($dx * $dx + $dy * $dy)
    if ($length -lt 18) { throw 'Arrow is too short; move the card or arrow target farther apart.' }
    $ux = $dx / $length
    $uy = $dy / $length
    $headLength = [math]::Min(18.0, $length * 0.42)
    $headHalf = $headLength * 0.52
    $baseX = $X2 - $ux * $headLength
    $baseY = $Y2 - $uy * $headLength
    $perpX = -$uy
    $perpY = $ux
    $tip = [System.Windows.Point]::new((Convert-X $X2), (Convert-Y $Y2))
    $baseLeft = [System.Windows.Point]::new((Convert-X ($baseX + $perpX * $headHalf)), (Convert-Y ($baseY + $perpY * $headHalf)))
    $baseRight = [System.Windows.Point]::new((Convert-X ($baseX - $perpX * $headHalf)), (Convert-Y ($baseY - $perpY * $headHalf)))
    $start = [System.Windows.Point]::new((Convert-X $X1), (Convert-Y $Y1))
    $base = [System.Windows.Point]::new((Convert-X $baseX), (Convert-Y $baseY))

    $haloGeo = [System.Windows.Media.StreamGeometry]::new()
    $hc = $haloGeo.Open()
    # The halo follows the shaft only. The coloured head is drawn on top, so its point—not a
    # rounded dark outline—ends exactly at the requested target coordinates.
    $hc.BeginFigure($start, $false, $false)
    $hc.LineTo($base, $true, $true)
    $hc.Close()
    $haloGeo.Freeze()

    $shaftGeo = [System.Windows.Media.StreamGeometry]::new()
    $sc = $shaftGeo.Open()
    $sc.BeginFigure($start, $false, $false)
    $sc.LineTo($base, $true, $true)
    $sc.Close()
    $shaftGeo.Freeze()

    $headGeo = [System.Windows.Media.StreamGeometry]::new()
    $tc = $headGeo.Open()
    $tc.BeginFigure($tip, $true, $true)
    $tc.LineTo($baseLeft, $true, $true)
    $tc.LineTo($baseRight, $true, $true)
    $tc.Close()
    $headGeo.Freeze()

    $scale = $script:DpiScale
    $halo = [System.Windows.Shapes.Path]::new()
    $halo.Data = $haloGeo
    $halo.Stroke = Get-Brush '#E60B1220'
    $halo.StrokeThickness = 10.5 * $scale
    $halo.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $halo.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $halo.IsHitTestVisible = $false

    $shaft = [System.Windows.Shapes.Path]::new()
    $shaft.Data = $shaftGeo
    $shaft.Stroke = Get-Brush '#FFFFD166'
    $shaft.StrokeThickness = 4.4 * $scale
    $shaft.StrokeStartLineCap = [System.Windows.Media.PenLineCap]::Round
    $shaft.StrokeEndLineCap = [System.Windows.Media.PenLineCap]::Round
    $shaft.IsHitTestVisible = $false

    # Outline and fill are separate layers: a WPF stroke is painted over its fill and would
    # otherwise hide the golden point behind a dark border.
    $outline = [System.Windows.Shapes.Path]::new()
    $outline.Data = $headGeo
    $outline.Fill = Get-Brush '#E60B1220'
    $outline.Stroke = Get-Brush '#E60B1220'
    $outline.StrokeThickness = 2.6 * $scale
    $outline.StrokeLineJoin = [System.Windows.Media.PenLineJoin]::Round
    $outline.IsHitTestVisible = $false

    $head = [System.Windows.Shapes.Path]::new()
    $head.Data = $headGeo
    $head.Fill = Get-Brush '#FFFFD166'
    $head.StrokeThickness = 0
    $head.IsHitTestVisible = $false

    return @{ Halo = $halo; Shaft = $shaft; Outline = $outline; Head = $head }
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
    if (Has-Value $Cmd 'anchor') {
        $anchor = [string]$Cmd.anchor
        if ($anchor -notin @('top-left','top-center','top-right','center','bottom-left','bottom-center','bottom-right')) { throw 'Unknown anchor.' }
    }

    $hasToX = Has-Value $Cmd 'arrow_to_x'
    $hasToY = Has-Value $Cmd 'arrow_to_y'
    if ($hasToX -ne $hasToY) { throw 'Provide arrow_to_x and arrow_to_y together.' }
    if (-not $hasToX -and ((Has-Value $Cmd 'arrow_from_x') -or (Has-Value $Cmd 'arrow_from_y'))) { throw 'arrow_from_x/arrow_from_y require arrow_to_x/arrow_to_y.' }
    $arrowToX = 0.0; $arrowToY = 0.0
    if ($hasToX) {
        $arrowToX = Get-Number $Cmd 'arrow_to_x' 0 -100000 100000
        $arrowToY = Get-Number $Cmd 'arrow_to_y' 0 -100000 100000
    }
    $hasFrom = $false
    $arrowFromX = 0.0; $arrowFromY = 0.0
    if ($hasToX) {
        $hasFromX = Has-Value $Cmd 'arrow_from_x'
        $hasFromY = Has-Value $Cmd 'arrow_from_y'
        if ($hasFromX -ne $hasFromY) { throw 'Provide arrow_from_x and arrow_from_y together.' }
        if ($hasFromX) {
            $hasFrom = $true
            $arrowFromX = Get-Number $Cmd 'arrow_from_x' 0 -100000 100000
            $arrowFromY = Get-Number $Cmd 'arrow_from_y' 0 -100000 100000
        }
    }

    if (-not $id) {
        do { $id = 'h' + $script:NextId; $script:NextId++ } while ($script:Hints.ContainsKey($id))
    }

    $scale = $script:DpiScale
    $widthDip = $width * $scale
    $fontDip = $fontSize * $scale

    $card = [System.Windows.Controls.Border]::new()
    $card.Width = $widthDip
    $card.CornerRadius = [System.Windows.CornerRadius]::new(15)
    $card.Padding = [System.Windows.Thickness]::new(19, 15, 21, 16)
    $card.Background = Get-Brush '#F21A2433'
    $card.BorderBrush = Get-Brush '#FF63D8FF'
    $card.BorderThickness = [System.Windows.Thickness]::new(1.4)
    $card.SnapsToDevicePixels = $true
    $shadow = [System.Windows.Media.Effects.DropShadowEffect]::new()
    $shadow.BlurRadius = 24
    $shadow.ShadowDepth = 5
    $shadow.Direction = 270
    $shadow.Opacity = 0.55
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
    $rail.Background = Get-Brush '#FFFFD166'
    $rail.CornerRadius = [System.Windows.CornerRadius]::new(2)
    $rail.Margin = [System.Windows.Thickness]::new(0, 2, 0, 2)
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

    $arrowResult = $null
    $arrowParts = $null
    if ($hasToX) {
        $sx = 0.0; $sy = 0.0
        if ($hasFrom) {
            $sx = $arrowFromX; $sy = $arrowFromY
        } else {
            $cx = $x + $width / 2.0
            $cy = $y + $height / 2.0
            $adx = $arrowToX - $cx
            $ady = $arrowToY - $cy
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
        $arrowParts = New-ArrowGeometry $sx $sy $arrowToX $arrowToY
        $arrowResult = @{
            from_x = [int][math]::Round($sx); from_y = [int][math]::Round($sy)
            to_x = [int][math]::Round($arrowToX); to_y = [int][math]::Round($arrowToY)
        }
    }

    Remove-HintLayer $id
    $layer = [System.Windows.Controls.Canvas]::new()
    # Explicit size keeps the overlay layer in layout even if the window is resized by DPI changes.
    $layer.Width = $script:Canvas.Width
    $layer.Height = $script:Canvas.Height
    $layer.IsHitTestVisible = $false
    if ($null -ne $arrowParts) {
        [void]$layer.Children.Add($arrowParts.Halo)
        [void]$layer.Children.Add($arrowParts.Shaft)
        [void]$layer.Children.Add($arrowParts.Outline)
        [void]$layer.Children.Add($arrowParts.Head)
    }
    [System.Windows.Controls.Canvas]::SetLeft($card, (Convert-X $x))
    [System.Windows.Controls.Canvas]::SetTop($card, (Convert-Y $y))
    [void]$layer.Children.Add($card)
    [void]$script:Canvas.Children.Add($layer)
    $script:Hints[$id] = @{ Layer = $layer; X = [int][math]::Round($x); Y = [int][math]::Round($y); Width = $width; Height = $height; HasArrow = $hasToX }

    if (-not $script:Window.IsVisible) { $script:Window.Show() }
    $script:Window.Topmost = $true
    [void]$script:Window.UpdateLayout()

    $result = @{
        ok = $true; action = 'show'; id = $id
        x = [int][math]::Round($x); y = [int][math]::Round($y); width = $width; height = $height
        count = $script:Hints.Count; ids = @($script:Hints.Keys)
        positioning = $(if ($hasX) { 'absolute' } else { 'anchor:' + $anchor })
        display = @{ virtual_left = $script:VirtualLeft; virtual_top = $script:VirtualTop; virtual_width = $script:VirtualWidth; virtual_height = $script:VirtualHeight; dpi_scale = $scale }
    }
    if ($null -ne $arrowResult) { $result.arrow = $arrowResult }
    Write-DaemonLog ("shown id={0} x={1} y={2} w={3} h={4} arrow={5} count={6}" -f $id, $result.x, $result.y, $width, $height, $hasToX, $script:Hints.Count)
    return $result
}

function Invoke-OverlayCommand($Cmd) {
    $action = [string]$Cmd.action
    switch ($action) {
        'show' { return Show-Hint $Cmd }
        'clear' {
            $n = $script:Hints.Count
            Clear-Hints
            Write-DaemonLog ("cleared count={0}" -f $n)
            return @{ ok = $true; action = 'clear'; count = $n; running = $true; visible = $false }
        }
        'status' {
            return @{ ok = $true; action = 'status'; running = $true; visible = [bool]$script:Hints.Count; count = $script:Hints.Count; ids = @($script:Hints.Keys) }
        }
        'close' {
            $n = $script:Hints.Count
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
    $script:Timer.Interval = [TimeSpan]::FromMilliseconds(40)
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
