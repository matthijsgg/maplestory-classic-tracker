using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapleTracker.Core.GameData;

/// <summary>A monster from the list: id, name and level. EXP comes with its details (<see cref="GameMob"/>).</summary>
public sealed record GameMobInfo(int Id, string Name, int Level);

/// <summary>A monster's details: the EXP one kill gives a solo player, and its HP.</summary>
public sealed record GameMob(int Id, string Name, int Level, long Exp, long MaxHp);

/// <summary>A map from the list: the name the minimap shows, and the region above it (<c>streetName</c>).</summary>
public sealed record GameMapInfo(int Id, string Name, string StreetName);

/// <summary>A map's details: which monsters spawn there (distinct ids) and which NPCs stand there.</summary>
public sealed record GameMap(int Id, string Name, string StreetName, IReadOnlyList<int> MobIds, IReadOnlyList<int> NpcIds);

/// <summary>
/// An item from the list. <see cref="Category"/> is the inventory tab ("Equip", "Use", "Setup", "Etc", "Cash");
/// <see cref="Group"/> and <see cref="SubGroup"/> are maplestory.io's finer types ("Consumable" / "Potion",
/// "Armor Scroll" / "Gloves", "Other" / "Monster Drop").
/// </summary>
public sealed record GameItem(int Id, string Name, string Category, string Group, string SubGroup, bool IsCash)
{
    /// <summary>Potions and food (and status cures, should a build have them): drunk or eaten, not sold.</summary>
    public bool IsConsumable =>
        Category == "Use" && Group == "Consumable" && SubGroup is "Potion" or "Food and Drink" or "Status Cure" or "Consumable";

    /// <summary>Can be looted from a monster: Etc, Use, Set-up and Equip, not Cash.</summary>
    public bool CanDrop => !IsCash && Category is "Etc" or "Use" or "Equip" or "Setup";
}

/// <summary>What a consumable does, as maplestory.io gives it (<c>metaInfo.consumeSpec</c>).</summary>
/// <param name="Stats">Stat raised for a while: "pad" (Attack Power), "mad", "pdd", "mdd", "acc", "eva", "speed", "jump".</param>
/// <param name="TimeMs">How long a buff lasts, in milliseconds (300000 = 5 minutes).</param>
public sealed record GameConsumeSpec(int Hp, int Mp, int HpPercent, int MpPercent, IReadOnlyDictionary<string, int> Stats, int? TimeMs);

/// <summary>An item's details: what an NPC pays for one, what it does, and its icon.</summary>
/// <param name="NpcSellPrice">"Sells to NPCs for", in mesos; null when the data has none.</param>
/// <param name="Icon">The icon as the inventory and quick slots show it (PNG bytes); null when there is none.</param>
public sealed record GameItemDetail(int Id, string Name, long? NpcSellPrice, GameConsumeSpec? Consume, byte[]? Icon);

/// <summary>Reads maplestory.io's JSON answers. Anything unexpected gives null or an empty list rather than an error.</summary>
public static class GameDataJson
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    // Only the fields used; everything else in the answers is ignored.
    private sealed record MobRow(int Id, string? Name, int Level);
    private sealed record MobMeta(int Level, long MaxHP, long Exp);
    private sealed record MobDto(int Id, string? Name, MobMeta? Meta);
    private sealed record MapRow(int Id, string? Name, string? StreetName);
    private sealed record Placed(int Id);
    private sealed record MapDto(int Id, string? Name, string? StreetName, List<Placed>? Mobs, List<Placed>? Npcs);
    private sealed record PortalDto(int ToMap);
    private sealed record ExitsDto(List<PortalDto>? Portals);
    private sealed record TypeInfo(string? OverallCategory, string? Category, string? SubCategory);
    private sealed record ItemRow(int Id, string? Name, bool IsCash, TypeInfo? TypeInfo);
    private sealed record Description(string? Name);
    private sealed record MetaInfo(long? Price, Dictionary<string, JsonElement>? ConsumeSpec, string? Icon);
    private sealed record ItemDto(int Id, Description? Description, MetaInfo? MetaInfo);

    public static IReadOnlyList<GameMobInfo> Mobs(string json) =>
        List<MobRow>(json).Where(m => m.Id > 0 && !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new GameMobInfo(m.Id, m.Name!.Trim(), m.Level)).ToList();

    public static GameMob? Mob(string json) =>
        One<MobDto>(json) is { Id: > 0, Name: { } name, Meta: { } meta } m
            ? new GameMob(m.Id, name.Trim(), meta.Level, meta.Exp, meta.MaxHP)
            : null;

    public static IReadOnlyList<GameMapInfo> Maps(string json) =>
        List<MapRow>(json).Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new GameMapInfo(m.Id, m.Name!.Trim(), m.StreetName?.Trim() ?? "")).ToList();

    public static GameMap? Map(string json) =>
        One<MapDto>(json) is { Name: { } name } m
            ? new GameMap(m.Id, name.Trim(), m.StreetName?.Trim() ?? "",
                (m.Mobs ?? []).Select(x => x.Id).Distinct().ToList(), (m.Npcs ?? []).Select(x => x.Id).Distinct().ToList())
            : null;

    /// <summary>A portal's <c>toMap</c> when it leads nowhere.</summary>
    public const int NoMap = 999_999_999;

    /// <summary>The maps a map's portals lead to, each once, in the order the map lists them.</summary>
    public static IReadOnlyList<int> MapExits(string json) =>
        One<ExitsDto>(json) is { Portals: { } portals }
            ? portals.Where(p => p is not null).Select(p => p.ToMap).Where(m => m is >= 0 and < NoMap).Distinct().ToList()
            : [];

    public static IReadOnlyList<GameItem> Items(string json) =>
        List<ItemRow>(json).Where(i => i.Id > 0 && !string.IsNullOrWhiteSpace(i.Name))
            .Select(i => new GameItem(i.Id, i.Name!.Trim(), i.TypeInfo?.OverallCategory ?? "", i.TypeInfo?.Category ?? "",
                i.TypeInfo?.SubCategory ?? "", i.IsCash || i.TypeInfo?.OverallCategory == "Cash"))
            .ToList();

    public static GameItemDetail? Item(string json)
    {
        if (One<ItemDto>(json) is not { Id: > 0 } item) return null;
        var meta = item.MetaInfo;
        byte[]? icon = null;
        if (meta?.Icon is { Length: > 0 } b64)
        {
            try
            {
                icon = Convert.FromBase64String(b64);
            }
            catch (FormatException)
            {
            }
        }
        return new GameItemDetail(item.Id, item.Description?.Name?.Trim() ?? "", meta?.Price, Consume(meta?.ConsumeSpec), icon);
    }

    private static readonly string[] StatKeys = ["pad", "mad", "pdd", "mdd", "acc", "eva", "speed", "jump"];

    private static GameConsumeSpec? Consume(Dictionary<string, JsonElement>? spec)
    {
        if (spec is null || spec.Count == 0) return null;
        int Int(string key) => spec.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
        var stats = StatKeys.Where(k => Int(k) != 0).ToDictionary(k => k, Int);
        var time = Int("time");
        return new GameConsumeSpec(Int("hp"), Int("mp"), Int("hpR"), Int("mpR"), stats, time > 0 ? time : null);
    }

    private static List<T> List<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static T? One<T>(string json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
