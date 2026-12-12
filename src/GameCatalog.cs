using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PhoenixQuest
{
    public interface IGameCatalog { Task<object> Get(string applicationId, CancellationToken token); }

    public sealed class GameCatalog : IGameCatalog, IDisposable
    {
        readonly HttpClient client;
        readonly string cacheFile;
        Dictionary<string, object> games;
        public GameCatalog()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
            cacheFile = Path.Combine(Resources.DataDirectory, "games-v1.json");
        }
        static Dictionary<string, object> Parse(string json)
        {
            var result = new Dictionary<string, object>();
            foreach (var game in Json.Items(Json.Parse(json)))
            {
                string id = Json.Text(game, "id");
                if (Quest.IsId(id)) result[id] = game;
            }
            if (result.Count == 0) throw new InvalidOperationException("Discord's detectable-games catalog is empty.");
            return result;
        }
        public async Task<object> Get(string applicationId, CancellationToken token)
        {
            if (!Quest.IsId(applicationId)) throw new InvalidOperationException("Invalid game application ID.");
            token.ThrowIfCancellationRequested();
            if (games == null)
            {
                if (File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < TimeSpan.FromHours(24))
                {
                    try { games = Parse(File.ReadAllText(cacheFile, Encoding.UTF8)); }
                    catch (IOException) { }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                }
                if (games == null)
                {
                    using (var response = await client.GetAsync("https://cdn.discordapp.com/detectables/games-v1.json", token))
                    {
                        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Game catalog unavailable: HTTP " + (int)response.StatusCode + ".");
                        string content = await response.Content.ReadAsStringAsync();
                        games = Parse(content);
                        try { Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)); File.WriteAllText(cacheFile, content, Encoding.UTF8); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
            object app;
            if (!games.TryGetValue(applicationId, out app)) throw new InvalidOperationException("Game not found in Discord's detectable-games catalog.");
            // Validate before creating directories or spawning any process.
            GameFiles.ExecutableRelativePath(app);
            return app;
        }
        public void Dispose() { client.Dispose(); }
    }
}
