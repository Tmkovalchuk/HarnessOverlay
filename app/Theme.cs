using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    internal static class Palette
    {
        public static readonly Color Window = Color.FromArgb(11, 18, 32);
        public static readonly Color Surface = Color.FromArgb(16, 28, 46);
        public static readonly Color SurfaceRaised = Color.FromArgb(21, 36, 58);
        public static readonly Color Input = Color.FromArgb(12, 22, 38);
        public static readonly Color Border = Color.FromArgb(36, 55, 79);
        public static readonly Color BorderSoft = Color.FromArgb(28, 44, 65);
        public static readonly Color Cyan = Color.FromArgb(99, 216, 255);
        public static readonly Color CyanSoft = Color.FromArgb(107, 196, 232);
        public static readonly Color CyanBright = Color.FromArgb(147, 233, 255);
        public static readonly Color Gold = Color.FromArgb(255, 209, 102);
        public static readonly Color Text = Color.FromArgb(248, 250, 252);
        public static readonly Color TextSoft = Color.FromArgb(203, 218, 236);
        public static readonly Color Muted = Color.FromArgb(137, 158, 184);
        public static readonly Color Green = Color.FromArgb(74, 222, 128);
        public static readonly Color Red = Color.FromArgb(251, 113, 133);
        public static readonly Color Navy = Color.FromArgb(8, 24, 40);
    }

    internal static class Draw
    {
        // Geometry below is authored in 96-DPI logical pixels. Fonts stay in points,
        // so text follows the monitor automatically while shapes use this factor.
        public static float Scale = 1f;
        public static Font PixelFont(Font f) { return new Font(f.FontFamily, f.SizeInPoints * 96f / 72f, f.Style, GraphicsUnit.Pixel); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color Mix(Color a, Color b, float amount)
        {
            amount = Math.Max(0f, Math.Min(1f, amount));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));
        }

        public static Color Alpha(Color c, int a) { return Color.FromArgb(a, c.R, c.G, c.B); }

        // Transparent WinForms controls still receive their own paint surface. Clear it
        // with the real card colour behind them, not with Color.Transparent (black).
        public static Color Backdrop(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
            {
                var panel = p as RoundedPanel;
                if (panel != null) return panel.FillColor;
                if (p.BackColor.A == 255) return p.BackColor;
            }
            return Palette.Window;
        }
    }

    internal static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData; public uint flags; public uint time; public IntPtr dwExtraInfo; }
        public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
        public const int WH_MOUSE_LL = 14;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int VK_ESCAPE = 0x1B;
        public const int VK_LBUTTON = 0x01;
        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc callback, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
