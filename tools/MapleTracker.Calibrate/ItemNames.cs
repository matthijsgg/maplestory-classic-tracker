using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;

/// <summary>
/// The game's item names, for the pickup log's name reader (see <see cref="MapleTracker.Vision.Glyphs.ItemNameReader"/>):
/// maplestory.io's item list of Classic World, cached in samples/user/maplestory-io as the app caches it.
/// <list type="bullet">
/// <item>items-fetch: downloads the newest build's item list (the only command of this tool that goes online: two GET
/// requests, through the app's own rate-limited client).</item>
/// </list>
/// </summary>
internal static class ItemNames
{
    private static string CacheRoot => Path.Combine(Score.RepoRoot()!, "samples", "user", "maplestory-io");

    public static async Task<int> FetchAsync()
    {
        using var http = new GatedHttpClient();
        var client = new GameDataClient(new GameDataSettings(), http, CacheRoot);
        var (version, _) = await client.PickVersionAsync();
        if (version is null)
        {
            Console.WriteLine("maplestory.io named no build");
            return 2;
        }
        var json = await client.GetAsync(version, "item");
        if (json is null)
        {
            Console.WriteLine($"no item list for build {version}");
            return 2;
        }
        var items = GameDataJson.Items(json);
        Console.WriteLine($"build {version}: {items.Count} items, {items.Count(i => i.CanDrop)} can drop; cached in {CacheRoot}");
        return 0;
    }

    /// <summary>The names of the items that can drop, by inventory tab ("Etc", "Use", …), from the newest cached build; null without one.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>>? Load()
    {
        var dir = Path.Combine(CacheRoot, "MCW");
        if (!Directory.Exists(dir)) return null;
        var file = Directory.GetDirectories(dir)
            .Select(d => Path.Combine(d, "item.json")).Where(File.Exists)
            .OrderByDescending(f => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(f)), out var v) ? v : new Version())
            .FirstOrDefault();
        if (file is null) return null;
        return GameDataStore.DropNamesByTabOf(GameDataJson.Items(File.ReadAllText(file)));
    }
}
