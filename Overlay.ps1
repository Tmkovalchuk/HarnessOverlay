param([string]$Text = "Overlay test", [int]$X = 100, [int]$Y = 100, [int]$Seconds = 15, [int]$Size = 18)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
public sealed class OverlayNote : Form {
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
protected override bool ShowWithoutActivation { get { return true; } }
protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x080800A0; return p; } }
public OverlayNote(string text, int x, int y, int size, int seconds) {
FormBorderStyle = FormBorderStyle.None;
ShowInTaskbar = false;
StartPosition = FormStartPosition.Manual;
Location = new Point(x, y);
TopMost = true;
BackColor = Color.FromArgb(28, 34, 45);
Opacity = 0.95;
AutoSize = true;
AutoSizeMode = AutoSizeMode.GrowAndShrink;
Padding = new Padding(10, 6, 10, 6);
var label = new Label();
label.AutoSize = true;
label.Location = new Point(10, 6);
label.MaximumSize = new Size(500, 0);
label.Font = new Font("Segoe UI", Math.Max(10, Math.Min(size, 48)), FontStyle.Regular, GraphicsUnit.Point);
label.ForeColor = Color.White;
label.Text = text;
label.Margin = System.Windows.Forms.Padding.Empty;
Controls.Add(label);
var timer = new Timer();
timer.Interval = Math.Max(1, Math.Min(seconds, 120)) * 1000;
timer.Tick += (s, e) => { timer.Stop(); Close(); };
Shown += (s, e) => { Location = new Point(x, y); timer.Start(); };
}
}
'@
[OverlayNote]::SetProcessDPIAware() | Out-Null
[System.Windows.Forms.Application]::Run([OverlayNote]::new($Text, $X, $Y, $Size, $Seconds))