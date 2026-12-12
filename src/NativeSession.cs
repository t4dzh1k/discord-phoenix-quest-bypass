using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PhoenixQuest
{
    public sealed class SessionUnavailable : InvalidOperationException
    {
        public SessionUnavailable(string message) : base(message) { }
    }
    public sealed class NativeSession
    {
        public string Channel { get; private set; }
        public string SessionFile { get; private set; }
        public string UserId { get; private set; }
        public string Key { get { return Channel + ":" + UserId; } }
        public static NativeSession Find()
        {
            foreach (var channel in new[] { "discord", "discordptb", "discordcanary" })
            {
                string processName = channel == "discord" ? "Discord" : channel == "discordptb" ? "DiscordPTB" : "DiscordCanary";
                bool running = false;
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    using (process)
                    {
                        try { if (process.MainModule.FileName.IndexOf("phoenix", StringComparison.OrdinalIgnoreCase) >= 0) running = true; }
                        catch (System.ComponentModel.Win32Exception) { }
                        catch (InvalidOperationException) { }
                    }
                }
                if (!running) continue;
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), channel, "phoenix", "session.json");
                string id = ReadUserId(path);
                if (Quest.IsId(id)) return new NativeSession { Channel = channel, SessionFile = path, UserId = id };
            }
            throw new SessionUnavailable("Open Discord Phoenix and sign in there.");
        }
        static string ReadUserId(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return Json.Text(Json.Parse(reader.ReadToEnd()), "user_id", "userId");
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Credential
        {
            public uint Flags, Type;
            public string TargetName, Comment;
            public long LastWritten;
            public uint BlobSize;
            public IntPtr Blob;
            public uint Persist, AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias, UserName;
        }
        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
        [DllImport("advapi32.dll")]
        static extern void CredFree(IntPtr buffer);

        // Read one exact credential for the active Phoenix account. No enumeration,
        // other account access, browser profile scanning, or plaintext persistence.
        internal string ReadToken()
        {
            if (ReadUserId(SessionFile) != UserId) throw new SessionUnavailable("Phoenix account changed. Reconnecting.");
            foreach (var prefix in new[] { "", "multi:" })
            {
                string target = prefix + UserId + ":token.com.discord.libdiscord.storage.discord";
                IntPtr pointer;
                if (!CredRead(target, 1, 0, out pointer)) continue;
                byte[] blob = null;
                try
                {
                    var credential = (Credential)Marshal.PtrToStructure(pointer, typeof(Credential));
                    if (credential.BlobSize < 20 || credential.BlobSize > 2048) continue;
                    blob = new byte[credential.BlobSize];
                    Marshal.Copy(credential.Blob, blob, 0, blob.Length);
                    string token = (blob.Length > 1 && blob[1] == 0 ? Encoding.Unicode : Encoding.UTF8).GetString(blob).TrimEnd('\0');
                    if (token.Length >= 20 && token.Length <= 512 && token.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-')) return token;
                }
                finally { if (blob != null) Array.Clear(blob, 0, blob.Length); CredFree(pointer); }
            }
            throw new SessionUnavailable("Saved session unavailable. Restart Phoenix.");
        }
        public void VerifyCurrent()
        {
            var active = Find();
            if (active.Key != Key) throw new SessionUnavailable("Phoenix account changed. Reconnecting.");
        }
    }

    public sealed class NativeQuestApi : IQuestApi, IActivitySettings, IDisposable
    {
        readonly NativeSession session;
        readonly HttpClient client;
        public NativeQuestApi(NativeSession session)
        {
            this.session = session;
            // The inbox Framework compiler otherwise gives old TLS defaults.
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
        }
        public async Task<object> Call(string method, string path, object body, CancellationToken token)
        {
            if (!QuestEndpoints.Allowed(method, path)) throw new InvalidOperationException("Request blocked by the application.");
            return await Send(method, path, body, token);
        }
        public async Task<ActivitySettings> ReadActivity(CancellationToken token)
        {
            return ActivitySettings.FromResponse(await Send("GET", "/users/@me/settings-proto/1", null, token));
        }
        public async Task<bool> WriteActivity(ActivitySettings snapshot, bool sharing, CancellationToken token)
        {
            var response = await Send("PATCH", "/users/@me/settings-proto/1", snapshot.Patch(sharing), token);
            if (Json.At(response, "out_of_date") is bool && (bool)Json.At(response, "out_of_date")) return false;
            if (ActivitySettings.FromResponse(response).Sharing != sharing) throw new InvalidOperationException("Activity privacy update was not confirmed.");
            return true;
        }
        async Task<object> Send(string method, string path, object body, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            session.VerifyCurrent();
            using (var request = new HttpRequestMessage(new HttpMethod(method), new Uri("https://discord.com/api/v9" + path)))
            {
                request.Headers.TryAddWithoutValidation("Authorization", session.ReadToken());
                request.Headers.TryAddWithoutValidation("User-Agent", "Discord/2.0 PhoenixQuestHelper/2.0 Electron/28.2.10");
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (body != null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
                using (var response = await client.SendAsync(request, token))
                {
                    string text = await response.Content.ReadAsStringAsync();
                    object payload = null;
                    try { if (!string.IsNullOrWhiteSpace(text)) payload = Json.Parse(text); }
                    catch (ArgumentException) { }
                    if (!response.IsSuccessStatusCode) throw new ApiFailure((int)response.StatusCode, Json.Number(payload, "retry_after"));
                    if (payload == null && response.StatusCode != HttpStatusCode.NoContent) throw new InvalidOperationException("Unexpected response from Discord.");
                    return payload;
                }
            }
        }
        public void Dispose() { client.Dispose(); }
    }
}
