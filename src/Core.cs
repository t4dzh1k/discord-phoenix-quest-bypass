using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PhoenixQuest
{
    public static class Json
    {
        public static readonly JavaScriptSerializer Codec = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        public static object Parse(string value) { return Codec.DeserializeObject(value); }
        public static string Write(object value) { return Codec.Serialize(value); }
        public static object At(object obj, params string[] names)
        {
            var map = obj as IDictionary<string, object>;
            if (map == null) return null;
            foreach (var name in names) { object result; if (map.TryGetValue(name, out result)) return result; }
            return null;
        }
        public static string Text(object obj, params string[] names) { return Convert.ToString(At(obj, names), CultureInfo.InvariantCulture); }
        public static double Number(object obj, params string[] names)
        {
            double result;
            return double.TryParse(Text(obj, names), NumberStyles.Float, CultureInfo.InvariantCulture, out result) && !double.IsNaN(result) && !double.IsInfinity(result) ? result : 0;
        }
        public static IEnumerable<object> Items(object obj)
        {
            var values = obj as IEnumerable;
            if (values == null || obj is string || obj is IDictionary) yield break;
            foreach (var value in values) yield return value;
        }
    }

    public sealed class Quest
    {
        public string Id, Name, Task, ApplicationId;
        public double Target, Done;
        public bool Completed, Enrolled;
        public DateTimeOffset Expires;
        public DateTimeOffset EnrolledAt;
        public bool IsPlayTime { get { return Task == "PLAY_ON_DESKTOP"; } }
        public bool Active { get { return IsPlayTime && Enrolled && !Completed && Expires > DateTimeOffset.UtcNow && Target > 0; } }
        public static readonly string[] TaskNames = { "PLAY_ON_DESKTOP" };
        public static List<Quest> Read(object payload)
        {
            var result = new List<Quest>();
            foreach (var raw in Json.Items(Json.At(payload, "quests") ?? payload))
            {
                var config = Json.At(raw, "config");
                var status = Json.At(raw, "user_status", "userStatus");
                var tasks = Json.At(Json.At(config, "task_config", "taskConfig", "task_config_v2", "taskConfigV2"), "tasks");
                var taskName = TaskNames.FirstOrDefault(x => Json.At(tasks, x) != null);
                if (taskName == null) taskName = "UNSUPPORTED";
                var task = Json.At(tasks, taskName);
                var app = Json.At(config, "application") ?? Json.Items(Json.At(task, "applications")).FirstOrDefault();
                DateTimeOffset expiry;
                if (!DateTimeOffset.TryParse(Json.Text(config, "expires_at", "expiresAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out expiry)) continue;
                var id = Json.Text(raw, "id");
                DateTimeOffset enrolledAt;
                DateTimeOffset.TryParse(Json.Text(status, "enrolled_at", "enrolledAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out enrolledAt);
                if (!IsId(id)) continue;
                result.Add(new Quest {
                    Id = id,
                    Name = Json.Text(Json.At(config, "messages"), "quest_name", "questName"),
                    Task = taskName, ApplicationId = Json.Text(app, "id"),
                    Target = Json.Number(task, "target"),
                    Done = Json.Number(Json.At(Json.At(status, "progress"), taskName), "value"),
                    Completed = !string.IsNullOrEmpty(Json.Text(status, "completed_at", "completedAt")),
                    Enrolled = !string.IsNullOrEmpty(Json.Text(status, "enrolled_at", "enrolledAt")),
                    EnrolledAt = enrolledAt,
                    Expires = expiry
                });
                if (string.IsNullOrEmpty(result.Last().Name)) result.Last().Name = Json.Text(config, "name");
                if (string.IsNullOrEmpty(result.Last().Name)) result.Last().Name = id;
            }
            return result;
        }
        public static bool IsId(string id) { return !string.IsNullOrEmpty(id) && id.Length <= 24 && id.All(c => c >= '0' && c <= '9'); }
    }

    public sealed class ApiFailure : Exception
    {
        public readonly int Status;
        public readonly double RetryAfter;
        public readonly string Stage;
        public ApiFailure(int status, double retryAfter, string stage = null) : base(status == 0 ? "Cannot connect to Discord. Check your connection and Phoenix." : "Discord returned HTTP " + status + ".") { Status = status; RetryAfter = retryAfter; Stage = stage; }
    }
    public interface IQuestApi { Task<object> Call(string method, string path, object body, CancellationToken token); }
    public interface IGameWindow : IDisposable { bool IsRunning { get; } }

    public sealed class QuestRunner
    {
        readonly IQuestApi api;
        readonly Func<int, CancellationToken, Task> delay;
        readonly Action<string> log;
        readonly Func<Quest, object, IGameWindow> startGame;
        readonly IGameCatalog catalog;
        public QuestRunner(IQuestApi api, Action<string> log, Func<Quest, object, IGameWindow> startGame, Func<int, CancellationToken, Task> delay = null, IGameCatalog catalog = null)
        {
            this.api = api; this.log = log; this.startGame = startGame; this.delay = delay ?? ((ms, ct) => Task.Delay(ms, ct));
            this.catalog = catalog;
        }
        async Task<object> Request(string method, string path, object body, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                int wait;
                try { return await api.Call(method, path, body, token); }
                catch (ApiFailure ex)
                {
                    if (attempt >= 3 || (ex.Status != 429 && ex.Status < 500)) throw;
                    if (ex.RetryAfter > 300) throw new InvalidOperationException("Rate limited. Retry in " + Math.Ceiling(ex.RetryAfter) + " seconds.");
                    wait = ex.Status == 429 ? (int)Math.Ceiling(Math.Max(1, ex.RetryAfter) * 1000) + 250 : 2000 * (attempt + 1);
                    log("Discord rate limit: waiting " + (int)Math.Ceiling(wait / 1000.0) + " seconds.");
                }
                await delay(wait, token);
            }
        }
        public async Task<List<Quest>> List(CancellationToken token) { return Quest.Read(await Request("GET", "/quests/@me", null, token)); }
        public async Task<string> Account(CancellationToken token)
        {
            var user = await Request("GET", "/users/@me", null, token);
            var id = Json.Text(user, "id");
            if (!Quest.IsId(id)) throw new InvalidOperationException("Open Phoenix and sign in there.");
            return id;
        }
        async Task VerifyAccount(string expected, CancellationToken token)
        {
            if (await Account(token) != expected) throw new InvalidOperationException("Phoenix account changed. Waiting for the new account.");
        }
        async Task<Quest> Fresh(Quest q, CancellationToken token)
        {
            var fresh = (await List(token)).Find(x => x.Id == q.Id);
            if (fresh == null) throw new InvalidOperationException("Quest is no longer listed by Discord.");
            if (!fresh.Completed && !fresh.Active) throw new InvalidOperationException("Quest expired or is no longer accepted.");
            return fresh;
        }
        public async Task Run(Quest selected, string accountId, CancellationToken token)
        {
            if (!selected.IsPlayTime) throw new InvalidOperationException("Only desktop play-time quests are supported.");
            await VerifyAccount(accountId, token);
            var q = await Fresh(selected, token);
            if (q.Completed) { log("This quest is already completed."); return; }
            log(q.Name + " — " + q.Task);
            await NativeGame(q, accountId, token);
            log("Completion confirmed by Discord. Claim your reward in Phoenix.");
        }
        async Task NativeGame(Quest q, string accountId, CancellationToken token)
        {
            if (!Quest.IsId(q.ApplicationId)) throw new InvalidOperationException("Quest has no game application ID.");
            if (catalog == null) throw new InvalidOperationException("Detectable-games catalog is not configured.");
            log("Loading game details from Discord's catalog...");
            var app = await catalog.Get(q.ApplicationId, token);
            log("Starting " + GameFiles.ExecutableRelativePath(app) + ".");
            using (var game = startGame(q, app))
            {
                log("Background game started. Waiting for Phoenix to count time.");
                double previous = q.Done;
                int stalled = 0;
                while (true)
                {
                    await delay(20000, token);
                    if (!game.IsRunning) throw new InvalidOperationException("Game process closed. Exit and restart the helper.");
                    await VerifyAccount(accountId, token);
                    var fresh = await Fresh(q, token);
                    log((fresh.Done > q.Done ? "Discord play time: " : "Waiting for game detection: ") + Math.Floor(fresh.Done) + " / " + q.Target + " seconds.");
                    if (fresh.Completed) return;
                    stalled = fresh.Done > previous ? 0 : stalled + 1;
                    previous = fresh.Done;
                    if (stalled >= 9) throw new InvalidOperationException("No progress for 3 minutes. Launch the actual game.");
                }
            }
        }
    }

    public static class GameFiles
    {
        public static string ExecutableName(object app)
        {
            return Path.GetFileName(ExecutableRelativePath(app));
        }
        public static string ExecutableRelativePath(object app)
        {
            foreach (var exe in Json.Items(Json.At(app, "executables")).OrderBy(e => Json.At(e, "is_launcher") is bool && (bool)Json.At(e, "is_launcher") ? 1 : 0))
            {
                if (Json.Text(exe, "os") != "win32") continue;
                string path = Json.Text(exe, "name").Replace('\\', '/');
                if (path.StartsWith(">", StringComparison.Ordinal)) path = path.Substring(1);
                var parts = path.Split('/');
                string name = parts.Last();
                if (path.Length > 400 || !parts.All(SafePart) || name.Length < 5 || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                string stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
                if (new[] { "DISCORD", "DISCORDPTB", "DISCORDCANARY", "CMD", "POWERSHELL", "EXPLORER" }.Contains(stem)) continue;
                return Path.Combine(parts);
            }
            throw new InvalidOperationException("No compatible Windows EXE found. Launch the actual game.");
        }
        static bool SafePart(string part)
        {
            if (string.IsNullOrEmpty(part) || part == "." || part == ".." || part.Length > 120 || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.TrimEnd(' ', '.') != part) return false;
            string stem = part.Split('.')[0].ToUpperInvariant();
            return !new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem) && !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] >= '0' && stem[3] <= '9');
        }
    }
}
