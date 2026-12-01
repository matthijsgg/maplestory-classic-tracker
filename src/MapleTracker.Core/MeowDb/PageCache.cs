using System.Globalization;
using System.Text.Json;

namespace MapleTracker.Core.MeowDb;

public enum MeowDbPageKind
{
    Monster,
    Item,
    Map,
}

public sealed record MeowDbPage(MeowDbPageKind Kind, string Id, Uri Url, DateTimeOffset FetchedAt, string Html);

/// <summary>How long a cached page is used before it is looked up again, per kind of page.</summary>
public sealed record CacheMaxAge(TimeSpan Item, TimeSpan Monster, TimeSpan Map)
{
    /// <summary>
    /// Item pages hold NPC buy/sell prices, which rarely change, so they are kept for 90 days.
    /// Monster and map pages (drops, spawns) are kept for 7 days.
    /// </summary>
    public static CacheMaxAge Default { get; } = new(TimeSpan.FromDays(90), TimeSpan.FromDays(7), TimeSpan.FromDays(7));

    public static CacheMaxAge All(TimeSpan age) => new(age, age, age);

    public TimeSpan For(MeowDbPageKind kind) => kind switch
    {
        MeowDbPageKind.Item => Item,
        MeowDbPageKind.Monster => Monster,
        MeowDbPageKind.Map => Map,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary>
/// Local, on-disk copy of pages already fetched, so the same page is not requested again while it is fresh
/// (see <see cref="CacheMaxAge"/>). Stored only on this PC; never uploaded anywhere.
/// </summary>
public sealed class PageCache(string directory, CacheMaxAge maxAge, TimeProvider time)
{
    private const string RefreshMarker = "refresh-after.txt";

    public CacheMaxAge MaxAge => maxAge;

    public MeowDbPage? TryGet(MeowDbPageKind kind, string id)
    {
        var path = PathFor(kind, id);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<MeowDbPage>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool IsFresh(MeowDbPage page) =>
        time.GetUtcNow() - page.FetchedAt < maxAge.For(page.Kind) &&
        (RefreshAfter() is not { } after || page.FetchedAt >= after);

    public void Put(MeowDbPage page)
    {
        var path = PathFor(page.Kind, page.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(page));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Marks every cached page as out of date. Nothing is fetched now: each page is looked up again only
    /// when it is next needed (still paced), and the old copy keeps being used while meowdb is off.
    /// </summary>
    public void ExpireAll()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, RefreshMarker), time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
    }

    private DateTimeOffset? RefreshAfter()
    {
        var path = Path.Combine(directory, RefreshMarker);
        if (!File.Exists(path)) return null;
        return DateTimeOffset.TryParse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var after) ? after : null;
    }

    // Ids are validated by MeowDbClient (digits only) before they reach here.
    private string PathFor(MeowDbPageKind kind, string id) =>
        Path.Combine(directory, kind.ToString().ToLowerInvariant(), id + ".json");
}
