using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PhoenixQuest
{
    internal static class TrayIcons
    {
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);

        public static Icon Load(string resource)
        {
            using (var stream = new MemoryStream(Resources.Bytes(resource)))
            using (var source = Image.FromStream(stream))
            using (var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(source, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                }
                IntPtr handle = bitmap.GetHicon();
                try { using (var borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
    }

    internal sealed class TrayApplication : ApplicationContext
    {
        readonly Icon idleIcon;
        readonly Icon workingIcon;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem stop;
        readonly ToolStripMenuItem exit;
        readonly ToolStripMenuItem profile;
        readonly System.Windows.Forms.Timer timer;
        readonly QuestWatcher watcher = new QuestWatcher();
        readonly GameCatalog catalog = new GameCatalog();
        readonly string report;
        readonly bool connectionTest;
        NativeQuestApi api;
        NativeSession session;
        QuestRunner runner;
        ActivityPrivacy privacy;
        CancellationTokenSource operation;
        Task activeTask;
        bool stopped, exiting, disposed, busy, performingQuest;

        public TrayApplication(string report = null, bool connectionTest = false)
        {
            this.report = report; this.connectionTest = connectionTest;
            idleIcon = TrayIcons.Load("logo.png");
            workingIcon = TrayIcons.Load("working.png");
            stop = new ToolStripMenuItem("Stop");
            exit = new ToolStripMenuItem("Exit");
            profile = new ToolStripMenuItem("by t4dzh1k");
            menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[] { stop, exit, profile });
            tray = new NotifyIcon {
                Icon = idleIcon, ContextMenuStrip = menu,
                Text = "Phoenix Quest Helper: waiting for a quest", Visible = true
            };
            stop.Click += (sender, args) => Stop();
            exit.Click += async (sender, args) => await RequestExit();
            profile.Click += (sender, args) => {
                try { Process.Start(new ProcessStartInfo("https://github.com/t4dzh1k") { UseShellExecute = true }); }
                catch { SetStatus("Could not open GitHub in your default browser.", performingQuest); }
            };
            timer = new System.Windows.Forms.Timer { Interval = 50 };
            timer.Tick += async (sender, args) => {
                if (report != null) { timer.Stop(); await Smoke(); return; }
                timer.Interval = 5000;
                if (busy || stopped || exiting) return;
                activeTask = Check();
                await activeTask;
            };
            timer.Start();
        }
        void SetStatus(string text, bool working = false)
        {
            if (disposed || exiting) return;
            if (stopped) { text = "Phoenix Quest Helper: stopped"; working = false; }
            tray.Icon = working ? workingIcon : idleIcon;
            // Framework NotifyIcon supports at most 63 UTF-16 characters.
            tray.Text = text.Length <= 63 ? text : text.Substring(0, 62) + "…";
        }
        void Log(string text)
        {
            // Status only: no log windows, balloons, message boxes or credentials.
            SetStatus(text, performingQuest);
        }
        void Stop()
        {
            if (stopped) return;
            stopped = true;
            timer.Stop();
            stop.Enabled = false;
            if (operation != null) operation.Cancel();
            SetStatus("Phoenix Quest Helper: stopped");
        }
        async Task RequestExit()
        {
            if (exiting) return;
            Stop();
            exiting = true;
            exit.Enabled = false;
            if (activeTask != null)
            {
                try { await activeTask; }
                catch { /* The active operation has already stopped. */ }
            }
            tray.Visible = false;
            ExitThread();
        }
        async Task Check()
        {
            if (busy || stopped || exiting) return;
            busy = true;
            operation = new CancellationTokenSource();
            try
            {
                var active = NativeSession.Find();
                if (session == null || session.Key != active.Key)
                {
                    if (api != null) api.Dispose();
                    session = active; api = new NativeQuestApi(session);
                    runner = new QuestRunner(api, Log, (q, app) => new GameProcess(q, app), catalog: catalog);
                    privacy = new ActivityPrivacy(api, new PrivacyRecovery(session.Key));
                    if (await runner.Account(operation.Token) != session.UserId) throw new SessionUnavailable("Session does not match the Phoenix account.");
                }
                await privacy.Recover();
                var snapshot = await runner.List(operation.Token);
                var executing = watcher.Take(session.Key, snapshot);
                if (executing == null)
                {
                    SetStatus("Phoenix Quest Helper: waiting for a game quest");
                    return;
                }
                SetStatus("Running: " + executing.Name, true);
                performingQuest = true;
                await privacy.RunHidden(() => runner.Run(executing, session.UserId, operation.Token), operation.Token);
                SetStatus("Quest completed. Claim your reward in Phoenix.");
            }
            catch (OperationCanceledException)
            {
                if (!stopped && !exiting) SetStatus("Discord timed out. Checking the connection again.");
            }
            catch (SessionUnavailable ex)
            {
                session = null;
                SetStatus(ex.Message);
            }
            catch (ApiFailure ex)
            {
                SetStatus(ex.Status == 401 ? "Session rejected. Restart Phoenix." : ex.Message);
            }
            catch (Exception ex)
            {
                SetStatus(ex is InvalidOperationException ? ex.Message : ex is HttpRequestException ? "Cannot connect to Discord." : "Error: " + ex.GetType().Name);
            }
            finally
            {
                operation.Dispose(); operation = null; busy = false; performingQuest = false;
                if (!disposed && !exiting) tray.Icon = idleIcon;
            }
        }
        async Task Smoke()
        {
            try
            {
                if (connectionTest)
                {
                    var active = NativeSession.Find();
                    using (var testApi = new NativeQuestApi(active))
                    {
                        var testRunner = new QuestRunner(testApi, text => { }, (q, app) => { throw new Exception("Game processes forbidden in connection test"); });
                        if (await testRunner.Account(CancellationToken.None) != active.UserId) throw new Exception("Account mismatch");
                        var quests = await testRunner.List(CancellationToken.None);
                        foreach (var quest in quests.Where(q => q.Active)) await catalog.Get(quest.ApplicationId, CancellationToken.None);
                        File.WriteAllText(report, "PASS: active Phoenix session and catalog verified for " + quests.Count(q => q.Active) + " accepted play-time quests. No progress requests, game processes or credential logging.");
                    }
                }
                else
                {
                    if (Application.OpenForms.Count != 0 || MainForm != null) throw new Exception("Unexpected helper window");
                    if (!tray.Visible || menu.Items.Count != 3 || menu.Items[0] != stop || menu.Items[1] != exit || menu.Items[2] != profile || profile.Text != "by t4dzh1k" || stop.Text != "Stop" || exit.Text != "Exit") throw new Exception("Tray menu mismatch");
                    if (!ReferenceEquals(tray.Icon, idleIcon)) throw new Exception("Default icon mismatch");
                    SetStatus("Smoke test: running", true);
                    if (!ReferenceEquals(tray.Icon, workingIcon)) throw new Exception("Working icon mismatch");
                    SetStatus("Smoke test: idle");
                    if (!ReferenceEquals(tray.Icon, idleIcon)) throw new Exception("Idle icon restoration");
                    bool cleanedUp = false;
                    operation = new CancellationTokenSource();
                    var cancellation = operation;
                    activeTask = SimulatedJob(cancellation.Token, () => cleanedUp = true);
                    SetStatus("Smoke test: running", true);
                    stop.PerformClick();
                    await activeTask;
                    if (!stopped || stop.Enabled || !cancellation.IsCancellationRequested || !cleanedUp) throw new Exception("Stop did not cancel and clean up");
                    if (!tray.Visible || !ReferenceEquals(tray.Icon, idleIcon)) throw new Exception("Stop did not retain idle tray");
                    cancellation.Dispose(); operation = null;
                    performingQuest = true;
                    Log("A late progress callback");
                    if (!ReferenceEquals(tray.Icon, idleIcon)) throw new Exception("Stopped icon changed back to working");
                    SetStatus(new string('x', 100));
                    if (Application.OpenForms.Count != 0) throw new Exception("Stop opened a window");
                    exit.PerformClick();
                    if (!exiting || tray.Visible) throw new Exception("Exit did not remove tray icon");
                    File.WriteAllText(report, "PASS: windowless ApplicationContext, embedded logo.png/working.png, Stop/Exit/by t4dzh1k menu items, running/idle icon changes, Stop cancels work and retains idle tray, Exit removes tray icon. No credentials or network requests.");
                    return;
                }
            }
            catch (Exception ex)
            {
                File.WriteAllText(report, "FAIL: " + (ex is ApiFailure || ex is SessionUnavailable ? ex.Message : ex.GetType().Name + ": " + ex.Message));
            }
            await RequestExit();
        }
        static async Task SimulatedJob(CancellationToken token, Action cleanup)
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { }
            finally { cleanup(); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                stopped = true; exiting = true;
                timer.Stop();
                if (operation != null) operation.Cancel();
                tray.Visible = false; tray.Dispose(); menu.Dispose();
                timer.Dispose(); idleIcon.Dispose(); workingIcon.Dispose();
                catalog.Dispose(); if (api != null) api.Dispose();
                disposed = true;
            }
            base.Dispose(disposing);
        }
    }
}
