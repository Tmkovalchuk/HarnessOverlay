using System;
using System.Drawing;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    internal delegate void PickCompletedHandler(Rectangle? area, Point point, bool cancelled);

    /// <summary>
    /// Full-desktop pick surface. It is almost transparent so the user still sees
    /// the underlying application, but it owns the pointer during target selection.
    /// A short click selects a point for an arrow; dragging frames a whole control.
    /// The target receives no stray click and the coordinates need no hook.
    /// </summary>
    internal sealed class PickSurface : Form
    {
        private readonly PickCompletedHandler completed;
        private bool completedOnce;
        private bool dragging;
        private Point dragStartScreen;
        private Point dragCurrentScreen;
        private const float BaseOpacity = 0.06f;

        public PickSurface(Rectangle screenBounds, PickCompletedHandler completed)
        {
            this.completed = completed;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = screenBounds;
            TopMost = true;
            BackColor = Palette.Navy;
            Opacity = BaseOpacity;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            DoubleBuffered = true;
            Text = "Harness Overlay — выбор цели";
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Focus();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !completedOnce && !dragging)
            {
                // The surface can span monitors with negative virtual coordinates.
                // PointToScreen returns the real physical pointer position in that space.
                dragStartScreen = PointToScreen(e.Location);
                dragCurrentScreen = dragStartScreen;
                dragging = true;
                Opacity = 0.20;
                Capture = true;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging || completedOnce) return;
            dragCurrentScreen = PointToScreen(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !dragging || completedOnce) return;
            dragging = false;
            Capture = false;
            Point end = PointToScreen(e.Location);
            int dx = Math.Abs(end.X - dragStartScreen.X), dy = Math.Abs(end.Y - dragStartScreen.Y);
            if (dx >= 8 || dy >= 8)
            {
                // Inclusive pixel bounds: dragging from the first to the last pixel of a control frames it completely.
                int left = Math.Min(dragStartScreen.X, end.X), top = Math.Min(dragStartScreen.Y, end.Y);
                Complete(new Rectangle(left, top, dx + 1, dy + 1), end, false);
            }
            else Complete(null, end, false);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!dragging || completedOnce) return;
            Point a = PointToClient(dragStartScreen), b = PointToClient(dragCurrentScreen);
            Rectangle local = Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var wash = new SolidBrush(Color.FromArgb(40, 255, 209, 102))) e.Graphics.FillRectangle(wash, local);
            using (var pen = new Pen(Palette.Gold, 2.5f)) e.Graphics.DrawRectangle(pen, local);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && !completedOnce)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                dragging = false;
                Complete(null, Point.Empty, true);
            }
        }

        private void Complete(Rectangle? area, Point point, bool cancelled)
        {
            if (completedOnce) return;
            completedOnce = true;
            dragging = false;
            Hide();
            var callback = completed;
            if (callback != null) callback(area, point, cancelled);
        }

        // Alt+F4 (or any other close request) cancels the picker just like Escape,
        // so the panel cannot remain hidden with target selection armed forever.
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (completedOnce) return;
            completedOnce = true;
            dragging = false;
            if (completed != null) completed(null, Point.Empty, true);
        }
    }
}
