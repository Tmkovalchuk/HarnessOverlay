using System;
using System.Drawing;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    internal delegate void PickCompletedHandler(Point? point, bool cancelled);

    /// <summary>
    /// Full-desktop pick surface. It is almost transparent so the user still sees
    /// the underlying application, but it owns the pointer during target selection.
    /// The target therefore receives no stray click and the coordinates need no hook.
    /// </summary>
    internal sealed class PickSurface : Form
    {
        private readonly PickCompletedHandler completed;
        private bool completedOnce;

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
            Opacity = 0.06;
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
            if (e.Button == MouseButtons.Left && !completedOnce)
            {
                // The surface can span monitors with negative virtual coordinates.
                // PointToScreen returns the real physical pointer position in that space.
                Complete(PointToScreen(e.Location), false);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && !completedOnce)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Complete(null, true);
            }
        }

        private void Complete(Point? point, bool cancelled)
        {
            if (completedOnce) return;
            completedOnce = true;
            Hide();
            var callback = completed;
            if (callback != null) callback(point, cancelled);
        }

        // Alt+F4 (or any other close request) cancels the picker just like Escape,
        // so the panel cannot remain hidden with target selection armed forever.
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (completedOnce) return;
            completedOnce = true;
            if (completed != null) completed(null, true);
        }
    }
}
