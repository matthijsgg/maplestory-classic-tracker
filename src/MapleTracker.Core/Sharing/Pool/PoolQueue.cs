using System.Globalization;
using System.Net;
using System.Text.Json;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Sharing.Pool;

/// <summary>What one <see cref="PoolQueue.SendAsync"/> did.</summary>
/// <param name="Problem">Why something wasn't sent, for the Sharing page; null when nothing went wrong.</param>
public sealed record PoolFlush(int Sent, int Dropped, int Waiting, string? Problem = null);

/// <summary>
/// Built upload bodies waiting to be sent, as files in the data folder (<c>pool-queue/</c>): <c>&lt;name&gt;.json</c> holds the
/// exact bytes, <c>&lt;name&gt;.state</c> when it was made and when to try again. A body is never rebuilt, so what was
/// previewed is what is sent. Failures wait longer each time (<see cref="Backoff"/>); a body is given up after
/// <see cref="GiveUpAfter"/>, and a 400, 403 or 413 answer drops it at once (it would never be accepted). Why is written to
/// <c>pool-queue/log.txt</c>: the status, the server's message, never the secret.
/// </summary>
public sealed class PoolQueue(string directory, TimeProvider time)
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(30);
    public static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(15), LongestRetry = TimeSpan.FromHours(24);
    private const long MaxLogBytes = 64 * 1024;

    private readonly object _lock = new();

    public string Directory => directory;
    public string LogPath => Path.Combine(directory, "log.txt");

    private sealed record State(DateTimeOffset Created, int Attempts, DateTimeOffset NextAttempt);

    public sealed record Item(string Name, DateTimeOffset Created, int Attempts, DateTimeOffset NextAttempt);

    /// <summary>The wait after the <paramref name="attempts"/>th failure: 15 minutes, doubling, at most a day.</summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromTicks(Math.Min(LongestRetry.Ticks, FirstRetry.Ticks * (1L << Math.Clamp(attempts - 1, 0, 20))));

    public void Add(PoolUpload upload)
    {
        lock (_lock)
        {
            System.IO.Directory.CreateDirectory(directory);
            var now = time.GetUtcNow();
            var name = $"{now.UtcTicks:D19}-{Guid.NewGuid():N}"[..36];
            File.WriteAllBytes(BodyPath(name), upload.Body);
            WriteState(name, new State(now, 0, now));
        }
    }

    /// <summary>Waiting bodies, oldest first.</summary>
    public IReadOnlyList<Item> Items()
    {
        lock (_lock)
        {
            if (!System.IO.Directory.Exists(directory)) return [];
            return System.IO.Directory.EnumerateFiles(directory, "*.json")
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .Order(StringComparer.Ordinal)
                .Select(n => ReadState(n) is { } s ? new Item(n, s.Created, s.Attempts, s.NextAttempt) : null)
                .OfType<Item>()
                .ToList();
        }
    }

    /// <summary>The exact bytes of a waiting body; null when it is gone.</summary>
    public byte[]? Body(string name)
    {
        lock (_lock)
        {
            try
            {
                return File.ReadAllBytes(BodyPath(name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Removes everything waiting (sharing switched off, or deleted).</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (!System.IO.Directory.Exists(directory)) return;
            foreach (var f in System.IO.Directory.EnumerateFiles(directory).Where(f => f.EndsWith(".json") || f.EndsWith(".state")))
                TryDelete(f);
        }
    }

    /// <summary>
    /// Sends what is due, oldest first. Stops at the first answer that says "not now" (429, 5xx, no connection): the rest
    /// would get the same.
    /// </summary>
    public async Task<PoolFlush> SendAsync(PoolClient client, string secret, CancellationToken ct)
    {
        int sent = 0, dropped = 0;
        string? problem = null;
        foreach (var item in Items())
        {
            ct.ThrowIfCancellationRequested();
            var now = time.GetUtcNow();
            if (now - item.Created > GiveUpAfter)
            {
                Remove(item.Name, $"given up: not sent within {GiveUpAfter.TotalDays:0} days");
                dropped++;
                continue;
            }
            if (item.NextAttempt > now) continue;
            if (Body(item.Name) is not { } body) continue;

            PoolAnswer answer;
            try
            {
                answer = await client.SendAsync(secret, body, ct).ConfigureAwait(false);
            }
            catch (NetworkPolicyException e)
            {
                Remove(item.Name, $"refused before sending: {e.Message}");
                dropped++;
                continue;
            }

            if (answer.Status == PoolClient.NotReached)
            {
                problem = "Couldn't reach the server; trying again later.";
                Retry(item, null, "no answer");
                break;
            }
            var status = (int)answer.Status;
            if (answer.Status == HttpStatusCode.OK)
            {
                Remove(item.Name, Rejected(answer.Body) is { Length: > 0 } rejected ? $"sent; the server left out: {rejected}" : null);
                sent++;
            }
            else if (status is 400 or 403 or 413)
            {
                Remove(item.Name, $"dropped: {status} {ErrorOf(answer.Body)}");
                dropped++;
                problem = status == 403
                    ? "The server refused this install (403)."
                    : $"The server refused an upload ({status}); see pool-queue\\log.txt.";
            }
            else
            {
                Retry(item, status == 429 ? answer.RetryAfter : null, $"{status} {ErrorOf(answer.Body)}");
                problem = status == 429 ? "The server asked to wait (429); trying again later." : $"The server answered {status}; trying again later.";
                break;
            }
        }
        return new PoolFlush(sent, dropped, Items().Count, problem);
    }

    private void Retry(Item item, TimeSpan? after, string why)
    {
        lock (_lock)
        {
            if (!File.Exists(BodyPath(item.Name))) return; // cleared meanwhile
            var attempts = item.Attempts + 1;
            var wait = after is { } a && a > TimeSpan.Zero ? (a > LongestRetry ? LongestRetry : a) : Backoff(attempts);
            WriteState(item.Name, new State(item.Created, attempts, time.GetUtcNow() + wait));
            Log($"{item.Name}: try {attempts} failed ({why}); next in {wait.TotalMinutes:0} min");
        }
    }

    private void Remove(string name, string? why)
    {
        lock (_lock)
        {
            TryDelete(BodyPath(name));
            TryDelete(StatePath(name));
            if (why is not null) Log($"{name}: {why}");
        }
    }

    /// <summary>Appends a line to log.txt, starting it again when it grows past 64 KB.</summary>
    internal void Log(string line)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            if (new FileInfo(LogPath) is { Exists: true, Length: > MaxLogBytes }) File.Delete(LogPath);
            File.AppendAllText(LogPath,
                $"{time.GetUtcNow().ToString("u", CultureInfo.InvariantCulture)} {line}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The server's <c>error</c>, short and on one line; never anything we sent.</summary>
    private static string ErrorOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                return Short(e.GetString() ?? "");
        }
        catch (JsonException)
        {
        }
        return "";
    }

    /// <summary>The records a 200 left out, as "id: reason; …".</summary>
    private static string Rejected(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("rejected", out var r) || r.ValueKind != JsonValueKind.Array)
                return "";
            return Short(string.Join("; ", r.EnumerateArray().Take(10).Select(x =>
                $"{(x.TryGetProperty("id", out var id) ? id.ToString() : "?")}: {(x.TryGetProperty("reason", out var why) ? why.ToString() : "?")}")));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return "";
        }
    }

    private static string Short(string s)
    {
        var line = new string(s.Where(c => !char.IsControl(c)).ToArray());
        return line.Length <= 200 ? line : line[..200] + "…";
    }

    private string BodyPath(string name) => Path.Combine(directory, name + ".json");
    private string StatePath(string name) => Path.Combine(directory, name + ".state");

    private State? ReadState(string name)
    {
        try
        {
            return JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath(name)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void WriteState(string name, State state) => File.WriteAllText(StatePath(name), JsonSerializer.Serialize(state));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
