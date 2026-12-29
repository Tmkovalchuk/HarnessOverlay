using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    public sealed class UiMark
    {
        public int Id;
        public string Name;
        public string Type;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int CenterX { get { return X + Width / 2; } }
        public int CenterY { get { return Y + Height / 2; } }
    }

    public sealed class ScreenSnapshot
    {
        public string JpegBase64;
        public int ScreenLeft;
        public int ScreenTop;
        public int ScreenWidth;
        public int ScreenHeight;
        public string WindowTitle;
        public string ProcessName;
        public List<UiMark> Marks = new List<UiMark>();
        public byte[] Fingerprint;
        public long CaptureMs;
    }

    /// <summary>DeskDive + OpenSky speed engine: direct Win32 StretchBlt capture (<10ms), 70ms-capped parallel UIA Set-of-Marks, fast SendInput with Mouse Wins, and 1ms Overlay IPC.</summary>
    public static class SkydiveNative
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public UIntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public UIntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] public struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct WINRECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out WINRECT lpRect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);

        private const int SRCCOPY = 0x00CC0020;
        private const int HALFTONE = 4;
        private const uint GW_HWNDNEXT = 2;
        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;
        private const uint GA_ROOT = 2;

        private static readonly ImageCodecInfo JpegCodec = FindJpegCodec();

        // Process lookup is the slowest part of app switching (~15-40 ms per process). Cache names by PID.
        private static readonly Dictionary<int, string> ProcNameCache = new Dictionary<int, string>();
        private static string GetProcNameCached(uint pid)
        {
            if (pid == 0) return "";
            int key = (int)pid;
            lock (ProcNameCache)
            {
                string cached;
                if (ProcNameCache.TryGetValue(key, out cached)) return cached;
            }
            string name = "";
            try { using (var p = Process.GetProcessById(key)) name = p.ProcessName ?? ""; } catch { }
            lock (ProcNameCache) { ProcNameCache[key] = name; }
            return name;
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }

        /// <summary>Fast DeskDive-style capture: StretchBlt straight to 960px wide bitmap in parallel with 70ms-capped UIA collection.</summary>
        public static ScreenSnapshot CaptureScreenWithMarks(int excludePid, int maxMarks)
        {
            var sw = Stopwatch.StartNew();
            var snap = new ScreenSnapshot();
            Rectangle bounds = SystemInformation.VirtualScreen;
            snap.ScreenLeft = bounds.Left;
            snap.ScreenTop = bounds.Top;
            snap.ScreenWidth = bounds.Width;
            snap.ScreenHeight = bounds.Height;

            // Start UIA collection on a background thread with a 220ms budget for crisp Set-of-Marks
            var uiaSnap = new ScreenSnapshot { ScreenLeft = bounds.Left, ScreenTop = bounds.Top, ScreenWidth = bounds.Width, ScreenHeight = bounds.Height };
            var uiaTask = Task.Run(delegate { CollectUiaMarks(uiaSnap, excludePid, maxMarks); });

            // Direct Win32 StretchBlt into a sharp 1280px bitmap (readable text & toolbar icons for Vision)
            int targetW = bounds.Width > 1280 ? 1280 : bounds.Width;
            int targetH = (int)Math.Round(bounds.Height * (targetW / (double)bounds.Width));
            if (targetH < 64) targetH = 64;

            using (var scaled = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(scaled))
                {
                    IntPtr srcDc = GetDC(IntPtr.Zero);
                    IntPtr dstDc = IntPtr.Zero;
                    bool bltOk = false;
                    try
                    {
                        if (srcDc != IntPtr.Zero)
                        {
                            dstDc = g.GetHdc();
                            SetStretchBltMode(dstDc, HALFTONE);
                            bltOk = StretchBlt(dstDc, 0, 0, targetW, targetH, srcDc, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SRCCOPY);
                        }
                    }
                    finally
                    {
                        if (dstDc != IntPtr.Zero) g.ReleaseHdc(dstDc);
                        if (srcDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, srcDc);
                    }
                    if (!bltOk)
                    {
                        using (var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
                        using (var gRaw = Graphics.FromImage(raw))
                        {
                            gRaw.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                            g.InterpolationMode = InterpolationMode.Bilinear;
                            g.DrawImage(raw, 0, 0, targetW, targetH);
                        }
                    }

                    // Wait up to 220ms for UIA marks; overlay Set-of-Marks badges + precision coordinate ruler onto the JPEG
                    if (uiaTask.Wait(220))
                    {
                        snap.WindowTitle = uiaSnap.WindowTitle;
                        snap.ProcessName = uiaSnap.ProcessName;
                        snap.Marks = uiaSnap.Marks;
                        if (snap.Marks.Count > 0)
                        {
                            double sx = targetW / (double)bounds.Width;
                            double sy = targetH / (double)bounds.Height;
                            DrawSetOfMarks(g, snap.Marks, bounds.Left, bounds.Top, sx, sy);
                        }
                    }
                    DrawCoordinateRuler(g, targetW, targetH);
                }

                using (var ms = new MemoryStream(96 * 1024))
                {
                    if (JpegCodec != null)
                    {
                        var ep = new EncoderParameters(1);
                        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                        scaled.Save(ms, JpegCodec, ep);
                    }
                    else
                    {
                        scaled.Save(ms, ImageFormat.Jpeg);
                    }
                    snap.JpegBase64 = Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
                }
            }

            snap.Fingerprint = CaptureTinyFingerprint(bounds);
            snap.CaptureMs = sw.ElapsedMilliseconds;
            return snap;
        }

        /// <summary>Ultra-fast ~4ms 160x100 screen fingerprint for instant before/after self-verification.</summary>
        public static byte[] CaptureTinyFingerprint(Rectangle bounds)
        {
            const int fw = 160, fh = 100;
            try
            {
                using (var tiny = new Bitmap(fw, fh, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(tiny))
                    {
                        IntPtr srcDc = GetDC(IntPtr.Zero);
                        IntPtr dstDc = IntPtr.Zero;
                        bool ok = false;
                        try
                        {
                            if (srcDc != IntPtr.Zero)
                            {
                                dstDc = g.GetHdc();
                                SetStretchBltMode(dstDc, 3); // COLORONCOLOR for max speed
                                ok = StretchBlt(dstDc, 0, 0, fw, fh, srcDc, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SRCCOPY);
                            }
                        }
                        finally
                        {
                            if (dstDc != IntPtr.Zero) g.ReleaseHdc(dstDc);
                            if (srcDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, srcDc);
                        }
                        if (!ok) return null;
                    }
                    var data = tiny.LockBits(new Rectangle(0, 0, fw, fh), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        byte[] buf = new byte[Math.Abs(data.Stride) * fh];
                        Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                        return buf;
                    }
                    finally { tiny.UnlockBits(data); }
                }
            }
            catch { return null; }
        }

        /// <summary>Returns percentage (0..100) of sampled pixels that visibly changed between two 160x100 fingerprints.</summary>
        public static double ComputeDiffPercent(byte[] before, byte[] after)
        {
            if (before == null || after == null || before.Length != after.Length || before.Length < 3) return -1.0;
            int changed = 0, total = 0;
            for (int i = 0; i + 2 < before.Length; i += 6) // sample every 2nd pixel (<0.5ms)
            {
                int d = Math.Abs(before[i] - after[i]) + Math.Abs(before[i + 1] - after[i + 1]) + Math.Abs(before[i + 2] - after[i + 2]);
                if (d > 24) changed++;
                total++;
            }
            return total > 0 ? (changed * 100.0 / total) : 0.0;
        }

        /// <summary>OpenSky-style instant UIA lookup (no screenshot, no cloud API) for direct commands like "Нажми Далее".</summary>
        public static UiMark FindControlFast(string label, int excludePid)
        {
            string wanted = Fold(label);
            if (String.IsNullOrEmpty(wanted)) return null;
            var aliases = ExpandAliases(wanted);
            var snap = new ScreenSnapshot();
            Rectangle bounds = SystemInformation.VirtualScreen;
            snap.ScreenLeft = bounds.Left; snap.ScreenTop = bounds.Top;
            snap.ScreenWidth = bounds.Width; snap.ScreenHeight = bounds.Height;
            CollectUiaMarks(snap, excludePid, 80);

            UiMark best = null;
            int bestScore = -1;
            foreach (var m in snap.Marks)
            {
                string folded = Fold(m.Name);
                if (String.IsNullOrEmpty(folded)) continue;
                int score = -1;
                foreach (string cand in aliases)
                {
                    int cs = -1;
                    if (folded == cand) cs = 10;
                    else if (folded.StartsWith(cand + " ") || folded.EndsWith(" " + cand)) cs = 8;
                    else if (folded.Contains(cand)) cs = 3;
                    if (cs > score) score = cs;
                }
                if (score > 0 && (m.Type == "Button" || m.Type == "SplitButton")) score += 2;
                if (score > bestScore) { bestScore = score; best = m; }
            }
            return bestScore >= 3 ? best : null;
        }

        private static string Fold(string s)
        {
            if (String.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool prevSpace = true;
            foreach (char raw in s.ToLowerInvariant())
            {
                char ch = raw == 'ё' ? 'е' : raw;
                if (char.IsLetterOrDigit(ch)) { sb.Append(ch); prevSpace = false; }
                else if (!prevSpace) { sb.Append(' '); prevSpace = true; }
            }
            return sb.ToString().Trim();
        }

        private static string[] ExpandAliases(string wanted)
        {
            if (wanted == "далее" || wanted == "next" || wanted == "дальше") return new[] { "далее", "next", "дальше", "продолжить" };
            if (wanted == "сохранить" || wanted == "save") return new[] { "сохранить", "save" };
            if (wanted == "создать" || wanted == "create") return new[] { "создать", "create", "create sketch" };
            if (wanted == "эскиз" || wanted == "sketch") return new[] { "эскиз", "sketch", "create sketch" };
            if (wanted == "окружность" || wanted == "круг" || wanted == "circle") return new[] { "окружность", "круг", "circle", "center diameter circle" };
            if (wanted == "выдавливание" || wanted == "extrude") return new[] { "выдавливание", "extrude" };
            if (wanted == "файл" || wanted == "file") return new[] { "файл", "file" };
            if (wanted == "настройки" || wanted == "settings") return new[] { "настройки", "settings", "preferences" };
            if (wanted == "готово" || wanted == "done" || wanted == "finish") return new[] { "готово", "done", "finish", "finish sketch" };
            if (wanted == "отправить" || wanted == "send") return new[] { "отправить", "send" };
            if (wanted == "отмена" || wanted == "cancel") return new[] { "отмена", "cancel" };
            if (wanted == "закрыть" || wanted == "close") return new[] { "закрыть", "close" };
            return new[] { wanted };
        }

        public static string GetTopExternalProcess(int excludePid, out IntPtr hwnd)
        {
            hwnd = FindTopExternalWindow(excludePid);
            if (hwnd == IntPtr.Zero) return "";
            try
            {
                uint pid = 0;
                GetWindowThreadProcessId(hwnd, out pid);
                return ResolveAppProcessName(hwnd, pid);
            }
            catch { }
            return "";
        }

        /// <summary>UWP apps (Calculator, Settings, Photos...) are hosted by ApplicationFrameHost.exe; the real app process is the hosted CoreWindow child. Resolve it so active-window detection and learned skills know which app is really in front.</summary>
        private static string ResolveAppProcessName(IntPtr hwnd, uint ownerPid)
        {
            string name = GetProcNameCached(ownerPid);
            if (!String.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return name;
            string hosted = "";
            try
            {
                EnumChildWindows(hwnd, delegate(IntPtr child, IntPtr lp)
                {
                    uint cpid = 0;
                    GetWindowThreadProcessId(child, out cpid);
                    if (cpid == 0 || cpid == ownerPid) return true;
                    string cn = GetProcNameCached(cpid);
                    if (cn.Length > 0 && !String.Equals(cn, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                    {
                        hosted = cn;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return hosted.Length > 0 ? hosted : name;
        }

        /// <summary>Draws a crisp 0..1000 coordinate grid (major 100 + minor 50 lines + edge labels) ONLY on the JPEG sent to the VLM for 100% hit accuracy.</summary>
        public static void DrawCoordinateRuler(Graphics g, int w, int h)
        {
            using (var majorPen = new Pen(Color.FromArgb(46, 0, 190, 255), 1f))
            using (var minorPen = new Pen(Color.FromArgb(20, 0, 190, 255), 1f))
            using (var tickPen = new Pen(Color.FromArgb(165, 0, 210, 255), 1f))
            using (var bg = new SolidBrush(Color.FromArgb(180, 10, 16, 28)))
            using (var fg = new SolidBrush(Color.FromArgb(245, 135, 230, 255)))
            using (var font = new Font("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                majorPen.DashStyle = DashStyle.Dot;
                minorPen.DashStyle = DashStyle.Dot;
                for (int n = 50; n <= 950; n += 50)
                {
                    float x = w * n / 1000f;
                    float y = h * n / 1000f;
                    bool major = (n % 100) == 0;
                    g.DrawLine(major ? majorPen : minorPen, x, 0, x, h);
                    g.DrawLine(major ? majorPen : minorPen, 0, y, w, y);
                    g.DrawLine(tickPen, x, 0, x, major ? 10 : 5);
                    g.DrawLine(tickPen, 0, y, major ? 10 : 5, y);

                    if (major)
                    {
                        string lbl = n.ToString();
                        g.FillRectangle(bg, x - 11, 1, 22, 11);
                        g.DrawString(lbl, font, fg, x - 10, 1);
                        g.FillRectangle(bg, 1, y - 6, 22, 11);
                        g.DrawString(lbl, font, fg, 2, y - 6);
                    }
                }
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        /// <summary>Instant <15ms window switch via EnumWindows (finds UWP, multi-window Chrome/Fusion/VSCode/Terminal/Win32 reliably).</summary>
        public static bool SwitchToAppWindow(string keyword, int excludePid)
        {
            if (String.IsNullOrWhiteSpace(keyword)) return false;
            string kw = keyword.Trim().ToLowerInvariant();
            IntPtr found = IntPtr.Zero;
            var titleBuf = new StringBuilder(256);
            try
            {
                EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    uint pid = 0;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid == 0 || (excludePid > 0 && pid == (uint)excludePid)) return true;
                    titleBuf.Clear();
                    GetWindowText(hWnd, titleBuf, titleBuf.Capacity);
                    string title = titleBuf.ToString().ToLowerInvariant();
                    if (title.Length > 0 && title.Contains(kw))
                    {
                        found = hWnd;
                        return false;
                    }
                    string pn = ResolveAppProcessName(hWnd, pid).ToLowerInvariant();
                    if (pn.Length > 0 && pn.Contains(kw) && title.Length > 0)
                    {
                        found = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            if (found != IntPtr.Zero)
            {
                if (IsIconic(found)) ShowWindowAsync(found, 9);
                ForceFocusWindow(found);
                return true;
            }
            return false;
        }

        private static bool ForceFocusWindow(IntPtr target)
        {
            if (target == IntPtr.Zero) return false;
            IntPtr fg = GetForegroundWindow();
            if (fg == target) return true;
            try
            {
                uint curTid = GetCurrentThreadId();
                uint fgPid; uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out fgPid) : 0;
                uint tPid; uint tTid = GetWindowThreadProcessId(target, out tPid);
                bool a1 = fgTid != 0 && fgTid != curTid && AttachThreadInput(curTid, fgTid, true);
                bool a2 = tTid != 0 && tTid != curTid && AttachThreadInput(curTid, tTid, true);
                try
                {
                    BringWindowToTop(target);
                    SetForegroundWindow(target);
                }
                finally
                {
                    if (a2) AttachThreadInput(curTid, tTid, false);
                    if (a1) AttachThreadInput(curTid, fgTid, false);
                }
            }
            catch { SetForegroundWindow(target); }
            for (int i = 0; i < 12; i++)
            {
                if (GetForegroundWindow() == target) return true;
                Thread.Sleep(2);
            }
            return GetForegroundWindow() == target;
        }

        public static void FocusExternalWindow(int excludePid)
        {
            try
            {
                IntPtr h = FindTopExternalWindow(excludePid);
                if (h != IntPtr.Zero) ForceFocusWindow(h);
            }
            catch { }
        }

        // Returns true only when an external window (not our HUD) actually owns the foreground.
        // Retries briefly so the HUD's own post-submit refocus cannot race with typing.
        public static bool EnsureExternalForeground(int excludePid)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    IntPtr h = FindTopExternalWindow(excludePid);
                    if (h != IntPtr.Zero) ForceFocusWindow(h);
                    IntPtr fg = GetForegroundWindow();
                    if (fg != IntPtr.Zero)
                    {
                        uint pid = 0;
                        GetWindowThreadProcessId(fg, out pid);
                        if (pid != (uint)excludePid) return true;
                    }
                }
                catch { }
                Thread.Sleep(10);
            }
            return false;
        }

        private static readonly HashSet<string> IgnoredShellProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ClickToDo", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost",
            "TextInputHost", "ScreenClippingHost", "LockApp"
        };

        private static IntPtr FindTopExternalWindow(int excludePid)
        {
            IntPtr h = GetForegroundWindow();
            var cls = new StringBuilder(128);
            int guard = 0;
            while (h != IntPtr.Zero && guard++ < 80)
            {
                if (IsWindowVisible(h) && !IsIconic(h))
                {
                    uint pid = 0;
                    GetWindowThreadProcessId(h, out pid);
                    if (excludePid <= 0 || pid != (uint)excludePid)
                    {
                        string pname = ResolveAppProcessName(h, pid);
                        if (IgnoredShellProcs.Contains(pname))
                        {
                            h = GetWindow(h, GW_HWNDNEXT);
                            continue;
                        }
                        cls.Clear();
                        GetClassName(h, cls, cls.Capacity);
                        string cname = cls.ToString();
                        if (cname != "Shell_TrayWnd" && cname != "Progman" && cname != "WorkerW" && cname != "Windows.UI.Core.CoreWindow")
                        {
                            // Use the native window rect: UIA BoundingRectangle is often empty for UWP frames
                            // (Notepad/Calculator hosted by ApplicationFrameHost), which made FocusExternalWindow skip them
                            // and type into the HUD itself instead of the target app.
                            WINRECT wr;
                            if (GetWindowRect(h, out wr))
                            {
                                int ww = wr.Right - wr.Left;
                                int wh = wr.Bottom - wr.Top;
                                if (ww >= 200 && wh >= 140) return h;
                            }
                        }
                    }
                }
                h = GetWindow(h, GW_HWNDNEXT);
            }
            return IntPtr.Zero;
        }

        private static void CollectUiaMarks(ScreenSnapshot snap, int excludePid, int maxMarks)
        {
            try
            {
                AutomationElement targetWin = null;
                IntPtr topHwnd = FindTopExternalWindow(excludePid);
                if (topHwnd != IntPtr.Zero)
                {
                    try { targetWin = AutomationElement.FromHandle(topHwnd); } catch { targetWin = null; }
                }
                if (targetWin == null) return;

                try { snap.WindowTitle = targetWin.Current.Name ?? ""; } catch { snap.WindowTitle = ""; }
                try { snap.ProcessName = ResolveAppProcessName(topHwnd, (uint)targetWin.Current.ProcessId); } catch { snap.ProcessName = ""; }

                var cond = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox)
                );

                var elems = targetWin.FindAll(TreeScope.Descendants, cond);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int nextId = 1;
                int limit = Math.Min(elems.Count, 220);
                for (int i = 0; i < limit && snap.Marks.Count < maxMarks; i++)
                {
                    try
                    {
                        var el = elems[i];
                        if (el.Current.IsOffscreen) continue;
                        string name = (el.Current.Name ?? "").Trim();
                        if (name.Length == 0 || name.Length > 60) continue;
                        var r = el.Current.BoundingRectangle;
                        if (r.IsEmpty || double.IsInfinity(r.Width) || r.Width < 10 || r.Height < 10) continue;
                        if (r.Width > 1200 || r.Height > 400) continue;
                        if (r.Right < snap.ScreenLeft || r.Left > snap.ScreenLeft + snap.ScreenWidth) continue;
                        if (r.Bottom < snap.ScreenTop || r.Top > snap.ScreenTop + snap.ScreenHeight) continue;
                        string kind = el.Current.ControlType.ProgrammaticName.Replace("ControlType.", "");
                        string key = kind + "|" + name + "|" + ((int)r.Left / 20) + "|" + ((int)r.Top / 20);
                        if (!seen.Add(key)) continue;
                        snap.Marks.Add(new UiMark
                        {
                            Id = nextId++,
                            Name = name,
                            Type = kind,
                            X = (int)Math.Round(r.Left),
                            Y = (int)Math.Round(r.Top),
                            Width = (int)Math.Round(r.Width),
                            Height = (int)Math.Round(r.Height)
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void DrawSetOfMarks(Graphics g, List<UiMark> marks, int vLeft, int vTop, double sx, double sy)
        {
            if (marks == null || marks.Count == 0) return;
            using (var boxPen = new Pen(Color.FromArgb(200, 255, 209, 102), 1.2f))
            using (var badgeBg = new SolidBrush(Color.FromArgb(235, 255, 215, 70)))
            using (var badgeBorder = new Pen(Color.FromArgb(240, 15, 23, 42), 1f))
            using (var txtBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            using (var font = new Font("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                foreach (var m in marks)
                {
                    float x = (float)((m.X - vLeft) * sx);
                    float y = (float)((m.Y - vTop) * sy);
                    float w = Math.Max(7f, (float)(m.Width * sx));
                    float h = Math.Max(7f, (float)(m.Height * sy));
                    g.DrawRectangle(boxPen, x, y, w, h);
                    string tag = m.Id.ToString();
                    SizeF sz = g.MeasureString(tag, font);
                    float bw = Math.Max(14f, sz.Width + 3f);
                    float bh = Math.Max(12f, sz.Height);
                    float bx = Math.Max(1f, x);
                    float by = Math.Max(1f, y - bh + 2f);
                    g.FillRectangle(badgeBg, bx, by, bw, bh);
                    g.DrawRectangle(badgeBorder, bx, by, bw, bh);
                    g.DrawString(tag, font, txtBrush, bx + 1.5f, by);
                }
            }
        }

        public static bool GlideAndClick(int targetX, int targetY, bool doubleClick, bool rightClick, CancellationToken ct, out bool mouseWins)
        {
            mouseWins = false;
            try
            {
                IntPtr hAt = WindowFromPoint(new POINT { X = targetX, Y = targetY });
                if (hAt != IntPtr.Zero)
                {
                    IntPtr root = GetAncestor(hAt, GA_ROOT);
                    if (root != IntPtr.Zero) ForceFocusWindow(root);
                }
            }
            catch { }

            POINT start;
            if (!GetCursorPos(out start)) return false;
            int steps = 5;
            int expectedX = start.X, expectedY = start.Y;
            for (int i = 1; i <= steps; i++)
            {
                if (ct.IsCancellationRequested) return false;
                POINT now;
                if (i > 1 && GetCursorPos(out now))
                {
                    if (Math.Abs(now.X - expectedX) + Math.Abs(now.Y - expectedY) > 75)
                    {
                        mouseWins = true;
                        return false;
                    }
                }
                double t = (double)i / steps;
                double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                expectedX = (int)Math.Round(start.X + (targetX - start.X) * ease);
                expectedY = (int)Math.Round(start.Y + (targetY - start.Y) * ease);
                SetCursorPos(expectedX, expectedY);
                Thread.Sleep(7);
            }
            if (ct.IsCancellationRequested) return false;
            SetCursorPos(targetX, targetY);
            Thread.Sleep(10);
            uint downFlag = rightClick ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN;
            uint upFlag = rightClick ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP;
            var click = new INPUT[]
            {
                new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = downFlag } },
                new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = upFlag } }
            };
            SendInput((uint)click.Length, click, Marshal.SizeOf(typeof(INPUT)));
            if (doubleClick && !rightClick)
            {
                Thread.Sleep(35);
                SendInput((uint)click.Length, click, Marshal.SizeOf(typeof(INPUT)));
            }
            return true;
        }

        /// <summary>Instant verified-skill click: no cursor glide, straight to the recorded point (keeps learned skills in the 20-90 ms class).</summary>
        public static bool FastClick(int targetX, int targetY, bool doubleClick, bool rightClick)
        {
            try
            {
                SetCursorPos(targetX, targetY);
                Thread.Sleep(6);
                uint downFlag = rightClick ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN;
                uint upFlag = rightClick ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP;
                var click = new INPUT[]
                {
                    new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = downFlag } },
                    new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = upFlag } }
                };
                SendInput((uint)click.Length, click, Marshal.SizeOf(typeof(INPUT)));
                if (doubleClick && !rightClick)
                {
                    Thread.Sleep(18);
                    SendInput((uint)click.Length, click, Marshal.SizeOf(typeof(INPUT)));
                }
                return true;
            }
            catch { return false; }
        }

        public static bool GlideAndDrag(int x1, int y1, int x2, int y2, CancellationToken ct, out bool mouseWins)
        {
            mouseWins = false;
            try
            {
                IntPtr hAt = WindowFromPoint(new POINT { X = x1, Y = y1 });
                if (hAt != IntPtr.Zero)
                {
                    IntPtr root = GetAncestor(hAt, GA_ROOT);
                    if (root != IntPtr.Zero && root != GetForegroundWindow())
                    {
                        SetForegroundWindow(root);
                        Thread.Sleep(45);
                    }
                }
            }
            catch { }

            SetCursorPos(x1, y1);
            Thread.Sleep(25);
            var down = new INPUT[] { new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } } };
            SendInput(1, down, Marshal.SizeOf(typeof(INPUT)));
            int steps = 10;
            int expectedX = x1, expectedY = y1;
            for (int i = 1; i <= steps; i++)
            {
                if (ct.IsCancellationRequested) break;
                POINT now;
                if (i > 1 && GetCursorPos(out now))
                {
                    if (Math.Abs(now.X - expectedX) + Math.Abs(now.Y - expectedY) > 85)
                    {
                        mouseWins = true;
                        break;
                    }
                }
                double t = (double)i / steps;
                expectedX = (int)Math.Round(x1 + (x2 - x1) * t);
                expectedY = (int)Math.Round(y1 + (y2 - y1) * t);
                SetCursorPos(expectedX, expectedY);
                Thread.Sleep(12);
            }
            var up = new INPUT[] { new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } } };
            SendInput(1, up, Marshal.SizeOf(typeof(INPUT)));
            return !mouseWins && !ct.IsCancellationRequested;
        }

        public static bool TypeText(string text, bool pressEnter)
        {
            if (String.IsNullOrEmpty(text)) return false;
            int size = Marshal.SizeOf(typeof(INPUT));
            bool any = false;
            foreach (char ch in text)
            {
                if (ch == '\r' || ch == '\n') continue;
                var pair = new INPUT[]
                {
                    new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE } },
                    new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } }
                };
                SendInput(2, pair, size);
                any = true;
                Thread.Sleep(4); // Gentle 4ms pacing so Qt/Electron/Fusion/Chrome never drop characters
            }
            if (pressEnter)
            {
                Thread.Sleep(25);
                var ent = new INPUT[]
                {
                    new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x0D, wScan = 0, dwFlags = 0 } },
                    new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x0D, wScan = 0, dwFlags = KEYEVENTF_KEYUP } }
                };
                SendInput(2, ent, size);
                any = true;
            }
            return any;
        }

        public static bool PressKeyCombo(string combo)
        {
            if (String.IsNullOrWhiteSpace(combo)) return false;
            string[] parts = combo.Trim().ToLowerInvariant().Split('+');
            bool ctrl = false, alt = false, shift = false, win = false;
            string main = "";
            foreach (string raw in parts)
            {
                string p = raw.Trim();
                if (p == "ctrl" || p == "control") ctrl = true;
                else if (p == "alt") alt = true;
                else if (p == "shift") shift = true;
                else if (p == "win" || p == "meta" || p == "super") win = true;
                else main = p;
            }
            ushort vk = ResolveVk(main);
            if (vk == 0) return false;
            var seq = new List<INPUT>();
            if (win) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x5B } });
            if (ctrl) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x11 } });
            if (alt) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x12 } });
            if (shift) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x10 } });
            seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk } });
            seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } });
            if (shift) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x10, dwFlags = KEYEVENTF_KEYUP } });
            if (alt) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x12, dwFlags = KEYEVENTF_KEYUP } });
            if (ctrl) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x11, dwFlags = KEYEVENTF_KEYUP } });
            if (win) seq.Add(new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = 0x5B, dwFlags = KEYEVENTF_KEYUP } });
            return SendInput((uint)seq.Count, seq.ToArray(), Marshal.SizeOf(typeof(INPUT))) == seq.Count;
        }

        private static ushort ResolveVk(string k)
        {
            if (String.IsNullOrEmpty(k)) return 0;
            if (k == "enter" || k == "return") return 0x0D;
            if (k == "esc" || k == "escape") return 0x1B;
            if (k == "tab") return 0x09;
            if (k == "space") return 0x20;
            if (k == "backspace" || k == "bksp") return 0x08;
            if (k == "del" || k == "delete") return 0x2E;
            if (k == "up") return 0x26;
            if (k == "down") return 0x28;
            if (k == "left") return 0x25;
            if (k == "right") return 0x27;
            if (k == "home") return 0x24;
            if (k == "end") return 0x23;
            if (k == "pageup" || k == "pgup") return 0x21;
            if (k == "pagedown" || k == "pgdn") return 0x22;
            if (k.StartsWith("f") && k.Length <= 3)
            {
                int fn;
                if (int.TryParse(k.Substring(1), out fn) && fn >= 1 && fn <= 12) return (ushort)(0x6F + fn);
            }
            if (k.Length == 1)
            {
                char ch = char.ToUpperInvariant(k[0]);
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')) return (ushort)ch;
            }
            return 0;
        }

        public static void ScrollWheel(int delta)
        {
            var inp = new INPUT[] { new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } } };
            SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
        }

        // ---------- Direct 1ms File IPC to OverlayDaemon.ps1 ----------
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static string RuntimeDir(string projectRoot)
        {
            string norm = Path.GetFullPath(projectRoot).TrimEnd('\\').ToLowerInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
                var sb = new StringBuilder(12);
                for (int i = 0; i < 6; i++) sb.Append(hash[i].ToString("x2"));
                return Path.Combine(Path.GetTempPath(), "HarnessOverlay-" + sb.ToString());
            }
        }

        public static bool IsDaemonRunning(string projectRoot)
        {
            try
            {
                string pidFile = Path.Combine(RuntimeDir(projectRoot), "daemon.pid");
                if (!File.Exists(pidFile)) return false;
                int pid;
                if (!int.TryParse(File.ReadAllText(pidFile).Trim(), out pid) || pid <= 0) return false;
                using (var p = Process.GetProcessById(pid)) return !p.HasExited;
            }
            catch { return false; }
        }

        public static void FastOverlayFire(string projectRoot, Dictionary<string, object> cmd, OverlayBridge fallbackBridge)
        {
            try
            {
                if (!IsDaemonRunning(projectRoot))
                {
                    if (fallbackBridge != null) fallbackBridge.Call(Convert.ToString(cmd["action"]), cmd);
                    return;
                }
                string dir = RuntimeDir(projectRoot);
                Directory.CreateDirectory(dir);
                string stem = DateTime.UtcNow.Ticks.ToString("x") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                string cmdPath = Path.Combine(dir, stem + ".cmd.json");
                string tmpPath = cmdPath + ".tmp";
                string rspPath = Path.Combine(dir, stem + ".rsp.json");
                File.WriteAllText(tmpPath, Json.Serialize(cmd), new UTF8Encoding(false));
                File.Move(tmpPath, cmdPath);
                ThreadPool.QueueUserWorkItem(delegate
                {
                    for (int i = 0; i < 35; i++)
                    {
                        if (File.Exists(rspPath)) { try { File.Delete(rspPath); } catch { } return; }
                        Thread.Sleep(25);
                    }
                });
            }
            catch { }
        }
    }

    /// <summary>
    /// Global low-level input activity watcher (mouse buttons, wheel, real key presses — NOT mouse moves).
    /// Used by Watch mode: our own overlay/ambient animations never generate input, so the eternal
    /// watcher only wakes up after a real user action and makes zero API calls while the user thinks.
    /// </summary>
    public sealed class InputActivityWatcher : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const uint WM_QUIT = 0x0012;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX, ptY;
            public uint lPrivate;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint idThread, uint Msg, UIntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        private readonly ManualResetEventSlim _activity = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private Thread _thread;
        private HookProc _mouseProcRef;
        private HookProc _keyProcRef;
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _keyHook = IntPtr.Zero;
        private uint _threadId;
        private volatile bool _disposed;
        private volatile bool _signalOn;
        public static bool HooksInstalled { get; private set; }

        public InputActivityWatcher()
        {
            _thread = new Thread(HookThreadProc);
            _thread.IsBackground = true;
            _thread.Name = "SkydiveInputWatch";
            _thread.Start();
            _ready.Wait(1500);
        }

        private void HookThreadProc()
        {
            _threadId = GetCurrentThreadId();
            _mouseProcRef = new HookProc(MouseHookProc);
            _keyProcRef = new HookProc(KeyHookProc);
            try
            {
                IntPtr hMod = GetModuleHandle(null);
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProcRef, hMod, 0);
                _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProcRef, hMod, 0);
                HooksInstalled = _mouseHook != IntPtr.Zero || _keyHook != IntPtr.Zero;
            }
            catch { HooksInstalled = false; }
            _ready.Set();
            try
            {
                MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch { }
            try { if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook); } catch { }
            try { if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook); } catch { }
            _mouseHook = IntPtr.Zero; _keyHook = IntPtr.Zero;
        }

        private void Signal()
        {
            if (!_signalOn) return;
            try { _activity.Set(); } catch { }
        }

        private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN ||
                    msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL)
                    Signal();
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        private IntPtr KeyHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) Signal();
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        /// <summary>Arm the watcher and forget any earlier activity that happened while we were busy with the API.</summary>
        public void Arm()
        {
            _signalOn = false;
            try { _activity.Reset(); } catch { }
            _signalOn = true;
        }

        /// <summary>Blocks until a real user click / wheel / key press, or cancellation. Returns false on cancel.</summary>
        public bool WaitForActivity(CancellationToken ct)
        {
            if (HooksInstalled)
            {
                try { _activity.Wait(ct); return !ct.IsCancellationRequested; }
                catch (OperationCanceledException) { return false; }
            }
            // Fallback if low-level hooks are unavailable: last-input tick polling (may also react to mouse movement).
            LASTINPUTINFO li = new LASTINPUTINFO();
            li.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            GetLastInputInfo(ref li);
            uint baseline = li.dwTime;
            while (!ct.IsCancellationRequested)
            {
                try { Thread.Sleep(45); } catch { }
                li.dwTime = 0;
                if (GetLastInputInfo(ref li) && li.dwTime != baseline) return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _signalOn = false;
            try { if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, UIntPtr.Zero, IntPtr.Zero); } catch { }
            try { if (_thread != null && !_thread.Join(600)) { } } catch { }
            try { _activity.Dispose(); } catch { }
            try { _ready.Dispose(); } catch { }
        }
    }
}
