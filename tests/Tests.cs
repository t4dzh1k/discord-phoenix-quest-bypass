using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PhoenixQuest
{
    internal static class Tests
    {
        static int passed;
        const string Account = "333333333333333333";
        static void Assert(bool value, string message) { if (!value) throw new Exception(message); passed++; }
        static async Task Throws<T>(Func<Task> run, string message) where T : Exception
        {
            try { await run(); } catch (T) { passed++; return; }
            throw new Exception(message);
        }
        static object Snapshot(string task = "PLAY_ON_DESKTOP", double done = 0, bool completed = false)
        {
            return Json.Parse("{\"quests\":[{\"id\":\"111111111111111111\",\"config\":{\"expires_at\":\"2099-12-31T00:00:00Z\",\"messages\":{\"quest_name\":\"Test Quest\"},\"task_config_v2\":{\"tasks\":{\"" + task + "\":{\"target\":900,\"applications\":[{\"id\":\"222222222222222222\"}]}}}},\"user_status\":{\"enrolled_at\":\"2026-01-01T00:00:00Z\",\"completed_at\":" + (completed ? "\"2026-12-01T00:00:00Z\"" : "null") + ",\"progress\":{\"" + task + "\":{\"value\":" + done + "}}}}]}");
        }
        sealed class FakeApi : IQuestApi
        {
            public string User = Account;
            public int Fail429, Fail503, Polls;
            public bool Progress, Complete;
            public readonly List<string> Calls = new List<string>();
            public Task<object> Call(string method, string path, object body, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Calls.Add(method + " " + path);
                if (Fail429-- > 0) throw new ApiFailure(429, 2);
                if (Fail503-- > 0) throw new ApiFailure(503, 0);
                if (method != "GET") throw new Exception("Any POST is a regression");
                if (path == "/users/@me") return Task.FromResult(Json.Parse(Json.Write(new { id = User })));
                if (path == "/quests/@me")
                {
                    Polls++;
                    double done = Progress && Polls > 1 ? 900 : 0;
                    return Task.FromResult(Snapshot(done: done, completed: Progress && Complete && Polls > 1));
                }
                // /applications/public deliberately unavailable: its live response has no EXEs.
                throw new Exception("Unexpected API endpoint: " + path);
            }
        }
        sealed class FakeCatalog : IGameCatalog
        {
            public int Calls;
            public Task<object> Get(string id, CancellationToken token)
            {
                Calls++;
                Assert(id == "222222222222222222", "catalog received wrong application id");
                return Task.FromResult(Json.Parse("{\"name\":\"Game\",\"executables\":[{\"os\":\"win32\",\"name\":\"bin/Game.exe\"}]}"));
            }
        }
        sealed class FakeGame : IGameWindow
        {
            public bool Disposed, Running = true;
            public bool IsRunning { get { return Running; } }
            public void Dispose() { Disposed = true; }
        }
        sealed class MemoryRecovery : IPrivacyRecovery
        {
            public bool Pending { get; private set; }
            public void Save() { Pending = true; }
            public void Clear() { Pending = false; }
        }
        sealed class FakeActivity : IActivitySettings
        {
            public bool Sharing = true, RejectHide, FailRestore;
            public int Writes;
            public Action OnHidden;
            public Task<ActivitySettings> ReadActivity(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new ActivitySettings(ActivityBytes(Sharing)));
            }
            public Task<bool> WriteActivity(ActivitySettings snapshot, bool sharing, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!sharing && RejectHide) return Task.FromResult(false);
                if (sharing && FailRestore) throw new System.IO.IOException("Offline during restoration");
                Sharing = sharing; Writes++;
                if (!sharing && OnHidden != null) OnHidden();
                return Task.FromResult(true);
            }
        }
        static byte[] ActivityBytes(bool sharing)
        {
            var status = PrivacyProto.Message(1, PrivacyProto.Message(1, System.Text.Encoding.UTF8.GetBytes("online")))
                .Concat(PrivacyProto.Message(2, PrivacyProto.Message(1, System.Text.Encoding.UTF8.GetBytes("keep custom status"))))
                .Concat(new byte[] { 33, 1, 2, 3, 4, 5, 6, 7, 8 })
                .Concat(PrivacyProto.Message(3, new byte[] { 8, (byte)(sharing ? 1 : 0) })).ToArray();
            return PrivacyProto.Message(1, new byte[] { 24, 42 }).Concat(PrivacyProto.Message(11, status)).Concat(PrivacyProto.Message(27, new byte[] { 8, 1 })).ToArray();
        }
        static int Main()
        {
            try { Check().GetAwaiter().GetResult(); Console.WriteLine("PASS: " + passed + " assertions"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("FAIL: " + ex.Message); return 1; }
        }
        static async Task Check()
        {
            var quest = Quest.Read(Snapshot(done: 10)).Single();
            Assert(quest.Active && quest.IsPlayTime && quest.Done == 10 && quest.ApplicationId == "222222222222222222", "snake case parsing and task-level application");
            var camel = Json.Write(Snapshot()).Replace("user_status", "userStatus").Replace("task_config_v2", "taskConfigV2").Replace("expires_at", "expiresAt").Replace("enrolled_at", "enrolledAt");
            Assert(Quest.Read(Json.Parse(camel)).Single().Active, "camel case parsing");
            foreach (var task in new[] { "WATCH_VIDEO", "WATCH_VIDEO_ON_MOBILE", "PLAY_ACTIVITY", "STREAM_ON_DESKTOP", "PLAY_ON_XBOX", "ACHIEVEMENT_IN_GAME" })
                Assert(!Quest.Read(Snapshot(task)).Single().Active, "non-play quest selected: " + task);
            Assert(!Quest.Read(Snapshot(completed: true)).Single().Active, "completed quest selected");
            Assert(!Quest.Read(Json.Parse(Json.Write(Snapshot()).Replace("2099-12-31", "2000-12-31"))).Single().Active, "expired quest selected");
            Assert(!Quest.Read(Json.Parse(Json.Write(Snapshot()).Replace("\"2026-01-01T00:00:00Z\"", "null"))).Single().Active, "unaccepted quest selected");
            Assert(QuestEndpoints.Allowed("GET", "/users/@me") && QuestEndpoints.Allowed("GET", "/quests/@me"), "required read endpoints denied");
            foreach (var path in new[] { "/quests/123/video-progress", "/quests/123/heartbeat", "/channels/123/messages" }) Assert(!QuestEndpoints.Allowed("POST", path), "write endpoint allowed");
            Assert(!QuestEndpoints.Allowed("GET", "/users/@me/channels") && !QuestEndpoints.Allowed("GET", "https://example.test/"), "unrelated read endpoint allowed");
            Assert(GameFiles.ExecutableRelativePath(Json.Parse("{\"executables\":[{\"name\":\"launcher.exe\",\"os\":\"win32\",\"is_launcher\":true},{\"name\":\">bin/game.exe\",\"os\":\"win32\"}]}")) == System.IO.Path.Combine("bin", "game.exe"), "launcher chosen instead of actual game");
            foreach (var bad in new[] { "../game.exe", "C:/game.exe", "/game.exe", "bin/../game.exe", "CON.txt/game.exe", "game.exe:bad.exe", "cmd.exe" })
                await Throws<InvalidOperationException>(() => { GameFiles.ExecutableRelativePath(Json.Parse(Json.Write(new { executables = new[] { new { os = "win32", name = bad } } }))); return Task.FromResult(0); }, "unsafe path accepted");
            var watcher = new QuestWatcher();
            Assert(watcher.Take(Account, new List<Quest> { quest }) == quest, "already accepted play quest must start immediately");
            Assert(watcher.Take(Account, new List<Quest> { quest }) == null, "duplicate execution");
            watcher.Retry(quest);
            Assert(watcher.Take(Account, new List<Quest> { quest }) == quest, "resume failed");
            watcher.IncludeAccepted();
            Assert(watcher.Take(Account, new List<Quest> { Quest.Read(Snapshot("WATCH_VIDEO")).Single() }) == null, "watcher selected video");
            var nearest = Quest.Read(Snapshot(done: 850)).Single(); nearest.Id = "555555555555555555";
            Assert(watcher.Take(Account, new List<Quest> { quest, nearest }) == nearest, "nearest-to-completion quest not prioritized");
            Assert(watcher.Take("other-account", new List<Quest> { quest }) == quest, "account switch retained previous attempts");
            var waits = new List<int>();
            var logs = new List<string>();
            Func<int, CancellationToken, Task> delay = (ms, ct) => { ct.ThrowIfCancellationRequested(); waits.Add(ms); return Task.FromResult(0); };
            var api = new FakeApi { Progress = true, Complete = true };
            var game = new FakeGame(); var catalog = new FakeCatalog();
            var runner = new QuestRunner(api, logs.Add, (q, app) => game, delay, catalog);
            await runner.Run(quest, Account, CancellationToken.None);
            Assert(game.Disposed && catalog.Calls == 1, "catalog regression or missing process cleanup");
            Assert(api.Calls.All(c => c.StartsWith("GET ")) && logs.Last().StartsWith("Completion confirmed"), "success was not server-confirmed");
            api = new FakeApi(); game = new FakeGame(); logs.Clear();
            runner = new QuestRunner(api, logs.Add, (q, app) => game, delay, catalog);
            await Throws<InvalidOperationException>(() => runner.Run(quest, Account, CancellationToken.None), "stalled game never stopped");
            Assert(game.Disposed && api.Polls == 10 && !logs.Any(s => s.StartsWith("Completion confirmed")), "stall cleanup or false success");
            api = new FakeApi { Progress = true }; game = new FakeGame(); logs.Clear();
            runner = new QuestRunner(api, logs.Add, (q, app) => game, delay, catalog);
            await Throws<InvalidOperationException>(() => runner.Run(quest, Account, CancellationToken.None), "target alone must not count as completion");
            Assert(game.Disposed && !logs.Any(s => s.StartsWith("Completion confirmed")), "target without completed_at falsely reported as success");
            game = new FakeGame { Running = false }; api = new FakeApi();
            runner = new QuestRunner(api, logs.Add, (q, app) => game, delay, catalog);
            await Throws<InvalidOperationException>(() => runner.Run(quest, Account, CancellationToken.None), "exited game process ignored");
            Assert(game.Disposed && api.Polls == 1, "exited process cleanup");
            api = new FakeApi();
            runner = new QuestRunner(api, logs.Add, (q, app) => new FakeGame(), delay, catalog);
            await Throws<InvalidOperationException>(() => runner.Run(Quest.Read(Snapshot("WATCH_VIDEO")).Single(), Account, CancellationToken.None), "video executed");
            Assert(api.Calls.Count == 0, "unsupported quest accessed account API");
            await Throws<InvalidOperationException>(() => runner.Run(quest, "wrong-account", CancellationToken.None), "account mismatch ignored");
            api = new FakeApi { Fail429 = 1 }; waits.Clear();
            runner = new QuestRunner(api, logs.Add, (q, app) => new FakeGame(), delay, catalog);
            await runner.List(CancellationToken.None);
            Assert(waits.Single() == 2250, "Retry-After ignored");
            api = new FakeApi { Fail503 = 10 };
            runner = new QuestRunner(api, logs.Add, (q, app) => new FakeGame(), delay, catalog);
            await Throws<ApiFailure>(() => runner.List(CancellationToken.None), "server retries unbounded");
            using (var cancellation = new CancellationTokenSource())
            {
                api = new FakeApi(); game = new FakeGame();
                runner = new QuestRunner(api, logs.Add, (q, app) => game, (ms, ct) => { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult(0); }, catalog);
                await Throws<OperationCanceledException>(() => runner.Run(quest, Account, cancellation.Token), "cancellation ignored");
                Assert(game.Disposed, "cancelled game not closed");
            }
            Assert(Resources.Quote("a\"b\\") == "\"a\\\"b\\\\\"", "Windows argument quoting");
            await CheckPrivacy();
        }
        static async Task CheckPrivacy()
        {
            var original = new ActivitySettings(ActivityBytes(true));
            Assert(original.Sharing && original.Version == 42, "activity setting or data version parsed incorrectly");
            var patch = Json.Parse(Json.Write(original.Patch(false)));
            var patchBytes = Convert.FromBase64String(Json.Text(patch, "settings"));
            var fields = PrivacyProto.Fields(patchBytes);
            Assert(fields.Count == 1 && fields[0].Number == 11, "privacy patch changed an unrelated top-level field");
            var preserved = PrivacyProto.Fields(PrivacyProto.MessageData(PrivacyProto.Fields(ActivityBytes(true)), 11)).Where(f => f.Number != 3).SelectMany(f => f.Raw);
            var afterPatch = PrivacyProto.Fields(PrivacyProto.MessageData(fields, 11));
            Assert(afterPatch.Where(f => f.Number != 3).SelectMany(f => f.Raw).SequenceEqual(preserved), "custom status or unknown status fields were changed");
            Assert(!new ActivitySettings(patchBytes).Sharing && Json.Number(patch, "required_data_version") == 42, "privacy patch omitted false or version guard");
            Assert(new ActivitySettings(new byte[0]).Sharing, "unset sharing default must be true");
            Assert(!new ActivitySettings(PrivacyProto.Message(11, PrivacyProto.Message(3, new byte[0]))).Sharing, "empty BoolValue must be false");
            await Throws<FormatException>(() => { new ActivitySettings(new byte[] { 128 }); return Task.FromResult(0); }, "truncated settings accepted");
            var settings = new FakeActivity(); var journal = new MemoryRecovery(); var privacy = new ActivityPrivacy(settings, journal);
            bool ran = false;
            await privacy.RunHidden(() => { Assert(!settings.Sharing && journal.Pending, "game started before activity was hidden"); ran = true; return Task.FromResult(0); }, CancellationToken.None);
            Assert(ran && settings.Sharing && settings.Writes == 2 && !journal.Pending, "normal completion did not restore original sharing");
            settings = new FakeActivity { Sharing = false }; journal = new MemoryRecovery(); privacy = new ActivityPrivacy(settings, journal);
            await privacy.RunHidden(() => Task.FromResult(0), CancellationToken.None);
            Assert(!settings.Sharing && settings.Writes == 0 && !journal.Pending, "initially hidden activity was enabled");
            settings = new FakeActivity(); journal = new MemoryRecovery(); privacy = new ActivityPrivacy(settings, journal);
            await Throws<FormatException>(() => privacy.RunHidden(() => { throw new FormatException("Game failed"); }, CancellationToken.None), "work failure was swallowed");
            Assert(settings.Sharing && !journal.Pending, "work failure skipped sharing restoration");
            using (var cancellation = new CancellationTokenSource())
            {
                settings = new FakeActivity { OnHidden = () => cancellation.Cancel() }; journal = new MemoryRecovery(); privacy = new ActivityPrivacy(settings, journal); ran = false;
                await Throws<OperationCanceledException>(() => privacy.RunHidden(() => { ran = true; return Task.FromResult(0); }, cancellation.Token), "Stop during privacy change was ignored");
                Assert(!ran && settings.Sharing && settings.Writes == 2 && !journal.Pending, "Stop did not restore privacy before starting a game");
            }
            settings = new FakeActivity { RejectHide = true }; journal = new MemoryRecovery(); privacy = new ActivityPrivacy(settings, journal); ran = false;
            await Throws<InvalidOperationException>(() => privacy.RunHidden(() => { ran = true; return Task.FromResult(0); }, CancellationToken.None), "version conflict was ignored");
            Assert(!ran && settings.Sharing && !journal.Pending, "version conflict started a game or changed settings");
            settings = new FakeActivity(); journal = new MemoryRecovery(); privacy = new ActivityPrivacy(settings, journal);
            await Throws<InvalidOperationException>(() => privacy.RunHidden(() => { settings.FailRestore = true; return Task.FromResult(0); }, CancellationToken.None), "failed restoration was not reported");
            Assert(journal.Pending && !settings.Sharing, "failed restoration lost its recovery marker");
            settings.FailRestore = false;
            await privacy.Recover();
            Assert(settings.Sharing && !journal.Pending, "pending restoration could not recover");
        }
    }
}
