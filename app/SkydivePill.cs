using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    public enum SkydiveVisualState { Idle, Loading, Listening, Hearing, Thinking, Acting, Error }
    public enum SkydiveRunMode { Guide = 0, Act = 1, Watch = 2 }

    /// <summary>Ultra-clean Skydive glass HUD capsule: Aurora Orb, quick command input with placeholder, Mode pill, Stop pill, Studio button. Zero square control artifacts.</summary>
    public sealed class SkydivePill : Form
    {
        private const string PlaceholderText = "Спросите или введите команду…";
        private readonly ToolTip tips = new ToolTip();
        private readonly Timer animTimer;
        private readonly TextBox promptBox;

        private SkydiveVisualState state = SkydiveVisualState.Loading;
        private string statusText = "Skydive · Готов к работе";
        private float energy;
        private float smoothEnergy;
        private float phase;
        private SkydiveRunMode runMode = SkydiveRunMode.Guide;
        private bool micReady;
        private bool micListening;
        private bool dragging;
        private Point dragStart;
        private bool positioned;
        private float scale = 1f;
        private bool showingPlaceholder = true;

        // Hit-test rects in physical pixels (updated on layout/scale)
        private RectangleF orbRect;
        private RectangleF inputRect;
        private RectangleF modeRect;
        private RectangleF stopRect;
        private RectangleF menuRect;

        private int hoverTarget = -1;   // 0=orb, 1=mode, 2=stop, 3=menu
        private int pressTarget = -1;
        private int lastTipTarget = -1;

        public event Action MicToggled;
        public event Action<SkydiveRunMode> ModeChanged;
        public event Action StopRequested;
        public event Action StudioRequested;
        public event Action<string> PromptSubmitted;

        public SkydivePill()
        {
            Text = "Skydive HUD";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(10, 15, 28);
            ForeColor = Palette.Text;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(640, 66);

            promptBox = new TextBox();
            promptBox.BorderStyle = BorderStyle.None;
            promptBox.BackColor = Color.FromArgb(17, 25, 42);
            promptBox.ForeColor = Color.FromArgb(118, 138, 168);
            promptBox.Font = new Font("Segoe UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            promptBox.Text = PlaceholderText;
            promptBox.KeyDown += OnPromptKeyDown;
            promptBox.Enter += OnPromptEnter;
            promptBox.Leave += OnPromptLeave;
            Controls.Add(promptBox);

            MouseMove += OnHudMouseMove;
            MouseDown += OnHudMouseDown;
            MouseUp += OnHudMouseUp;
            MouseLeave += delegate
            {
                hoverTarget = -1; pressTarget = -1; lastTipTarget = -1;
                Cursor = Cursors.Default;
                tips.SetToolTip(this, "");
                Invalidate();
            };

            animTimer = new Timer();
            animTimer.Interval = 28;
            animTimer.Tick += delegate
            {
                float speed = (state == SkydiveVisualState.Thinking || state == SkydiveVisualState.Acting) ? 0.19f : 0.085f;
                phase += speed;
                if (phase > 6283f) phase = 0f;
                smoothEnergy += (energy - smoothEnergy) * 0.25f;
                Invalidate(new Rectangle(0, 0, (int)(74 * scale), Height));
            };
            animTimer.Start();
        }

        private void ComputeLayout()
        {
            float s = scale;
            orbRect = new RectangleF(13 * s, 11 * s, 44 * s, 44 * s);
            inputRect = new RectangleF(68 * s, 27 * s, 326 * s, 29 * s);
            modeRect = new RectangleF(408 * s, 14 * s, 102 * s, 38 * s);
            stopRect = new RectangleF(518 * s, 14 * s, 68 * s, 38 * s);
            menuRect = new RectangleF(594 * s, 14 * s, 36 * s, 38 * s);

            promptBox.Bounds = new Rectangle(
                (int)Math.Round(inputRect.X + 12 * s),
                (int)Math.Round(inputRect.Y + 5 * s),
                (int)Math.Round(inputRect.Width - 24 * s),
                (int)Math.Round(inputRect.Height - 8 * s));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!positioned)
            {
                float dpi; using (var g = CreateGraphics()) dpi = g.DpiX;
                scale = Math.Max(1f, dpi / 96f);
                ClientSize = new Size((int)Math.Round(640 * scale), (int)Math.Round(66 * scale));
                ComputeLayout();
                ApplyRoundedRegion();
                var wa = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - (int)(18 * scale));
                positioned = true;
            }
        }

        private void ApplyRoundedRegion()
        {
            using (var path = Draw.Round(new RectangleF(0, 0, Width, Height), Height / 2f))
            {
                Region = new Region(path);
            }
        }

        private void OnPromptEnter(object sender, EventArgs e)
        {
            if (showingPlaceholder)
            {
                showingPlaceholder = false;
                promptBox.Text = "";
                promptBox.ForeColor = Color.FromArgb(241, 245, 249);
            }
            Invalidate();
        }

        private void OnPromptLeave(object sender, EventArgs e)
        {
            if (String.IsNullOrWhiteSpace(promptBox.Text))
            {
                showingPlaceholder = true;
                promptBox.Text = PlaceholderText;
                promptBox.ForeColor = Color.FromArgb(118, 138, 168);
            }
            Invalidate();
        }

        private void OnPromptKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (showingPlaceholder) return;
                string text = promptBox.Text.Trim();
                if (text.Length > 0)
                {
                    promptBox.Text = "";
                    if (PromptSubmitted != null) PromptSubmitted(text);
                }
            }
        }

        public void SetMode(SkydiveRunMode mode)
        {
            runMode = mode;
            Invalidate();
        }

        public void SetVoiceState(SkydiveVisualState newState, string label, bool ready, bool listening)
        {
            state = newState;
            micReady = ready;
            micListening = listening;
            if (!String.IsNullOrEmpty(label)) statusText = label;
            Invalidate();
        }

        public void SetEnergy(float level)
        {
            energy = Math.Max(0f, Math.Min(1f, level));
        }

        private int HitTest(Point pt)
        {
            if (orbRect.Contains(pt)) return 0;
            if (modeRect.Contains(pt)) return 1;
            if (stopRect.Contains(pt)) return 2;
            if (menuRect.Contains(pt)) return 3;
            return -1;
        }

        private void OnHudMouseMove(object sender, MouseEventArgs e)
        {
            if (dragging)
            {
                Point cur = Cursor.Position;
                Location = new Point(Location.X + (cur.X - dragStart.X), Location.Y + (cur.Y - dragStart.Y));
                dragStart = cur;
                return;
            }
            int hit = HitTest(e.Location);
            if (hit != hoverTarget)
            {
                hoverTarget = hit;
                Cursor = (hit >= 0) ? Cursors.Hand : Cursors.SizeAll;
                Invalidate();
            }
            if (hit != lastTipTarget)
            {
                lastTipTarget = hit;
                if (hit == 0) tips.SetToolTip(this, micListening ? "Слушаю (клик или Ctrl+Alt+V — выключить микрофон)" : "Клик или Ctrl+Alt+V — включить микрофон");
                else if (hit == 1)
                {
                    if (runMode == SkydiveRunMode.Guide) tips.SetToolTip(this, "Режим «Покажи»: карандашная обводка. Клик → «Сделай».");
                    else if (runMode == SkydiveRunMode.Act) tips.SetToolTip(this, "Режим «Сделай»: быстрый Computer-Use (сам нажимает). Клик → «Проверяй».");
                    else tips.SetToolTip(this, "Режим «Проверяй»: следит за вашими действиями и проверяет каждый шаг. Клик → «Покажи».");
                }
                else if (hit == 2) tips.SetToolTip(this, "Мгновенная остановка и очистка экрана (или двойной Esc)");
                else if (hit == 3) tips.SetToolTip(this, "Открыть полную панель настроек (Ctrl+Alt+H)");
                else tips.SetToolTip(this, "Перетащите капсулу в любое место экрана");
            }
        }

        private void OnHudMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int hit = HitTest(e.Location);
            if (hit >= 0)
            {
                pressTarget = hit;
                Invalidate();
            }
            else if (!inputRect.Contains(e.Location))
            {
                dragging = true;
                dragStart = Cursor.Position;
            }
        }

        private void OnHudMouseUp(object sender, MouseEventArgs e)
        {
            if (dragging) { dragging = false; return; }
            int pressed = pressTarget;
            pressTarget = -1;
            Invalidate();
            if (pressed >= 0 && HitTest(e.Location) == pressed)
            {
                if (pressed == 0)
                {
                    if (micReady && MicToggled != null) MicToggled();
                }
                else if (pressed == 1)
                {
                    runMode = (SkydiveRunMode)(((int)runMode + 1) % 3);
                    Invalidate();
                    if (ModeChanged != null) ModeChanged(runMode);
                }
                else if (pressed == 2)
                {
                    if (StopRequested != null) StopRequested();
                }
                else if (pressed == 3)
                {
                    if (StudioRequested != null) StudioRequested();
                }
            }
        }

        private Color StateAccent()
        {
            switch (state)
            {
                case SkydiveVisualState.Listening: return Color.FromArgb(56, 189, 248);
                case SkydiveVisualState.Hearing: return Color.FromArgb(125, 211, 252);
                case SkydiveVisualState.Thinking: return Color.FromArgb(139, 92, 246);
                case SkydiveVisualState.Acting: return Color.FromArgb(52, 211, 153);
                case SkydiveVisualState.Error: return Color.FromArgb(251, 113, 133);
                case SkydiveVisualState.Loading: return Color.FromArgb(251, 191, 36);
                default: return Color.FromArgb(96, 165, 250);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(BackColor);

            float s = scale;
            Color accent = StateAccent();
            var outer = new RectangleF(1f, 1f, Width - 2f, Height - 2f);

            // 1. Frosted obsidian glass capsule backdrop
            using (var path = Draw.Round(outer, Height / 2f))
            {
                using (var bg = new LinearGradientBrush(outer, Color.FromArgb(19, 28, 46), Color.FromArgb(10, 15, 28), 90f))
                    g.FillPath(bg, path);

                // Subtle top specular glass sheen
                var sheenRect = new RectangleF(outer.X + 20 * s, outer.Y + 1.5f, outer.Width - 40 * s, outer.Height * 0.44f);
                using (var sheenPath = Draw.Round(sheenRect, sheenRect.Height / 2f))
                using (var sheenBrush = new LinearGradientBrush(sheenRect, Color.FromArgb(20, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    g.FillPath(sheenBrush, sheenPath);

                // Luminous outer glass rim
                int rimAlpha = (state == SkydiveVisualState.Idle) ? 95 : 185;
                using (var rimPen = new Pen(Draw.Alpha(accent, rimAlpha), 1.4f * s))
                    g.DrawPath(rimPen, path);
            }

            // 2. Multi-layered Aurora Skydive Orb (left)
            PaintAuroraOrb(g, accent, s);

            // 3. Status line (above input)
            Color statusColor = Color.FromArgb(148, 179, 212);
            if (state == SkydiveVisualState.Error) statusColor = Color.FromArgb(253, 164, 175);
            else if (state == SkydiveVisualState.Acting) statusColor = Color.FromArgb(110, 231, 183);
            else if (state == SkydiveVisualState.Thinking) statusColor = Color.FromArgb(196, 181, 253);
            else if (state == SkydiveVisualState.Listening || state == SkydiveVisualState.Hearing) statusColor = Color.FromArgb(125, 211, 252);

            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var font = new Font("Segoe UI Semibold", 7.8F, FontStyle.Regular, GraphicsUnit.Point))
            using (var sb = new SolidBrush(statusColor))
            {
                var statusBounds = new RectangleF(inputRect.X + 2 * s, 7 * s, inputRect.Width - 4 * s, 18 * s);
                g.DrawString(statusText, font, sb, statusBounds, sf);
            }

            // 4. Recessed input pill
            bool focused = promptBox.Focused;
            using (var ipath = Draw.Round(inputRect, 14f * s))
            using (var ibrush = new SolidBrush(Color.FromArgb(17, 25, 42)))
            using (var ipen = new Pen(focused ? Draw.Alpha(accent, 175) : Color.FromArgb(42, 58, 86), focused ? 1.3f * s : 1.0f * s))
            {
                g.FillPath(ibrush, ipath);
                g.DrawPath(ipen, ipath);
            }

            // Subtle vertical divider between input and actions
            using (var divPen = new Pen(Color.FromArgb(35, 148, 163, 184), 1f * s))
                g.DrawLine(divPen, 400 * s, 16 * s, 400 * s, Height - 16 * s);

            // 5. Mode Pill ("Покажи" / "Сделай") — seamless glass pill with status dot
            PaintModeButton(g, s);

            // 6. Stop Pill ("Стоп") — crisp crimson glass pill with vector stop square
            PaintStopButton(g, s);

            // 7. Studio Menu button — sleek glass circle/pill with 3-bar vector icon
            PaintMenuButton(g, s);
        }

        private void PaintAuroraOrb(Graphics g, Color accent, float s)
        {
            float cx = orbRect.X + orbRect.Width / 2f;
            float cy = orbRect.Y + orbRect.Height / 2f;
            float pulse = (float)Math.Sin(phase) * 0.5f + 0.5f;
            float react = (state == SkydiveVisualState.Listening || state == SkydiveVisualState.Hearing)
                ? smoothEnergy * 6.5f * s
                : pulse * 2.2f * s;
            float hoverBoost = (hoverTarget == 0) ? 1.8f * s : 0f;

            // Outer breathing aura
            float auraR = 20f * s + react + hoverBoost;
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - auraR, cy - auraR, auraR * 2f, auraR * 2f);
                using (var pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterColor = Draw.Alpha(accent, 85 + (int)(pulse * 40));
                    pgb.SurroundColors = new[] { Color.FromArgb(0, accent) };
                    g.FillEllipse(pgb, cx - auraR, cy - auraR, auraR * 2f, auraR * 2f);
                }
            }

            // Core glass sphere with rotating aurora highlight
            float coreR = 13.5f * s + react * 0.28f;
            Color secondary = (state == SkydiveVisualState.Acting)
                ? Color.FromArgb(16, 185, 129)
                : (state == SkydiveVisualState.Thinking ? Color.FromArgb(99, 102, 241) : Color.FromArgb(37, 99, 235));

            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - coreR, cy - coreR, coreR * 2f, coreR * 2f);
                using (var pgb = new PathGradientBrush(gp))
                {
                    float ox = (float)Math.Cos(phase * 0.7f) * coreR * 0.28f;
                    float oy = (float)Math.Sin(phase * 0.7f) * coreR * 0.28f - coreR * 0.15f;
                    pgb.CenterPoint = new PointF(cx + ox, cy + oy);
                    pgb.CenterColor = Color.FromArgb(255, 245, 252, 255);
                    pgb.SurroundColors = new[] { Draw.Mix(accent, secondary, 0.45f) };
                    g.FillEllipse(pgb, cx - coreR, cy - coreR, coreR * 2f, coreR * 2f);
                }
                // Glossy top crescent reflection
                using (var rim = new Pen(Color.FromArgb(110, 255, 255, 255), 1.0f * s))
                    g.DrawEllipse(rim, cx - coreR + 0.5f, cy - coreR + 0.5f, (coreR - 0.5f) * 2f, (coreR - 0.5f) * 2f);
            }
        }

        private void PaintModeButton(Graphics g, float s)
        {
            bool hover = hoverTarget == 1;
            bool press = pressTarget == 1;
            Color top, bot, border, dot, fg;
            string caption;
            if (runMode == SkydiveRunMode.Act)
            {
                top = press ? Color.FromArgb(11, 56, 48) : (hover ? Color.FromArgb(20, 88, 74) : Color.FromArgb(15, 70, 59));
                bot = Color.FromArgb(10, 48, 41);
                border = Color.FromArgb(52, 211, 153);
                dot = Color.FromArgb(110, 231, 183);
                fg = Color.FromArgb(220, 252, 231);
                caption = "Сделай";
            }
            else if (runMode == SkydiveRunMode.Watch)
            {
                top = press ? Color.FromArgb(46, 26, 84) : (hover ? Color.FromArgb(74, 42, 128) : Color.FromArgb(58, 33, 102));
                bot = Color.FromArgb(36, 20, 68);
                border = Color.FromArgb(167, 139, 250);
                dot = Color.FromArgb(196, 181, 253);
                fg = Color.FromArgb(237, 233, 254);
                caption = "Проверяй";
            }
            else
            {
                top = press ? Color.FromArgb(14, 44, 64) : (hover ? Color.FromArgb(24, 72, 100) : Color.FromArgb(17, 56, 80));
                bot = Color.FromArgb(12, 39, 58);
                border = Color.FromArgb(56, 189, 248);
                dot = Color.FromArgb(125, 211, 252);
                fg = Color.FromArgb(224, 247, 255);
                caption = "Покажи";
            }

            using (var path = Draw.Round(modeRect, modeRect.Height / 2f))
            using (var bg = new LinearGradientBrush(modeRect, top, bot, 90f))
            using (var pen = new Pen(Draw.Alpha(border, hover ? 235 : 165), 1.2f * s))
            {
                g.FillPath(bg, path);
                g.DrawPath(pen, path);
            }

            // Luminous indicator dot
            float dotR = 3.6f * s;
            float dotX = modeRect.X + 13 * s;
            float dotY = modeRect.Y + modeRect.Height / 2f;
            using (var glow = new SolidBrush(Draw.Alpha(dot, 70)))
                g.FillEllipse(glow, dotX - dotR * 1.9f, dotY - dotR * 1.9f, dotR * 3.8f, dotR * 3.8f);
            using (var db = new SolidBrush(dot))
                g.FillEllipse(db, dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f);

            using (var font = new Font("Segoe UI Semibold", runMode == SkydiveRunMode.Watch ? 8.3F : 9.0F, FontStyle.Regular, GraphicsUnit.Point))
            using (var tb = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                var tr = new RectangleF(modeRect.X + 15 * s, modeRect.Y, modeRect.Width - 18 * s, modeRect.Height);
                g.DrawString(caption, font, tb, tr, sf);
            }
        }

        private void PaintStopButton(Graphics g, float s)
        {
            bool hover = hoverTarget == 2;
            bool press = pressTarget == 2;
            Color top = press ? Color.FromArgb(118, 22, 38) : (hover ? Color.FromArgb(190, 32, 58) : Color.FromArgb(152, 27, 48));
            Color bot = Color.FromArgb(110, 19, 34);
            Color border = Color.FromArgb(251, 113, 133);

            using (var path = Draw.Round(stopRect, stopRect.Height / 2f))
            using (var bg = new LinearGradientBrush(stopRect, top, bot, 90f))
            using (var pen = new Pen(Draw.Alpha(border, hover ? 245 : 180), 1.2f * s))
            {
                g.FillPath(bg, path);
                g.DrawPath(pen, path);
            }

            // Crisp vector stop square + label
            float sq = 7.5f * s;
            var sqRect = new RectangleF(stopRect.X + 12 * s, stopRect.Y + (stopRect.Height - sq) / 2f, sq, sq);
            using (var sqPath = Draw.Round(sqRect, 1.8f * s))
            using (var wb = new SolidBrush(Color.FromArgb(255, 241, 242)))
                g.FillPath(wb, sqPath);

            using (var font = new Font("Segoe UI Semibold", 8.8F, FontStyle.Regular, GraphicsUnit.Point))
            using (var tb = new SolidBrush(Color.White))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                var tr = new RectangleF(stopRect.X + 18 * s, stopRect.Y, stopRect.Width - 22 * s, stopRect.Height);
                g.DrawString("Стоп", font, tb, tr, sf);
            }
        }

        private void PaintMenuButton(Graphics g, float s)
        {
            bool hover = hoverTarget == 3;
            bool press = pressTarget == 3;
            Color fill = press ? Color.FromArgb(22, 34, 54) : (hover ? Color.FromArgb(35, 51, 78) : Color.FromArgb(24, 36, 56));
            Color border = hover ? Color.FromArgb(100, 148, 196) : Color.FromArgb(52, 70, 100);

            using (var path = Draw.Round(menuRect, menuRect.Height / 2f))
            using (var bg = new SolidBrush(fill))
            using (var pen = new Pen(border, 1.1f * s))
            {
                g.FillPath(bg, path);
                g.DrawPath(pen, path);
            }

            // Crisp 3-line vector hamburger icon
            float cx = menuRect.X + menuRect.Width / 2f;
            float cy = menuRect.Y + menuRect.Height / 2f;
            float halfW = 6.5f * s;
            using (var pen = new Pen(hover ? Color.White : Color.FromArgb(203, 213, 225), 1.6f * s))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - halfW, cy - 4.2f * s, cx + halfW, cy - 4.2f * s);
                g.DrawLine(pen, cx - halfW, cy, cx + halfW, cy);
                g.DrawLine(pen, cx - halfW, cy + 4.2f * s, cx + halfW, cy + 4.2f * s);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (animTimer != null) animTimer.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
