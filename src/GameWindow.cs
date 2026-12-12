using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

internal static class GameWindowProgram
{
    sealed class BackgroundGameWindow : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
    }
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 3) return;
        int parentId; long parentStart;
        if (!int.TryParse(args[1], out parentId) || !long.TryParse(args[2], out parentStart)) return;
        Application.EnableVisualStyles();
        // Keep a discoverable HWND: Phoenix's scanner skips truly hidden windows.
        // A minimized, owned window has WS_VISIBLE but no desktop/taskbar presence.
        var window = new BackgroundGameWindow {
            Text = args[0], ClientSize = new Size(800, 450),
            WindowState = FormWindowState.Minimized, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000),
            BackColor = Color.FromArgb(25, 28, 38), ForeColor = Color.White
        };
        window.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 18), Text = args[0] + "\n\nPhoenix Quest Helper\n\nCheck the tray icon for progress." });
        var timer = new Timer { Interval = 2000 };
        timer.Tick += (s, e) => {
            try { using (var parent = Process.GetProcessById(parentId)) { if (parent.StartTime.ToUniversalTime().Ticks != parentStart) window.Close(); } }
            catch { window.Close(); }
        };
        timer.Start();
        Application.Run(window);
        timer.Dispose();
    }
}
