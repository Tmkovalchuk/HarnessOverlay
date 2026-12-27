using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    /// <summary>Rounded, owner-painted button. Uses an explicit Activated event so behaviour does not depend on WinForms theme hooks.</summary>
    public sealed class PillButton : Control
    {
        public Color FillColor { get; set; }
        public Color GradientTo { get; set; }
        public Color HoverColor { get; set; }
        public Color PressColor { get; set; }
        public Color BorderColor { get; set; }
        public float BorderWidth { get; set; }
        public Color TextColor { get; set; }
        public int Radius { get; set; }
        public event EventHandler Activated;
        private bool hovered;
        private bool pressed;

        public PillButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            FillColor = Palette.SurfaceRaised;
            GradientTo = Color.Empty;
            HoverColor = Palette.SurfaceRaised;
            PressColor = Palette.Border;
            BorderColor = Palette.Border;
            BorderWidth = 1f;
            TextColor = Palette.Text;
            Radius = 12;
            Font = new Font("Segoe UI Semibold", 10F, FontStyle.Regular, GraphicsUnit.Point);
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
        }

        public void PerformAction() { if (Enabled) OnActivated(); }
        private void OnActivated()
        {
            var handler = Activated;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled) { pressed = true; Focus(); Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            bool fire = pressed && ClientRectangle.Contains(e.Location);
            pressed = false;
            Invalidate();
            if (fire) OnActivated();
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) { pressed = false; Invalidate(); } }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled) { pressed = false; hovered = false; }
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Enter || keyData == Keys.Space) return true;
            return base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; if (Enabled) { pressed = true; Invalidate(); } }
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.Handled = true;
                if (pressed) { pressed = false; Invalidate(); OnActivated(); }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            float W = Width / Draw.Scale, H = Height / Draw.Scale;
            var r = new RectangleF(0.75f, 0.75f, W - 1.5f, H - 1.5f);
            using (var path = Draw.Round(r, Radius))
            {
                Color baseColor = hovered ? HoverColor : FillColor;
                if (pressed) baseColor = PressColor;
                if (!Enabled) baseColor = Draw.Mix(FillColor, Palette.Surface, 0.40f);
                if (GradientTo != Color.Empty && baseColor.A == 255)
                {
                    using (var brush = new LinearGradientBrush(r, baseColor, Enabled ? GradientTo : Draw.Mix(GradientTo, Palette.Surface, 0.4f), 0f)) g.FillPath(brush, path);
                }
                else using (var brush = new SolidBrush(baseColor)) g.FillPath(brush, path);
                if (BorderWidth > 0f)
                {
                    Color bc = BorderColor;
                    if (!Enabled) bc = Draw.Mix(bc, Palette.Surface, 0.45f);
                    else if (Focused) bc = Draw.Mix(bc, Color.White, 0.35f);
                    using (var pen = new Pen(bc, BorderWidth)) g.DrawPath(pen, path);
                }
            }
            Color tc = Enabled ? TextColor : Draw.Mix(TextColor, Palette.Muted, 0.65f);
            using (var pf = Draw.PixelFont(Font))
            using (var brush = new SolidBrush(tc))
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(Text, pf, brush, new RectangleF(4, 0, W - 8, H), sf);
            }
            if (Focused && ShowFocusCues)
            {
                var fr = new RectangleF(4f, 4f, W - 8f, H - 8f);
                using (var path = Draw.Round(fr, Math.Max(2, Radius - 3)))
                using (var pen = new Pen(Draw.Alpha(Palette.Text, 120), 1f) { DashStyle = DashStyle.Dot }) g.DrawPath(pen, path);
            }
        }
    }

    public sealed class RoundedPanel : Panel
    {
        public Color FillColor { get; set; }
        public Color BorderColor { get; set; }
        public int Radius { get; set; }
        public RoundedPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            FillColor = Palette.Input;
            BorderColor = Palette.Border;
            Radius = 14;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            var r = new RectangleF(0.5f, 0.5f, Width / Draw.Scale - 1f, Height / Draw.Scale - 1f);
            using (var path = Draw.Round(r, Radius))
            using (var brush = new SolidBrush(FillColor)) g.FillPath(brush, path);
            using (var path = Draw.Round(r, Radius))
            using (var pen = new Pen(BorderColor, 1.25f)) g.DrawPath(pen, path);
        }
    }

    public sealed class ToggleSwitch : Control
    {
        private bool isChecked;
        private bool hovered;
        public event EventHandler CheckedChanged;
        public bool Checked
        {
            get { return isChecked; }
            set { if (isChecked != value) { isChecked = value; Invalidate(); var h = CheckedChanged; if (h != null) h(this, EventArgs.Empty); } }
        }
        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Size = new Size(50, 28);
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
            AccessibleName = "Стрелка к элементу";
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) { Focus(); Checked = !Checked; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Space || keyData == Keys.Enter || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; Checked = !Checked; }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            float W = Width / Draw.Scale, H = Height / Draw.Scale;
            float h = 26f, w = Math.Min(W - 2f, 48f), x = (W - w) / 2f, y = (H - h) / 2f;
            var track = new RectangleF(x, y, w, h);
            using (var path = Draw.Round(track, h / 2f))
            {
                Color fill = isChecked ? (hovered ? Palette.CyanBright : Palette.Cyan) : (hovered ? Color.FromArgb(54, 76, 103) : Color.FromArgb(38, 56, 80));
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (Focused) using (var pen = new Pen(Palette.Text, 1f)) g.DrawPath(pen, path);
            }
            float kd = 20f;
            float kx = isChecked ? x + w - kd - 3f : x + 3f;
            using (var brush = new SolidBrush(isChecked ? Palette.Navy : Palette.Text)) g.FillEllipse(brush, kx, y + 3f, kd, kd);
        }
    }

    public sealed class AccentSlider : Control
    {
        private int value = 0;
        private bool dragging;
        private bool hovered;
        public int Minimum { get; set; }
        public int Maximum { get; set; }
        public int Step { get; set; }
        public event EventHandler ValueChanged;
        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(Minimum, Math.Min(Maximum, value));
                if (Step > 0) v = Minimum + (int)Math.Round((v - Minimum) / (double)Step) * Step;
                v = Math.Max(Minimum, Math.Min(Maximum, v));
                if (this.value != v) { this.value = v; Invalidate(); var h = ValueChanged; if (h != null) h(this, EventArgs.Empty); }
            }
        }
        public AccentSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Minimum = 0; Maximum = 100; Step = 1; value = 0;
            Height = 28; Cursor = Cursors.Hand; TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
        }
        private float KnobX { get { float p = (Value - Minimum) / (float)(Maximum - Minimum); return 10f + p * Math.Max(1, Width / Draw.Scale - 20f); } }
        private void SetFromX(int x)
        {
            float p = Math.Max(0f, Math.Min(1f, (x - 10f * Draw.Scale) / Math.Max(1f, Width - 20f * Draw.Scale)));
            Value = Minimum + (int)Math.Round(p * (Maximum - Minimum));
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); dragging = true; Capture = true; SetFromX(e.X); Invalidate(); } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) SetFromX(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && dragging) { dragging = false; Capture = false; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (Focused) Value += e.Delta > 0 ? Step : -Step; }
        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Home || keyData == Keys.End || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { Value -= Step; e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Value += Step; e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { Value = Minimum; e.Handled = true; }
            else if (e.KeyCode == Keys.End) { Value = Maximum; e.Handled = true; }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            float W = Width / Draw.Scale, H = Height / Draw.Scale;
            float cy = H / 2f, kx = KnobX;
            var track = new RectangleF(10f, cy - 2.5f, Math.Max(1f, W - 20f), 5f);
            using (var brush = new SolidBrush(Color.FromArgb(34, 53, 78)))
            using (var path = Draw.Round(track, 2.5f)) g.FillPath(brush, path);
            if (kx > 10.5f)
            {
                var fill = new RectangleF(10f, cy - 2.5f, kx - 10f, 5f);
                using (var brush = new LinearGradientBrush(fill, Palette.Cyan, Palette.CyanBright, 0f))
                using (var path = Draw.Round(fill, 2.5f)) g.FillPath(brush, path);
            }
            if (hovered || dragging || Focused) using (var halo = new SolidBrush(Color.FromArgb(32, Palette.Cyan))) g.FillEllipse(halo, kx - 11f, cy - 11f, 22f, 22f);
            using (var brush = new SolidBrush(Color.FromArgb(6, 18, 32))) g.FillEllipse(brush, kx - 8f, cy - 7.8f, 16f, 16f);
            using (var brush = new SolidBrush(Color.White)) g.FillEllipse(brush, kx - 6.5f, cy - 6.5f, 13f, 13f);
            using (var pen = new Pen(dragging ? Palette.Gold : Palette.Cyan, 1.4f)) g.DrawEllipse(pen, kx - 6.5f, cy - 6.5f, 13f, 13f);
        }
    }

    public sealed class StatusBadge : Control
    {
        public Color AccentColor { get; set; }
        public StatusBadge()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent; AccentColor = Palette.Cyan;
            Font = new Font("Segoe UI Semibold", 9F, FontStyle.Regular, GraphicsUnit.Point);
            Height = 36; TabStop = false;
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            float W = Width / Draw.Scale, H = Height / Draw.Scale;
            var r = new RectangleF(0.5f, 0.5f, W - 1f, H - 1f);
            using (var path = Draw.Round(r, H / 2f))
            using (var brush = new SolidBrush(Color.FromArgb(22, AccentColor))) g.FillPath(brush, path);
            using (var path = Draw.Round(r, H / 2f))
            using (var pen = new Pen(Color.FromArgb(85, AccentColor), 1f)) g.DrawPath(pen, path);
            using (var brush = new SolidBrush(AccentColor)) g.FillEllipse(brush, 14f, H / 2f - 4f, 8f, 8f);
            using (var pf = Draw.PixelFont(Font))
            using (var brush = new SolidBrush(Palette.TextSoft))
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Text, pf, brush, new RectangleF(30, 0, W - 40, H), sf);
        }
    }

    /// <summary>A faithful schematic of the virtual desktop and the caption the engine will place.</summary>
    public sealed class PreviewCanvas : Control
    {
        public new string Anchor = "top-left";
        public int CardWidth = 440;
        public bool ArrowEnabled = false;
        public Point? Target = null;
        public Rectangle? TargetRect = null;
        public bool AutoPlacement = false;
        public string PlacementSide = null;
        public int LastCardHeight = 108;
        private static readonly Color CardFill = Color.FromArgb(26, 36, 51);

        public PreviewCanvas()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Palette.Surface;
        }
        public void RefreshPreview() { Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Palette.Surface);
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            int W = (int)Math.Round(Width / Draw.Scale), H = (int)Math.Round(Height / Draw.Scale);
            var bounds = new RectangleF(0.5f, 0.5f, W - 1f, H - 1f);
            using (var clip = Draw.Round(bounds, 15f)) g.SetClip(clip);
            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(18, 33, 53), Color.FromArgb(8, 16, 29), 40f)) g.FillRectangle(bg, 0, 0, W, H);
            for (int y = 18; y < H; y += 22) for (int x = 18; x < W; x += 22)
                using (var dot = new SolidBrush(Color.FromArgb(44, 74, 108))) g.FillEllipse(dot, x, y, 1.8f, 1.8f);

            // Quiet reminders of other windows behind the always-on-top caption.
            using (var win = new SolidBrush(Color.FromArgb(17, 36, 60)))
            using (var wp = Draw.Round(new RectangleF(W * 0.07f, H * 0.13f, W * 0.34f, H * 0.34f), 9f)) g.FillPath(win, wp);
            using (var line = new Pen(Color.FromArgb(48, 83, 121), 1f))
            using (var wp = Draw.Round(new RectangleF(W * 0.07f, H * 0.13f, W * 0.34f, H * 0.34f), 9f)) g.DrawPath(line, wp);
            using (var win = new SolidBrush(Color.FromArgb(14, 30, 51)))
            using (var wp = Draw.Round(new RectangleF(W * 0.50f, H * 0.27f, W * 0.41f, H * 0.49f), 9f)) g.FillPath(win, wp);
            using (var line = new Pen(Color.FromArgb(43, 72, 105), 1f))
            using (var wp = Draw.Round(new RectangleF(W * 0.50f, H * 0.27f, W * 0.41f, H * 0.49f), 9f)) g.DrawPath(line, wp);
            using (var dots = new SolidBrush(Color.FromArgb(71, 110, 150)))
            {
                g.FillEllipse(dots, W * 0.07f + 11, H * 0.13f + 10, 4, 4);
                g.FillEllipse(dots, W * 0.50f + 11, H * 0.27f + 10, 4, 4);
                g.FillEllipse(dots, W * 0.50f + 21, H * 0.27f + 10, 4, 4);
                g.FillEllipse(dots, W * 0.50f + 31, H * 0.27f + 10, 4, 4);
            }
            using (var soft = new SolidBrush(Color.FromArgb(29, 52, 82)))
            {
                g.FillRectangle(soft, W * 0.09f, H * 0.13f + H * 0.34f * 0.34f, W * 0.19f, 4);
                g.FillRectangle(soft, W * 0.52f, H * 0.27f + H * 0.49f * 0.30f, W * 0.22f, 5);
                g.FillRectangle(soft, W * 0.52f, H * 0.27f + H * 0.49f * 0.42f, W * 0.15f, 5);
                g.FillRectangle(soft, W * 0.52f, H * 0.27f + H * 0.49f * 0.54f, W * 0.19f, 5);
            }
            // Taskbar strip.
            using (var bar = new SolidBrush(Color.FromArgb(50, 8, 18, 31))) g.FillRectangle(bar, 0, H - 11, W, 11);
            for (int i = 0; i < 4; i++) using (var icon = new SolidBrush(Color.FromArgb(62, 97, 132))) g.FillEllipse(icon, W / 2f - 25 + i * 14, H - 8, 4.5f, 4.5f);

            bool hasMiniRegion = false;
            float mx = 0f, my = 0f, mw = 0f, mh = 0f;
            if (AutoPlacement && TargetRect.HasValue)
            {
                int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN); int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
                int sw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN); int sh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
                if (sw > 0 && sh > 0)
                {
                    float pad = 8f; float uw = W - 2f * pad, uh = H - 2f * pad;
                    Rectangle rr = TargetRect.Value;
                    double nx = Math.Max(0.0, Math.Min(1.0, (rr.X - vx) / (double)sw));
                    double ny = Math.Max(0.0, Math.Min(1.0, (rr.Y - vy) / (double)sh));
                    mx = pad + (float)nx * uw; my = pad + (float)ny * uh;
                    mw = Math.Max(5f, Math.Min(uw, (float)(rr.Width / (double)sw) * uw));
                    mh = Math.Max(4f, Math.Min(uh, (float)(rr.Height / (double)sh) * uh));
                    if (mx + mw > W - pad) mx = W - pad - mw;
                    if (my + mh > H - pad) my = H - pad - mh;
                    hasMiniRegion = true;
                }
            }
            // The real overlay breathes softly. The static schematic keeps the same gold contour.
            if (hasMiniRegion)
            {
                using (var wash = new SolidBrush(Color.FromArgb(32, Palette.Gold)))
                using (var area = Draw.Round(new RectangleF(mx, my, mw, mh), 4f)) g.FillPath(wash, area);
                using (var line = new Pen(Palette.Gold, 1.8f))
                using (var area = Draw.Round(new RectangleF(mx, my, mw, mh), 4f)) g.DrawPath(line, area);
            }

            int dw = Math.Max(88, (int)Math.Round(CardWidth * 0.215f));
            int dh = 46;
            int margin = 13; int bottomGap = 21;
            float cardX;
            if (Anchor == "top-center" || Anchor == "center" || Anchor == "bottom-center") cardX = (W - dw) / 2f;
            else if (Anchor == "top-right" || Anchor == "bottom-right") cardX = W - margin - dw;
            else cardX = margin;
            float cardY;
            if (Anchor == "bottom-left" || Anchor == "bottom-center" || Anchor == "bottom-right") cardY = H - bottomGap - dh;
            else if (Anchor == "center") cardY = (H - dh) / 2f;
            else cardY = margin;
            var card = new RectangleF(cardX, cardY, dw, dh);

            if (AutoPlacement && hasMiniRegion)
            {
                string side = PlacementSide;
                if (String.IsNullOrEmpty(side))
                {
                    // Optimistic preview until the engine reports the chosen side.
                    if (my - 9f - dh >= 10f) side = "corner-top-right";
                    else if (my > H * 0.45f) side = "above";
                    else side = "below";
                }
                float gap = 9f;
                switch (side)
                {
                    case "above": cardX = mx + mw / 2f - dw / 2f; cardY = my - gap - dh; break;
                    case "below": cardX = mx + mw / 2f - dw / 2f; cardY = my + mh + gap; break;
                    case "right": cardX = mx + mw + gap; cardY = my + mh / 2f - dh / 2f; break;
                    case "left": cardX = mx - gap - dw; cardY = my + mh / 2f - dh / 2f; break;
                    case "corner-top-left": cardX = 12f; cardY = 11f; break;
                    case "corner-top-right": cardX = W - 12f - dw; cardY = 11f; break;
                    case "corner-bottom-left": cardX = 12f; cardY = H - 11f - dh; break;
                    default: cardX = W - 12f - dw; cardY = H - 11f - dh; break;
                }
                cardX = Math.Max(10f, Math.Min(W - 10f - dw, cardX));
                cardY = Math.Max(10f, Math.Min(H - 10f - dh, cardY));
                card = new RectangleF(cardX, cardY, dw, dh);
            }

            if (ArrowEnabled && Target.HasValue)
            {
                int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN); int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
                int sw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN); int sh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
                if (sw > 0 && sh > 0)
                {
                    // Map the real desktop point onto the miniature desktop, independent of the card position.
                    // Keep the marker inside the rounded frame even for extreme or virtual-screen coordinates.
                    float pad = 8f;
                    double nx = Math.Max(0.0, Math.Min(1.0, (Target.Value.X - vx) / (double)sw));
                    double ny = Math.Max(0.0, Math.Min(1.0, (Target.Value.Y - vy) / (double)sh));
                    float tx = pad + (float)nx * (W - 2f * pad);
                    float ty = pad + (float)ny * (H - 2f * pad);
                    float cx = card.X + card.Width / 2f, cy = card.Y + card.Height / 2f;
                    if (AutoPlacement && hasMiniRegion)
                    {
                        // Aim at the outline rim, just like the real engine aims at target_rect's frame.
                        if (cx < mx || cx > mx + mw || cy < my || cy > my + mh)
                        {
                            tx = Math.Max(mx, Math.Min(mx + mw, cx));
                            ty = Math.Max(my, Math.Min(my + mh, cy));
                        }
                    }
                    float dx = tx - cx, dy = ty - cy;
                    float startX = cx, startY = cy;
                    if (Math.Abs(dx) > 0.01f || Math.Abs(dy) > 0.01f)
                    {
                        float sx = Math.Abs(dx) > 0.001f ? (card.Width / 2f) / Math.Abs(dx) : float.MaxValue;
                        float sy = Math.Abs(dy) > 0.001f ? (card.Height / 2f) / Math.Abs(dy) : float.MaxValue;
                        float t = Math.Min(sx, sy);
                        if (t < 1f) { startX = cx + dx * t; startY = cy + dy * t; }
                        using (var shadow = new Pen(Color.FromArgb(180, 4, 10, 19), 5.2f)) { shadow.StartCap = LineCap.Round; shadow.EndCap = LineCap.Round; g.DrawLine(shadow, startX, startY, tx, ty); }
                        using (var pen = new Pen(Color.FromArgb(255, 209, 102), 2.8f))
                        {
                            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                            using (var cap = new AdjustableArrowCap(3.4f, 4.6f, true)) { pen.CustomEndCap = cap; g.DrawLine(pen, startX, startY, tx, ty); }
                        }
                    }
                    using (var halo = new SolidBrush(Color.FromArgb(190, 6, 14, 24))) g.FillEllipse(halo, tx - 6.5f, ty - 6.5f, 13f, 13f);
                    using (var dot = new SolidBrush(Palette.Gold)) g.FillEllipse(dot, tx - 3.6f, ty - 3.6f, 7.2f, 7.2f);
                }
            }

            using (var shadow = new SolidBrush(Color.FromArgb(105, 0, 4, 10)))
            using (var sp = Draw.Round(new RectangleF(card.X, card.Y + 3f, card.Width, card.Height), 7f)) g.FillPath(shadow, sp);
            using (var path = Draw.Round(card, 7f))
            using (var fill = new SolidBrush(CardFill)) g.FillPath(fill, path);
            using (var path = Draw.Round(card, 7f))
            using (var pen = new Pen(Palette.Cyan, 1.5f)) g.DrawPath(pen, path);
            using (var path = Draw.Round(new RectangleF(card.X + 3f, card.Y + 10f, 3f, card.Height - 20f), 1.5f))
            using (var rail = new SolidBrush(Palette.Gold)) g.FillPath(rail, path);
            using (var text = new SolidBrush(Color.FromArgb(242, 248, 250, 252)))
            {
                float lx = card.X + 13f, lw = Math.Max(12f, card.Width - 28f);
                using (var lp = Draw.Round(new RectangleF(lx, card.Y + 14f, lw * 0.68f, 4.2f), 2.1f)) g.FillPath(text, lp);
                using (var lp = Draw.Round(new RectangleF(lx, card.Y + 25f, lw * 0.48f, 4.2f), 2.1f)) g.FillPath(text, lp);
            }
            g.ResetClip();
            using (var pen = new Pen(Palette.Border, 1.25f))
            using (var path = Draw.Round(bounds, 15f)) g.DrawPath(pen, path);
        }
    }

    public sealed class BrandMark : Control
    {
        public BrandMark()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent; Size = new Size(58, 58); TabStop = false;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            float s = Math.Min(Width / Draw.Scale, Height / Draw.Scale);
            var tile = new RectangleF(1f, 1f, s - 2f, s - 2f);
            using (var path = Draw.Round(tile, s * 0.27f))
            using (var fill = new LinearGradientBrush(tile, Color.FromArgb(24, 53, 80), Color.FromArgb(11, 26, 44), 55f)) g.FillPath(fill, path);
            using (var path = Draw.Round(tile, s * 0.27f))
            using (var pen = new Pen(Color.FromArgb(118, Palette.Cyan), 1.5f)) g.DrawPath(pen, path);
            var bubble = new RectangleF(s * 0.19f, s * 0.22f, s * 0.53f, s * 0.36f);
            using (var path = Draw.Round(bubble, s * 0.10f))
            using (var fill = new SolidBrush(Color.FromArgb(250, Palette.Text))) g.FillPath(fill, path);
            using (var pen = new Pen(Palette.Cyan, s * 0.062f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, s * 0.33f, s * 0.46f, s * 0.78f, s * 0.76f);
                g.DrawLine(pen, s * 0.33f, s * 0.46f, s * 0.52f, s * 0.59f);
            }
            using (var pen = new Pen(Palette.Gold, s * 0.065f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, s * 0.58f, s * 0.61f, s * 0.77f, s * 0.76f);
            using (var fill = new SolidBrush(Palette.Gold))
            {
                var a = new PointF[] { new PointF(s * 0.82f, s * 0.81f), new PointF(s * 0.65f, s * 0.78f), new PointF(s * 0.78f, s * 0.66f) };
                g.FillPolygon(fill, a);
            }
            using (var navy = new SolidBrush(Palette.SurfaceRaised))
            {
                using (var path = Draw.Round(new RectangleF(s * 0.28f, s * 0.31f, s * 0.30f, s * 0.045f), s * 0.022f)) g.FillPath(navy, path);
                using (var path = Draw.Round(new RectangleF(s * 0.28f, s * 0.39f, s * 0.20f, s * 0.045f), s * 0.022f)) g.FillPath(navy, path);
            }
        }
    }

    public sealed class ShortcutCard : Control
    {
        private readonly string[][] rows;
        public ShortcutCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = new Font("Segoe UI", 9.25F, FontStyle.Regular, GraphicsUnit.Point);
            rows = new string[][] {
                new string[] { "Ctrl + Enter", "Показать или обновить" },
                new string[] { "Ctrl + Alt + V", "Включить / выключить голос" },
                new string[] { "Ctrl + Alt + H", "Свернуть или открыть панель" },
                new string[] { "Ctrl + Alt + L", "Скрыть все подсказки" },
                new string[] { "Esc", "Отменить выбор стрелки" }
            };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Draw.Backdrop(this));
            g.ScaleTransform(Draw.Scale, Draw.Scale);
            float W = Width / Draw.Scale;
            var bounds = new RectangleF(0.5f, 0.5f, W - 1f, Height / Draw.Scale - 1f);
            using (var path = Draw.Round(bounds, 15f))
            using (var fill = new SolidBrush(Palette.Surface)) g.FillPath(fill, path);
            using (var path = Draw.Round(bounds, 15f))
            using (var pen = new Pen(Palette.Border, 1.25f)) g.DrawPath(pen, path);
            using (var keyFont = new Font("Segoe UI Semibold", 8.3F * 96f / 72f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var pointFont = Draw.PixelFont(Font))
            using (var keyText = new SolidBrush(Palette.CyanSoft))
            using (var descText = new SolidBrush(Palette.TextSoft))
            using (var keyFill = new SolidBrush(Color.FromArgb(11, 23, 39)))
            using (var keyLine = new Pen(Color.FromArgb(48, 77, 108), 1f))
            using (var typographic = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    float rowY = 18f + i * 35f;
                    SizeF measured = g.MeasureString(rows[i][0], keyFont, 1000, typographic);
                    var key = new RectangleF(17f, rowY, Math.Max(48f, measured.Width + 20f), 26f);
                    using (var path = Draw.Round(key, 7f))
                    {
                        g.FillPath(keyFill, path); g.DrawPath(keyLine, path);
                    }
                    g.DrawString(rows[i][0], keyFont, keyText, new RectangleF(key.X, key.Y - 0.5f, key.Width, key.Height), new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap });
                    g.DrawString(rows[i][1], pointFont, descText, new RectangleF(184f, rowY - 1f, W - 200f, 28f), typographic);
                }
            }
        }
    }
}
