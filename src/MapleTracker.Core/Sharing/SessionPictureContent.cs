using System.Globalization;
using MapleTracker.Core.CozyMarkets;
using MapleTracker.Core.Display;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Party;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Sharing;

/// <summary>The session a picture is made of.</summary>
/// <param name="Running">Still being played: its figures use the prices of now, as the drops do.</param>
/// <param name="ExpUnknown">The game's bar shows only a percentage and the level isn't sure, so the EXP isn't known (<see cref="ExpStats.NeedsLevel"/>).</param>
/// <param name="UnpricedPotions">Potions used without a known buy price; null: work it out from <see cref="SessionRecord.PotionsUsed"/>.</param>
public sealed record PictureSession(SessionRecord Record, bool Running = false, bool ExpUnknown = false, int? UnpricedPotions = null)
{
    /// <summary>The running session as it is now. Party figures only while the app shows them (<see cref="PartySummary.ShowsFigures"/>).</summary>
    /// <param name="character">The character playing it (<see cref="SessionRecord.Character"/>).</param>
    public static PictureSession Now(DateTimeOffset startedAt, SessionSnapshot s, PartySummary? party, string? character = null) =>
        new(SessionRecord.From(startedAt, s, party: party is { ShowsFigures: true } ? party : null, character: character), Running: true,
            ExpUnknown: s.Exp.NeedsLevel, UnpricedPotions: s.Profit.UnpricedPotions);
}

/// <summary>The character a session was played with, as far as the picture needs it.</summary>
/// <param name="Id">Its id (characters.json): what the painter finds the picture by.</param>
/// <param name="Picture">The picture's size; null without one.</param>
/// <param name="Name">The name; null while unknown.</param>
public sealed record PictureCharacter(string Id, IconSize? Picture, string? Name);

/// <summary>An icon's own size in pixels.</summary>
public readonly record struct IconSize(int Width, int Height);

/// <summary>What the picture needs to know about an item, from the price list, the game data and the icons.</summary>
/// <param name="Character">The character with this id (<see cref="SessionRecord.Character"/>), when known.</param>
/// <param name="Scene">The scenery of the map with this name (as the session kept it), once it is on this PC.</param>
public sealed record PictureItems(PriceBook Prices, ProfitSettings Profit, Func<string, IconSize?> Icon, Func<string, PictureCharacter?>? Character = null,
    Func<string, MapScene?>? Scene = null);

public sealed record PictureFigure(string Id, string Label, string Value, IReadOnlyList<string> Notes);

public sealed record PictureDrop(string Item, string Detail, IconSize? Icon);

/// <param name="Title">"Best drops", or "Drops" when no price is known to rank them by.</param>
/// <param name="Note">Which prices the values use, for a saved session; else null.</param>
/// <param name="More">"+ 12 more items · 3 unidentified", or null.</param>
public sealed record PictureDrops(string Title, string? Note, IReadOnlyList<PictureDrop> Items, string? More);

/// <summary>
/// What a session picture says, as text: worked out from a <see cref="SessionRecord"/>, which holds no name, no party member and nothing
/// typed by the player. Only the character it was played with (an id) brings its picture, and its name when the player ticks that.
/// What isn't known is left out, never shown as 0; the words and the "≈" are those of the History page, the Kills panel and
/// <see cref="PartyText"/>. <see cref="SessionPictureLayout"/> places it.
/// </summary>
public sealed record SessionPictureContent
{
    public const int MaxDrops = 5;

    /// <summary>A map walked through for less than this isn't one of the "+ 2 more maps", as on the Overview.</summary>
    private const double MinMapMinutes = 1;

    /// <summary>The main map's name, without its region; null when not known or left out.</summary>
    public string? Map { get; init; }

    /// <summary>The small line over the map: its region, and "Last map" when that is all an old session kept.</summary>
    public string? Region { get; init; }

    /// <summary>"+ 2 more maps", or null.</summary>
    public string? MoreMaps { get; init; }

    /// <summary>"Level 31 → 32", "1h 24m played", and the date if asked for.</summary>
    public IReadOnlyList<string> Facts { get; init; } = [];

    /// <summary>The most telling first.</summary>
    public IReadOnlyList<PictureFigure> Figures { get; init; } = [];

    public PictureDrops? Drops { get; init; }

    /// <summary>The party in <see cref="PartyText"/>'s words; null without figures.</summary>
    public IReadOnlyList<string>? Party { get; init; }

    /// <summary>Whose data is on it: "Game data: maplestory.io · Prices from Cozy Markets"; null when neither is.</summary>
    public string? Credit { get; init; }

    /// <summary>The character's picture (by its id), top right; null without one or when left out.</summary>
    public PictureCharacter? Character { get; init; }

    /// <summary>The main map's scenery behind everything, with the map (<see cref="SessionPictureSettings.Map"/>); null without it.</summary>
    public MapScene? Scene { get; init; }

    /// <param name="zone">For the date.</param>
    public static SessionPictureContent From(PictureSession session, PictureItems items, SessionPictureSettings show, TimeZoneInfo zone)
    {
        var r = session.Record;
        var character = r.Character is { } id ? items.Character?.Invoke(id) : null;
        var (map, lastMapOnly, more) = MainMap(r);
        var split = map is null ? default : DisplayText.SplitMap(map);
        var region = string.Join(" · ", new[] { lastMapOnly ? "Last map" : null, split.Region }.OfType<string>());
        var figures = FiguresOf(session, items, show);
        var drops = show.Drops ? DropsOf(session, items) : null;
        var scene = show.Map && map is not null ? items.Scene?.Invoke(map) : null;
        if (scene is { Layers.Count: 0 }) scene = null;
        return new SessionPictureContent
        {
            Map = show.Map ? split.Name : null,
            Region = show.Map && map is not null && region.Length > 0 ? region : null,
            MoreMaps = show.Map && more > 0 ? $"+ {more} more map{(more == 1 ? "" : "s")}" : null,
            Facts = (show.CharacterName && character?.Name is { } name ? [name] : Array.Empty<string>()).Concat(FactsOf(r, show, zone)).ToList(),
            Character = show.Character && character is { Picture: not null } ? character : null,
            Figures = figures,
            Drops = drops,
            Scene = scene,
            Credit = CreditFor(r, items, figures.Any(f => f.Id == "profit"), drops, scene is not null),
            Party = show.Party && r.Party is { } party ? PartyText.Picture(party) : null,
        };
    }

    /// <summary>
    /// Both sources are credited wherever their data shows, and a picture leaves the app. Prices count when they are in the profit or in a
    /// drop's value; for a saved session that is by today's prices, since it doesn't keep where they came from.
    /// </summary>
    /// <param name="scenery">The map's scenery is on it: maplestory.io's too.</param>
    private static string? CreditFor(SessionRecord r, PictureItems items, bool profit, PictureDrops? drops, bool scenery)
    {
        var valued = Named(r).Where(d => profit || drops?.Items.Any(i => i.Item == d.Key) == true).ToList();
        var gameData = scenery || drops?.Items.Any(d => d.Icon is not null) == true ||
                       valued.Any(d => items.Prices.Get(d.Key)?.Source == PriceSource.GameData);
        var market = valued.Any(d => items.Prices.OnlineFmSource(d.Key)?.StartsWith("Cozy Markets", StringComparison.Ordinal) == true &&
            Worth(d.Key, d.Value, items) is { Counted: true, Value: { AtNpcForLackOfFm: false, Amount: { } amount } } &&
            amount == items.Prices.Get(d.Key)!.FreeMarketPrice * d.Value);
        var credit = string.Join(" · ", new[] { gameData ? "Game data: maplestory.io" : null, market ? CozyMarketsClient.Attribution : null }.OfType<string>());
        return credit.Length > 0 ? credit : null;
    }

    /// <summary>Which of the check boxes change anything for this session. The date always does.</summary>
    public static SessionPictureSettings Available(PictureSession session, PictureItems items)
    {
        var all = From(session, items with { Scene = null }, new SessionPictureSettings(), TimeZoneInfo.Utc); // the scenery is asked for when shown
        bool Has(string id) => all.Figures.Any(f => f.Id == id);
        var character = session.Record.Character is { } id ? items.Character?.Invoke(id) : null;
        return new SessionPictureSettings
        {
            Map = all.Map is not null, Mesos = Has("mesos"), Profit = Has("profit"), Drops = all.Drops is not null,
            Party = all.Party is not null || Has("party"), Date = true,
            Character = character?.Picture is not null, CharacterName = character?.Name is not null,
        };
    }

    /// <summary>The map played longest, and how many others.</summary>
    private static (string? Map, bool LastMapOnly, int More) MainMap(SessionRecord r)
    {
        var maps = (r.ByMap ?? [])
            .Where(m => m.Map != KillTracker.UnknownMap && !string.IsNullOrWhiteSpace(m.Map))
            .GroupBy(m => m.Map, MapNames.Comparer)
            .Select(g => (Name: g.Key, Minutes: g.Sum(m => m.PlayMinutes), Approximate: g.Any(m => m.Approximate)))
            .OrderByDescending(m => m.Minutes).ToList();
        if (maps.Count > 0) return (maps[0].Name, maps[0].Approximate, maps.Skip(1).Count(m => m.Minutes >= MinMapMinutes));
        return r.ByMap is null && !string.IsNullOrWhiteSpace(r.Map) && r.Map != KillTracker.UnknownMap ? (r.Map, true, 0) : (null, false, 0);
    }

    private static List<string> FactsOf(SessionRecord r, SessionPictureSettings show, TimeZoneInfo zone)
    {
        var facts = new List<string>();
        var ups = r.LevelUps == 1 ? "1 level-up" : $"{r.LevelUps} level-ups";
        if (r.Level is { } level)
        {
            // The level before is only worked out: not when a map was played at a level that contradicts it (a level corrected halfway).
            var from = level - r.LevelUps;
            var fits = from >= 1 && (r.ByMap ?? []).All(m => m.Level is not { } l || (l >= from && l <= level));
            facts.Add(r.LevelUps <= 0 ? $"Level {level}" : fits ? $"Level {from} → {level}" : $"Level {level} ({ups})");
        }
        else if (r.LevelUps > 0)
        {
            facts.Add(ups);
        }
        if (r.PlayMinutes > 0) facts.Add(DisplayText.Duration(TimeSpan.FromMinutes(r.PlayMinutes)) + " played");
        if (show.Date && r.Started != default)
            facts.Add(TimeZoneInfo.ConvertTime(r.Started, zone).ToString("d MMMM yyyy", CultureInfo.InvariantCulture));
        return facts;
    }

    private static List<PictureFigure> FiguresOf(PictureSession session, PictureItems items, SessionPictureSettings show)
    {
        var r = session.Record;
        var figures = new List<PictureFigure>();
        void Add(string id, string label, string value, params string[] notes) => figures.Add(new(id, label, value, notes));

        // As the History page: no rate under 5 minutes of play. 0 EXP is what a session without a known level has too.
        var exp = r.ExpGained > 0 && !session.ExpUnknown;
        if (exp && r.ExpPerHour > 0 && r.PlayMinutes >= HistoryChart.MinRatePlay.TotalMinutes)
            Add("exp", "EXP/h", DisplayText.Exp(r.ExpPerHour, r.ExpApproximate));
        else if (exp)
            Add("exp", "EXP", DisplayText.Exp(r.ExpGained, r.ExpApproximate));
        if (show.Profit && r.Profit != 0)
            Add("profit", "Profit", DisplayText.Compact(r.Profit).Replace('-', '−'), ProfitNotes(session, items));
        if (exp && figures[0].Label != "EXP") Add("exp", "EXP", DisplayText.Exp(r.ExpGained, r.ExpApproximate));
        if (show.Mesos && r.MesosPickedUp > 0) Add("mesos", "Mesos picked up", DisplayText.Compact(r.MesosPickedUp));
        if (r.Kills is { Own: > 0 } kills)
            Add("kills", "Kills", DisplayText.Number(kills.Own), kills.MissedUnknown ? ["at least"] : []);
        if (show.Party && r.Kills is { OfParty: > 0 } shared) Add("party", "Party kills", DisplayText.Number(shared.OfParty));
        return figures;
    }

    /// <summary>What profit doesn't count, as the stats window says it.</summary>
    private static string[] ProfitNotes(PictureSession session, PictureItems items)
    {
        var worth = Named(session.Record).Select(d => Worth(d.Key, d.Value, items)).Where(w => w.Counted).ToList();
        var unpriced = worth.Count(w => w.Value.Amount is null);
        var atNpc = worth.Count(w => w.Value.AtNpcForLackOfFm);
        var potions = session.UnpricedPotions ??
                      (session.Record.PotionsUsed ?? []).Keys.Count(p => items.Prices.Get(p)?.NpcBuyPrice is null);
        var without = string.Join(" and ", new[]
        {
            unpriced > 0 ? $"{unpriced} item{(unpriced == 1 ? "" : "s")}" : null,
            potions > 0 ? $"{potions} potion{(potions == 1 ? "" : "s")}" : null,
        }.OfType<string>());
        return new[]
        {
            without.Length > 0 ? $"{without} without a price" : null,
            atNpc > 0 ? $"{atNpc} at NPC (no FM price)" : null,
        }.OfType<string>().ToArray();
    }

    private static PictureDrops? DropsOf(PictureSession session, PictureItems items)
    {
        // In the order of the Drops panel; what doesn't count towards profit (potions, when left out) is no best drop.
        var drops = Named(session.Record)
            .Select(d => (Item: d.Key, Count: d.Value, Worth: Worth(d.Key, d.Value, items)))
            .Where(d => d.Worth.Counted)
            .OrderByDescending(d => d.Worth.Value.Amount ?? -1).ThenByDescending(d => d.Count).ThenBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (drops.Count == 0) return null;
        var shown = drops.Take(MaxDrops).ToList();
        var priced = shown.Any(d => d.Worth.Value.Amount is not null);
        var more = drops.Count - shown.Count;
        var unidentified = Unidentified(session.Record);
        var rest = string.Join(" · ", new[]
        {
            more > 0 ? $"+ {more} more item{(more == 1 ? "" : "s")}" : null,
            unidentified > 0 ? $"{DisplayText.Number(unidentified)} unidentified" : null,
        }.OfType<string>());
        return new PictureDrops(priced ? "Best drops" : "Drops", priced && !session.Running ? "at today's prices" : null,
            shown.Select(d => new PictureDrop(d.Item, Detail(d.Count, d.Worth.Value), items.Icon(d.Item))).ToList(),
            rest.Length > 0 ? rest : null);
    }

    private static string Detail(long count, ItemValue value) =>
        $"{DisplayText.Number(count)}×" + (value.Amount is { } v ? $" · worth {DisplayText.Compact(v)}" + (value.AtNpcForLackOfFm ? " at NPC" : "") : "");

    private static (ItemValue Value, bool Counted) Worth(string item, long count, PictureItems items)
    {
        var price = items.Prices.Get(item);
        var choice = items.Prices.CategoryOf(item) is { } category ? items.Profit.Choice(category) : ValueChoice.Npc;
        return (ItemValuation.Value(price?.NpcSellPrice * count, price?.FreeMarketPrice * count, choice),
            !(items.Profit.LeaveOutConsumables && items.Prices.IsConsumable(item)));
    }

    /// <summary>Drops with a real name. Older sessions listed what couldn't be read among them ("Ho?ny Mush").</summary>
    private static IEnumerable<KeyValuePair<string, long>> Named(SessionRecord r) =>
        (r.Drops ?? []).Where(d => d.Value > 0 && !d.Key.Contains('?') && !string.IsNullOrWhiteSpace(d.Key));

    private static long Unidentified(SessionRecord r) =>
        (r.Unidentified?.Values.Sum() ?? 0) + (r.Drops ?? []).Where(d => d.Key.Contains('?')).Sum(d => d.Value);
}
