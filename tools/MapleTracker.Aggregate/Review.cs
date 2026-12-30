using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MapleTracker.Aggregate;

/// <summary>
/// <c>review</c>: the installs held for review, in plain lines, and setting an install's status on the server
/// (<c>POST /api/v1/admin/installs/{id}/status</c>, CONTRACT §1). The admin token comes from the environment
/// (<see cref="Cli.TokenVariable"/>), never from the command line.
/// </summary>
public static class Review
{
    /// <summary>The held.json a local run writes (LOCAL-RUN.md step 3), used when neither --held nor --from is given.</summary>
    public static readonly string DefaultHeld = Path.Combine("web", "aggregate-private", "held.json");

    private static readonly Dictionary<string, string> Actions = new(StringComparer.Ordinal)
    {
        ["release"] = "ok", ["hold"] = "held", ["ban"] = "banned",
    };

    /// <param name="token">The admin token, from the environment; needed only with --from.</param>
    /// <param name="handler">Tests pass a fake; null sends real requests.</param>
    public static async Task<int> RunAsync(Options o, TextWriter output, string? token, HttpMessageHandler? handler)
    {
        if (o.Has("token"))
            throw new ArgumentException($"review takes no --token: set the environment variable {Cli.TokenVariable} (a command line ends up in the shell's history).");
        var actions = Actions.Where(a => o.Has(a.Key)).Select(a => (Flag: a.Key, Status: a.Value, Install: o.Get(a.Key))).ToList();
        if (actions.Count > 1) throw new ArgumentException("Give one of --release, --hold or --ban at a time.");
        foreach (var a in actions)
            if (a.Install is null || !IsInstall(a.Install)) throw new ArgumentException($"--{a.Flag} needs an install id (32 hex characters).");

        var from = o.Get("from") is { } f ? Base(f) : null;
        var heldPath = o.Get("held") ?? (from is null || File.Exists(DefaultHeld) ? DefaultHeld : null);
        if (actions.Count > 0 && from is null) throw new ArgumentException("--release, --hold and --ban need --from <url> (the Worker).");

        HeldFile? held = null;
        if (heldPath is not null)
        {
            if (File.Exists(heldPath)) held = ReadHeld(await File.ReadAllTextAsync(heldPath));
            else if (o.Has("held") || from is null) throw new ArgumentException($"No held list at {heldPath}. Run the aggregator first, or give --held <held.json>.");
        }
        if (held is not null) WriteHeld(output, held, heldPath!);

        if (from is null) return 0;
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException($"No admin token: set the environment variable {Cli.TokenVariable} first.");

        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(30);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

        if (actions.Count == 1)
        {
            var (flag, status, install) = actions[0];
            using var content = new StringContent(JsonSerializer.Serialize(new { status }), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(new Uri(from, $"/api/v1/admin/installs/{install}/status"), content);
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.OK)
            {
                output.WriteLine($"Could not {flag} {install}: {(int)response.StatusCode} {ErrorOf(text)}.");
                return 1;
            }
            output.WriteLine($"{install} is now {status}. {Meaning(status)}");
            return 0;
        }

        using (var response = await http.GetAsync(new Uri(from, "/api/v1/admin/installs")))
        {
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.OK)
            {
                output.WriteLine($"Could not list the installs at {from}: {(int)response.StatusCode} {ErrorOf(text)}.");
                return 1;
            }
            WriteServer(output, Json.Read<List<ServerInstall>>(text), held, from);
        }
        return 0;
    }

    /// <summary>A Worker's base address. The token goes along, so only HTTPS, or plain HTTP to this PC.</summary>
    internal static Uri Base(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new ArgumentException($"--from must be a URL such as https://<worker>.workers.dev (got '{url}').");
        if (uri.Scheme == "http" && !Cli.IsLocal(uri))
            throw new ArgumentException("--from must be https:// (the admin token goes with every request); plain http only for localhost.");
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
    }

    internal static bool IsInstall(string s) => s.Length == 32 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string Meaning(string status) => status switch
    {
        "ok" => "The server no longer holds it; the aggregator still re-tests it at every run.",
        "held" => "Its uploads are still stored, but the aggregator leaves them out until it is released.",
        _ => "Its uploads are refused (403) and the aggregator leaves out what it sent before.",
    };

    private static string ErrorOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? "";
        }
        catch (JsonException)
        {
        }
        return body.Length > 80 ? body[..80] + "…" : body;
    }

    internal sealed record HeldEntry(string Install, List<string> Reasons, bool LeftOut = true);

    internal sealed record HeldFile(string? GeneratedAt, string? GameData, List<HeldEntry> Held);

    internal sealed record ServerInstall(string Id, string FirstDay, string LastDay, int Days, int Uploads, string Status);

    internal static HeldFile ReadHeld(string json) => JsonSerializer.Deserialize<HeldFile>(json, new JsonSerializerOptions(Json.Options) { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidDataException("held.json is empty.");

    private static void WriteHeld(TextWriter output, HeldFile held, string path)
    {
        output.WriteLine($"Held by the aggregator ({path}, made {held.GeneratedAt ?? "?"}, game data {held.GameData ?? "?"}): {held.Held.Count}");
        foreach (var h in held.Held)
        {
            output.WriteLine($"  {h.Install}  {(h.LeftOut ? "left out" : "warning only, still counted")}");
            foreach (var r in h.Reasons) output.WriteLine($"      {r}");
        }
        if (held.Held.Count == 0) output.WriteLine("  (none)");
    }

    private static void WriteServer(TextWriter output, List<ServerInstall> installs, HeldFile? held, Uri from)
    {
        var flagged = installs.Where(i => i.Status is "held" or "banned").ToList();
        output.WriteLine($"On the server ({from}): {installs.Count} installs, {installs.Count(i => i.Status == "held")} held, " +
                         $"{installs.Count(i => i.Status == "banned")} banned, {installs.Count(i => i.Status == "deleted")} deleted by their player");
        foreach (var i in flagged) output.WriteLine($"  {i.Id}  {i.Status}  {i.FirstDay} to {i.LastDay}, {i.Days} day(s), {i.Uploads} upload(s)");
        if (held is not null)
        {
            var byId = installs.ToDictionary(i => i.Id, StringComparer.Ordinal);
            foreach (var h in held.Held)
                output.WriteLine($"  {h.Install}  in held.json; on the server: {(byId.TryGetValue(h.Install, out var s) ? $"{s.Status}, {s.Days} day(s), {s.Uploads} upload(s)" : "not found")}");
        }
        output.WriteLine("Ban a cheater: review --from <url> --ban <install>. Undo a hold or ban: --release <install>. Hold one by hand: --hold <install>.");
    }
}
