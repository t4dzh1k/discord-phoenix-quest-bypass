using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PhoenixQuest
{
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                using (var single = new Mutex(false, "Local\\PhoenixQuestHelper-v2"))
                {
                    if (!single.WaitOne(0)) return 0;
                    try { return Launch(args); }
                    finally { single.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Phoenix Quest Helper startup failed: " + ex.GetType().Name);
                return 1;
            }
        }
        static int Launch(string[] args)
        {
            bool connection = args.Length == 2 && args[0] == "--connection-test";
            bool smoke = args.Length == 2 && (args[0] == "--smoke-test" || connection);
            using (var tray = new TrayApplication(smoke ? Path.GetFullPath(args[1]) : null, connection)) Application.Run(tray);
            return 0;
        }
    }
    internal static class Resources
    {
        public static string DataDirectory { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoenixQuestHelper"); } }
        public static byte[] Bytes(string name)
        {
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var output = new MemoryStream())
            {
                if (input == null) throw new FileNotFoundException(name);
                input.CopyTo(output); return output.ToArray();
            }
        }
        public static bool Same(string file, byte[] expected)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(file)) return Convert.ToBase64String(sha.ComputeHash(input)) == Convert.ToBase64String(sha.ComputeHash(expected));
        }
        public static string Quote(string value)
        {
            var result = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { result.Append('\\', backslashes * 2 + 1).Append('"'); backslashes = 0; continue; }
                result.Append('\\', backslashes).Append(c); backslashes = 0;
            }
            return result.Append('\\', backslashes * 2).Append('"').ToString();
        }
    }
    internal sealed class GameProcess : IGameWindow
    {
        readonly Process process;
        public bool IsRunning { get { try { return !process.HasExited; } catch (InvalidOperationException) { return false; } } }
        public GameProcess(Quest quest, object app)
        {
            string folder = Path.Combine(Resources.DataDirectory, "games", quest.ApplicationId);
            Directory.CreateDirectory(folder);
            string executable = Path.GetFullPath(Path.Combine(folder, GameFiles.ExecutableRelativePath(app)));
            if (!executable.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid game path.");
            Directory.CreateDirectory(Path.GetDirectoryName(executable));
            var stub = Resources.Bytes("GameWindow.exe");
            if (!File.Exists(executable) || !Resources.Same(executable, stub)) File.WriteAllBytes(executable, stub);
            using (var parent = Process.GetCurrentProcess())
            {
                var name = Json.Text(app, "name");
                if (string.IsNullOrEmpty(name)) name = quest.Name;
                process = Process.Start(new ProcessStartInfo(executable) {
                    Arguments = Resources.Quote(name) + " " + parent.Id + " " + parent.StartTime.ToUniversalTime().Ticks,
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)
                });
            }
        }
        public void Dispose()
        {
            try { if (!process.HasExited) { process.CloseMainWindow(); if (!process.WaitForExit(1000)) process.Kill(); } }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
        }
    }
}
