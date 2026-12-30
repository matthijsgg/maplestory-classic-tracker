using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MapleTracker.Aggregate;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;

return await Cli.MainAsync(args);

namespace MapleTracker.Aggregate
{
    public static class Cli
    {
        private const string Usage = """
            MapleTracker.Aggregate: dummy data and the daily totals for shared data (docs/shared-data/CONTRACT.md).

              dummy --out <dir> [--installs 80] [--days 30] [--seed 1] [--end-day yyyy-mm-dd] [--maps 25] [--raw-maps 0.15]
                    [--game-data <cache root>] [--version <build>] [--offline] [--max-requests 50]
              seed  --to <url> --file <contributions.ndjson> [--allow-remote]
              run   --out <dir> (--from <url> [--page 5000] | --from-file <export.ndjson> | --from-contributions <file>)
                    [--private <dir>] [--img <dir>] [--no-icons] [--game-data <cache root>] [--offline] [--max-requests 1000]
                    [--profile standard|small] [--min-players 3] [--min-days 2] [--thin-players 5] [--new-install-days 2]
                    [--outliers on|off] [--cap on|off]
              review [--held <held.json>] [--from <url>] [--release <install> | --hold <install> | --ban <install>]

            The admin token for --from and review comes from the environment variable SHARED_DATA_ADMIN_TOKEN
            (run also takes --token <t>, for a local Worker's dev-admin-token; review never does).
            """;

        /// <summary>Where the admin token is read from, so it never has to be on a command line (shell history, process lists, CI logs).</summary>
        public const string TokenVariable = "SHARED_DATA_ADMIN_TOKEN";

        public static async Task<int> MainAsync(string[] args)
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            if (args.Length == 0 || args[0] is "-h" or "--help")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 1 : 0;
            }
            var o = Options.Parse(args.Skip(1));
            try
            {
                return args[0] switch
                {
                    "dummy" => await DummyAsync(o),
                    "seed" => await SeedAsync(o),
                    "run" => await RunAsync(o),
                    "review" => await Review.RunAsync(o, Console.Out, Environment.GetEnvironmentVariable(TokenVariable), null),
                    _ => Fail($"Unknown command '{args[0]}'.\n{Usage}"),
                };
            }
            catch (ArgumentException ex)
            {
                return Fail(ex.Message);
            }
        }

        private static int Fail(string message)
        {
            Console.Error.WriteLine(message);
            return 2;
        }

        // ── dummy ──

        private static async Task<int> DummyAsync(Options o)
        {
            var watch = Stopwatch.StartNew();
            var outDir = o.Required("out");
            var cacheRoot = o.Get("game-data") ?? GameDataClient.DefaultCacheRoot;
            var version = o.Get("version") ?? GameIndex.NewestCached(cacheRoot) ?? throw new ArgumentException($"No game data build in {cacheRoot}.");
            using var http = new GatedHttpClient();
            var game = await GameIndex.LoadAsync(cacheRoot, version, fetch: !o.Has("offline"), o.Int("max-requests", 50), http, Console.Error);
            if (game is null) return 1;
            var options = new DummyOptions
            {
                Installs = o.Int("installs", 80), Days = o.Int("days", 30), Seed = o.Int("seed", 1), MaxMaps = o.Int("maps", 25),
                EndDay = o.Get("end-day") is { } d ? Days.Parse(d) : DateOnly.FromDateTime(DateTime.UtcNow),
            };
            var result = new DummyGenerator(game, options, Console.Out).Generate();
            // A share of maps as other clients may write them ("Street: Name"), which the aggregator still takes.
            var rawShare = double.Parse(o.Get("raw-maps") ?? RawMapNames.DefaultShare.ToString(System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.CultureInfo.InvariantCulture);
            var contributions = RawMapNames.Apply(result.Contributions, game, rawShare, options.Seed);
            Directory.CreateDirectory(outDir);
            await File.WriteAllLinesAsync(Path.Combine(outDir, "contributions.ndjson"), contributions);
            await File.WriteAllTextAsync(Path.Combine(outDir, "truth.json"),
                result.Truth.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Json.Options.Encoder }));
            Console.WriteLine($"Wrote {result.Contributions.Count} uploads to {outDir} (game data {version}, {game.Fetched} requests to maplestory.io) in {watch.Elapsed.TotalSeconds:0.0} s.");
            return 0;
        }

        // ── seed ──

        private static async Task<int> SeedAsync(Options o)
        {
            var to = new Uri(o.Required("to"));
            var file = o.Required("file");
            if (!IsLocal(to) && !o.Has("allow-remote"))
                return Fail($"Refusing to post to {to.Host}: only localhost or 127.0.0.1 unless --allow-remote is given.");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var endpoint = new Uri(to, "/api/v1/contributions");
            int accepted = 0, duplicates = 0, rejected = 0, refused = 0, posted = 0;
            var statuses = new Dictionary<int, int>();
            foreach (var line in File.ReadLines(file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var (body, secret) = SplitSecret(line);
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = Gzip(body) };
                request.Headers.TryAddWithoutValidation("X-Install-Secret", secret);
                // Read only by a Worker with DEV_SEED set (local): the upload "arrives" on its newest record day, as the
                // dummy player uploads right after the session, so installs get their real number of upload days.
                if (ReceivedDay(body) is { } day) request.Headers.TryAddWithoutValidation("X-Dev-Received-Day", day);
                using var response = await http.SendAsync(request);
                posted++;
                var status = (int)response.StatusCode;
                statuses[status] = statuses.GetValueOrDefault(status) + 1;
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    accepted += doc.RootElement.TryGetProperty("accepted", out var a) ? a.GetInt32() : 0;
                    duplicates += doc.RootElement.TryGetProperty("duplicates", out var d) ? d.GetInt32() : 0;
                    rejected += doc.RootElement.TryGetProperty("rejected", out var r) && r.ValueKind == JsonValueKind.Array ? r.GetArrayLength() : 0;
                }
                else refused++;
            }
            Console.WriteLine($"Posted {posted} uploads to {endpoint}: records accepted {accepted}, duplicates {duplicates}, rejected {rejected}; " +
                              $"uploads refused {refused} ({string.Join(", ", statuses.OrderBy(s => s.Key).Select(s => $"{s.Key}: {s.Value}"))}).");
            return 0;
        }

        /// <summary>The newest valid record day in an upload body (what <see cref="Ingest"/> takes as the server's day); null without one.</summary>
        public static string? ReceivedDay(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return new[] { "stretches", "maps" }
                    .SelectMany(k => doc.RootElement.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [])
                    .Select(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("day", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null)
                    .Where(d => Days.TryParse(d, out _)).Max(StringComparer.Ordinal);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static bool IsLocal(Uri uri) => uri.IsLoopback && uri.Host is "localhost" or "127.0.0.1" or "[::1]";

        /// <summary>The upload body without <c>_secret</c>, and the secret for the header.</summary>
        public static (string Body, string Secret) SplitSecret(string line)
        {
            using var doc = JsonDocument.Parse(line);
            var secret = doc.RootElement.TryGetProperty("_secret", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "";
            return (Ingest.WithoutSecret(doc.RootElement), secret);
        }

        private static ByteArrayContent Gzip(string body)
        {
            using var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                gz.Write(Encoding.UTF8.GetBytes(body));
            var content = new ByteArrayContent(ms.ToArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            content.Headers.ContentEncoding.Add("gzip");
            return content;
        }

        // ── run ──

        private static async Task<int> RunAsync(Options o)
        {
            var watch = Stopwatch.StartNew();
            var outDir = Path.GetFullPath(o.Required("out"));
            List<ExportLine> lines;
            if (o.Get("from-contributions") is { } contributions)
            {
                var ingest = Ingest.FromContributions(File.ReadLines(contributions));
                Console.WriteLine($"Server rules on {ingest.Uploads} uploads: {ingest.Accepted} records stored, {ingest.Duplicates} duplicates, " +
                                  $"{ingest.Rejected.Count} records refused ({string.Join("; ", ingest.Rejected.GroupBy(r => r.Reason).Select(g => $"{g.Key}: {g.Count()}"))}), " +
                                  $"{ingest.RefusedUploads.Count} uploads refused ({string.Join("; ", ingest.RefusedUploads.GroupBy(r => $"{r.Status} {r.Error}").Select(g => $"{g.Key}: {g.Count()}"))}).");
                lines = ingest.Lines.ToList();
            }
            else if (o.Get("from-file") is { } file)
            {
                lines = ReadExport(File.ReadLines(file)).ToList();
            }
            else if (o.Get("from") is { } url)
            {
                lines = await DownloadExportAsync(new Uri(url), Token(o, Environment.GetEnvironmentVariable(TokenVariable)), o.Int("page", 5000));
            }
            else
            {
                return Fail("run needs --from-contributions, --from-file or --from.");
            }
            if (lines.Count == 0)
            {
                // A new pool before its first upload: not an error. Nothing is written, and the website says
                // "Nobody has shared anything yet" (no meta.json).
                if (o.Has("from"))
                {
                    Console.WriteLine("No records on the server yet: nothing written.");
                    return 0;
                }
                return Fail("No records.");
            }

            var cacheRoot = o.Get("game-data") ?? GameDataClient.DefaultCacheRoot;
            var build = lines.Select(l => l.GameData).Distinct().MaxBy(v => new Version(v.Contains('.') ? v : v + ".0"))!;
            using var http = new GatedHttpClient();
            var fetch = !o.Has("offline");
            var game = await GameIndex.LoadAsync(cacheRoot, build, fetch, o.Int("max-requests", 1000), http, Console.Error);
            if (game is null) return 1;
            var rules = Rules(o) with { GeneratedAt = DateTimeOffset.UtcNow };
            Console.WriteLine($"Rules: {Describe(rules)}.");
            var output = new Aggregator(game, rules).Run(lines);

            var privateDir = o.Get("private") ?? DefaultPrivate(outDir);
            Write(outDir, output, privateDir);
            var size = output.Files.Keys.Sum(k => new FileInfo(Path.Combine(outDir, k)).Length);
            var largest = output.Files.Keys.MaxBy(k => new FileInfo(Path.Combine(outDir, k)).Length)!;
            Console.WriteLine($"Wrote {output.Files.Count} files ({size / 1024.0:0.0} KB; largest {largest}, " +
                              $"{new FileInfo(Path.Combine(outDir, largest)).Length / 1024.0:0.0} KB) to {outDir}; held {output.Held.Count} install(s), " +
                              $"see {Path.Combine(privateDir, "held.json")}.");

            if (!o.Has("no-icons"))
            {
                var imgDir = o.Get("img") ?? Path.Combine(DefaultBeside(outDir), "img");
                var (written, missing) = await IconsAsync(game, output, imgDir);
                Console.WriteLine($"Icons: {written} new in {imgDir}, {missing} not to be had.");
            }
            Console.WriteLine($"Done in {watch.Elapsed.TotalSeconds:0.0} s ({game.Client.RequestsSent} requests to maplestory.io).");
            return 0;
        }

        /// <summary>The admin token: <c>--token</c> when given (local dev), else the environment variable.</summary>
        public static string Token(Options o, string? fromEnvironment) =>
            o.Get("token") is { Length: > 0 } t ? t
            : !string.IsNullOrWhiteSpace(fromEnvironment) ? fromEnvironment.Trim()
            : throw new ArgumentException($"No admin token: set the environment variable {TokenVariable} (or --token for a local Worker).");

        /// <summary>The rules of a run: <c>--profile</c> (standard by default), then single values on top (CONTRACT §4.9).</summary>
        public static AggregateOptions Rules(Options o)
        {
            var profile = (o.Get("profile") ?? AggregateOptions.StandardProfile).Trim().ToLowerInvariant();
            var rules = profile switch
            {
                AggregateOptions.StandardProfile => AggregateOptions.Standard,
                AggregateOptions.SmallProfile => AggregateOptions.Small,
                _ => throw new ArgumentException($"--profile must be {AggregateOptions.StandardProfile} or {AggregateOptions.SmallProfile}."),
            };
            var custom = rules with
            {
                MinPlayers = Positive(o, "min-players", rules.MinPlayers),
                MinDays = Positive(o, "min-days", rules.MinDays),
                ThinPlayers = Positive(o, "thin-players", rules.ThinPlayers),
                NewInstallDays = Positive(o, "new-install-days", rules.NewInstallDays),
                HoldOutliers = OnOff(o, "outliers", rules.HoldOutliers),
                Cap = OnOff(o, "cap", rules.Cap),
            };
            return custom == rules ? rules : custom with { Profile = AggregateOptions.CustomProfile };
        }

        private static int Positive(Options o, string name, int fallback)
        {
            var n = o.Int(name, fallback);
            return n >= 1 ? n : throw new ArgumentException($"--{name} must be 1 or more.");
        }

        private static bool OnOff(Options o, string name, bool fallback) => o.Get(name)?.Trim().ToLowerInvariant() switch
        {
            null => o.Has(name) ? throw new ArgumentException($"--{name} needs on or off.") : fallback,
            "on" => true,
            "off" => false,
            _ => throw new ArgumentException($"--{name} needs on or off."),
        };

        public static string Describe(AggregateOptions r) =>
            $"{r.Profile}: numbers need {r.MinPlayers} player(s) on {r.MinDays} day(s), thin below {r.ThinPlayers}, " +
            $"installs count from upload day {r.NewInstallDays}, outliers {(r.HoldOutliers ? "held" : "listed only")}, " +
            (r.Cap ? $"one install at most {r.MaxShare:0%} of a cell" : "no cap per install");

        /// <summary>
        /// Where the private lists and the icons go by default: beside the public data folder. For ".../data/v1" that is
        /// "..." (so the icons are /img/... on the site); otherwise the output folder's parent.
        /// </summary>
        public static string DefaultBeside(string outDir)
        {
            var full = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(full)!;
            return Path.GetFileName(parent) == "data" ? Path.GetDirectoryName(parent)! : parent;
        }

        /// <summary>
        /// Where held.json and report.json go by default: beside the data folder, but never in a website's <c>public</c>
        /// folder (everything there is served): for "web/public/data/v1" that is "web/aggregate-private".
        /// </summary>
        public static string DefaultPrivate(string outDir)
        {
            var beside = DefaultBeside(outDir);
            return string.Equals(Path.GetFileName(beside), "public", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(Path.GetDirectoryName(beside)!, "aggregate-private")
                : beside;
        }

        /// <summary>The website's hand-made fixture leaves this file in the folders it fills (web/scripts/make-fixture.mjs).</summary>
        public const string FixtureMarker = ".fixture";

        public static void Write(string outDir, AggregateOutput output, string privateDir)
        {
            // The website's fixture is replaced whole; old files of keys that are gone must not linger.
            if (File.Exists(Path.Combine(outDir, FixtureMarker))) Directory.Delete(outDir, recursive: true);
            foreach (var sub in new[] { "maps", "monsters", "items" })
            {
                var dir = Path.Combine(outDir, sub);
                if (Directory.Exists(dir))
                    foreach (var f in Directory.EnumerateFiles(dir, "*.json")) File.Delete(f);
            }
            foreach (var (path, value) in output.Files)
            {
                var file = Path.Combine(outDir, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, JsonSerializer.Serialize(value, Json.Options));
            }
            Directory.CreateDirectory(privateDir);
            var indented = new JsonSerializerOptions(Json.Options) { WriteIndented = true };
            File.WriteAllText(Path.Combine(privateDir, "held.json"), JsonSerializer.Serialize(new
            {
                generatedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), gameData = output.GameData,
                held = output.Held.Select(h => new { install = h.Install, reasons = h.Reasons, leftOut = h.LeftOut }),
            }, indented));
            File.WriteAllText(Path.Combine(privateDir, "report.json"), JsonSerializer.Serialize(output.Report, indented));
        }

        /// <summary>
        /// Each monster's and item's icon, once: written to {img}/mob/{id}.png and {img}/item/{id}.png unless already there.
        /// An item's comes with its details (already fetched for its NPC price); a monster's from /mob/{id}/icon.
        /// </summary>
        private static async Task<(int Written, int Missing)> IconsAsync(GameIndex game, AggregateOutput output, string imgDir)
        {
            int written = 0, missing = 0;
            // The fixture's placeholder discs would stand in for the real icons (which are only fetched when missing).
            if (File.Exists(Path.Combine(imgDir, FixtureMarker))) Directory.Delete(imgDir, recursive: true);
            foreach (var (kind, ids) in new[] { ("mob", output.MobIds), ("item", output.ItemIds) })
            {
                Directory.CreateDirectory(Path.Combine(imgDir, kind));
                foreach (var id in ids.Order())
                {
                    var file = Path.Combine(imgDir, kind, $"{id}.png");
                    if (File.Exists(file)) continue;
                    var png = kind == "item" && game.ItemDetail(id)?.Icon is { Length: > 0 } fromDetail ? fromDetail
                        : game.Fetch || kind == "mob" ? await game.Client.GetIconAsync(game.Version, kind, id) : null;
                    if (png is not null)
                    {
                        await File.WriteAllBytesAsync(file, png);
                        written++;
                    }
                    else missing++;
                }
            }
            return (written, missing);
        }

        public static IEnumerable<ExportLine> ReadExport(IEnumerable<string> lines)
        {
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("next", out _)) continue; // the paging line
                yield return Json.Read<ExportLine>(doc.RootElement);
            }
        }

        private static async Task<List<ExportLine>> DownloadExportAsync(Uri from, string token, int page)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var result = new List<ExportLine>();
            long after = 0;
            var pages = 0;
            while (true)
            {
                pages++;
                var text = await http.GetStringAsync(new Uri(from, $"/api/v1/admin/export?after={after}&limit={page}"));
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                result.AddRange(ReadExport(lines));
                using var last = JsonDocument.Parse(lines[^1]);
                if (!last.RootElement.TryGetProperty("next", out var next)) throw new InvalidDataException("The export's last line has no 'next'.");
                after = next.GetInt64();
                if (!last.RootElement.TryGetProperty("more", out var more) || !more.GetBoolean()) break;
            }
            Console.WriteLine($"Exported {result.Count} records from {from} in {pages} page(s).");
            return result;
        }
    }

    /// <summary>"--name value" and "--flag" arguments.</summary>
    public sealed class Options
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

        public static Options Parse(IEnumerable<string> args)
        {
            var o = new Options();
            var list = args.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                if (!list[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unexpected argument '{list[i]}'.");
                var name = list[i][2..];
                var value = i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal) ? list[++i] : null;
                o._values[name] = value;
            }
            return o;
        }

        public bool Has(string name) => _values.ContainsKey(name);
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public string Required(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");

        public int Int(string name, int fallback) =>
            Get(name) is { } v ? int.TryParse(v, out var n) ? n : throw new ArgumentException($"--{name} needs a number.") : fallback;
    }
}
