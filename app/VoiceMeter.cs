using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    /// <summary>Compact live audio level ornament. It reflects microphone energy only; it never stores audio.</summary>
    public sealed class VoiceMeter : Control
    {
        private float level;
        private float phase;
        private bool active;
        private readonly Timer animation;
        public VoiceMeter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent; TabStop = false;
            animation = new Timer(); animation.Interval = 45; animation.Tick += delegate { phase += 0.20f; if (phase > 1000f) phase = 0f; Invalidate(); };
        }
        public void SetInput(float energy, bool listening)
        {
            level = Math.Max(0f, Math.Min(1f, energy)); active = listening;
            if (listening && !animation.Enabled) animation.Start(); else if (!listening && animation.Enabled) { animation.Stop(); level = 0f; }
            Invalidate();
        }
        protected override void Dispose(bool disposing) { if (disposing) animation.Dispose(); base.Dispose(disposing); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Draw.Backdrop(this)); g.ScaleTransform(Draw.Scale, Draw.Scale);
            float W = Width / Draw.Scale, H = Height / Draw.Scale; int count = 19; float step = W / count;
            for (int i = 0; i < count; i++)
            {
                float wave = 0.5f + 0.5f * (float)Math.Sin(i * 0.73f + phase);
                float q = 1f - Math.Abs((i - (count - 1) / 2f) / ((count - 1) / 2f + 0.01f));
                float amp = active ? Math.Min(1f, 0.12f + level * 5.5f * (0.35f + 0.65f * wave) * (0.35f + 0.65f * q)) : 0.10f;
                float h = Math.Max(3f, amp * H); float x = i * step + 1.5f;
                var bar = new RectangleF(x, (H - h) / 2f, Math.Max(2f, step - 3.2f), h);
                Color c = active ? Draw.Mix(Palette.Cyan, Palette.Green, Math.Min(1f, level * 8f + i / (float)count * 0.35f)) : Draw.Mix(Palette.Border, Palette.Muted, 0.28f);
                using (var path = Draw.Round(bar, Math.Min(2.5f, bar.Width / 2f))) using (var brush = new SolidBrush(c)) g.FillPath(brush, path);
            }
        }
    }
}