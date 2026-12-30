using System.Globalization;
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
public sealed record PictureSession(SessionRecord Record, bool Running = false, bool ExpUnknown = false)
{
    /// <summary>The running session as it is now. Party figures only while the app shows them (<see cref="PartySummary.ShowsFigures"/>).</summary>
    /// <param name="character">The character playing it (<see cref="SessionRecord.Character"/>).</param>
    public static PictureSession Now(DateTimeOffset startedAt, SessionSnapshot s, PartySummary? party, string? character = null) =>
        new(SessionRecord.From(startedAt, s, party: party is { ShowsFigures: true } ? party : null, character: character), Running: true,
            ExpUnknown: s.Exp.NeedsLevel);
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

/// <summary>A drop as the HUD shows it: its icon, and how many in its corner ("412x"; null for one).</summary>
public sealed record PictureDrop(string Item, string? Count, IconSize Icon);

/// <param name="Title">"Best drops", or "Drops" when no price is known to rank them by.</param>
/// <param name="More">"+ 12 more items", or null.</param>
public sealed record PictureDrops(string Title, IReadOnlyList<PictureDrop> Items, string? More);

/// <summary>One of the maps the most EXP came from, without its region.</summary>
/// <param name="Exp">"1.73M EXP"; null when not known or none.</param>
public sealed record PictureMap(string Name, string? Exp);

/// <summary>One of the largest figures at the top: "Played 1h 24m", "Level 31 → 32 +118%".</summary>
/// <param name="Side">Smaller, next to the value: the share of a level gained.</param>
public sealed record PictureHero(string Id, string Label, string Value, string? Side = null);

/// <summary>
/// What a session picture says, as text: worked out from a <see cref="SessionRecord"/>, which holds no name, no party member and nothing
/// typed by the player. Only the character it was played with (an id) brings its picture, and its name when the player ticks that.
/// What isn't known is left out, never shown as 0; the words and the "≈" are those of the History page, the Kills panel and
/// <see cref="PartyText"/>. <see cref="SessionPictureLayout"/> places it.
/// </summary>
public sealed record SessionPictureContent
{
    public const int MaxDrops = 14;

    /// <summary>At most this many maps; the others aren't mentioned.</summary>
    public const int MaxMaps = 3;

    /// <summary>A map walked through for less than this, without EXP, isn't on the list, as on the Overview.</summary>
    private const double MinMapMinutes = 1;

    /// <summary>The maps the most EXP came from, the most first; empty when not known or left out.</summary>
    public IReadOnlyList<PictureMap> Maps { get; init; } = [];

    /// <summary>The time played and the level: the largest text on it.</summary>
    public IReadOnlyList<PictureHero> Heroes { get; init; } = [];

    /// <summary>The small line at the top: the character's name and the date, if asked for.</summary>
    public IReadOnlyList<string> Facts { get; init; } = [];

    /// <summary>The most telling first.</summary>
    public IReadOnlyList<PictureFigure> Figures { get; init; } = [];

    public PictureDrops? Drops { get; init; }

    /// <summary>The party in <see cref="PartyText"/>'s words; null without figures.</summary>
    public IReadOnlyList<string>? Party { get; init; }

    /// <summary>The character's picture (by its id), on the left under the maps; null without one or when left out.</summary>
    public PictureCharacter? Character { get; init; }

    /// <summary>The main map's scenery behind everything, with the map (<see cref="SessionPictureSettings.Map"/>); null without it.</summary>
    public MapScene? Scene { get; init; }

    /// <param name="zone">For the date.</param>
    public static SessionPictureContent From(PictureSession session, PictureItems items, SessionPictureSettings show, TimeZoneInfo zone)
    {
        var r = session.Record;
        var character = r.Character is { } id ? items.Character?.Invoke(id) : null;
        var maps = show.Map ? MapsOf(session) : [];
        var figures = FiguresOf(session, show);
        var drops = show.Drops ? DropsOf(session, items) : null;
        var scene = maps.Count > 0 ? items.Scene?.Invoke(maps[0].Reading) : null;
        if (scene is { Layers.Count: 0, Ground: null }) scene = null;
        return new SessionPictureContent
        {
            Maps = maps.Select(m => m.Map).ToList(),
            Heroes = HeroesOf(session),
            Facts = new[] { show.CharacterName ? character?.Name : null, DateOf(r, show, zone) }.OfType<string>().ToList(),
            Character = show.Character && character is { Picture: not null } ? character : null,
            Figures = figures,
            Drops = drops,
            Scene = scene,
            Party = show.Party && r.Party is { } party ? PartyText.Picture(party) : null,
        };
    }

    /// <summary>Which of the check boxes change anything for this session. The date always does.</summary>
    public static SessionPictureSettings Available(PictureSession session, PictureItems items)
    {
        var all = From(session, items with { Scene = null }, new SessionPictureSettings(), TimeZoneInfo.Utc); // the scenery is asked for when shown
        bool Has(string id) => all.Figures.Any(f => f.Id == id);
        var character = session.Record.Character is { } id ? items.Character?.Invoke(id) : null;
        return new SessionPictureSettings
        {
            Map = all.Maps.Count > 0, Mesos = Has("mesos"), Profit = Has("profit"), Drops = all.Drops is not null,
            Party = all.Party is not null || Has("party"), Date = true,
            Character = character?.Picture is not null, CharacterName = character?.Name is not null,
        };
    }

    /// <summary>
    /// The maps the most EXP came from, the most first, at most <see cref="MaxMaps"/>; a map without EXP comes after those with, by the time played
    /// on it. <c>Reading</c> is the name as the session kept it, for the scenery.
    /// </summary>
    private static List<(PictureMap Map, string Reading)> MapsOf(PictureSession session)
    {
        var r = session.Record;
        var expKnown = !session.ExpUnknown;
        var maps = (r.ByMap ?? [])
            .Where(m => m.Map != KillTracker.UnknownMap && !string.IsNullOrWhiteSpace(m.Map))
            .GroupBy(m => m.Map, MapNames.Comparer)
            // An old line's whole session counted as its last map (Approximate): where its EXP came from isn't known.
            .Select(g => (Reading: g.Key, Exp: expKnown && !g.Any(m => m.Approximate) ? g.Sum(m => m.ExpGained) : 0, Minutes: g.Sum(m => m.PlayMinutes),
                Approximate: g.Any(m => m.ExpApproximate)))
            .Where(m => m.Exp > 0 || m.Minutes >= MinMapMinutes)
            .OrderByDescending(m => m.Exp).ThenByDescending(m => m.Minutes)
            .Take(MaxMaps).ToList();
        if (maps.Count == 0 && r.ByMap is null && !string.IsNullOrWhiteSpace(r.Map) && r.Map != KillTracker.UnknownMap)
            maps.Add((r.Map, 0, r.PlayMinutes, false));
        return maps.Select(m => (new PictureMap(DisplayText.SplitMap(m.Reading).Name, m.Exp > 0 ? DisplayText.Exp(m.Exp, m.Approximate) + " EXP" : null),
            m.Reading)).ToList();
    }

    /// <summary>The time played, and the level with the share of a level gained.</summary>
    private static List<PictureHero> HeroesOf(PictureSession session)
    {
        var r = session.Record;
        var heroes = new List<PictureHero>();
        if (r.PlayMinutes > 0) heroes.Add(new("played", "Played", DisplayText.Duration(TimeSpan.FromMinutes(r.PlayMinutes))));
        var progress = Progress(session) is { } p ? "+" + DisplayText.Percent(p) : null;
        var ups = r.LevelUps == 1 ? "1 level-up" : $"{r.LevelUps} level-ups";
        if (r.Level is { } level)
        {
            // The level before is only worked out: not when a map was played at a level that contradicts it (a level corrected halfway).
            var from = level - r.LevelUps;
            var fits = from >= 1 && (r.ByMap ?? []).All(m => m.Level is not { } l || (l >= from && l <= level));
            heroes.Add(r.LevelUps <= 0 ? new("level", "Level", $"{level}", progress)
                : fits ? new("level", "Level", $"{from} → {level}", progress)
                : new("level", "Level", $"{level}", progress ?? ups));
        }
        else if (r.LevelUps > 0)
        {
            heroes.Add(new("level", "Level", ups, progress));
        }
        else if (progress is not null)
        {
            heroes.Add(new("level", "Level", progress));
        }
        return heroes;
    }

    /// <summary>
    /// How much of a level was gained, in percent (118: a level and 18% of the next): each map's EXP against what its level needs. Null
    /// when the EXP isn't known, or what a level needs isn't for any part of it.
    /// </summary>
    internal static double? Progress(PictureSession session)
    {
        if (session.ExpUnknown || session.Record.ByMap is not { } maps) return null;
        var gained = maps.Where(m => m.ExpGained > 0).ToList();
        if (gained.Count == 0) return null;
        var percent = 0.0;
        foreach (var m in gained)
        {
            var need = m.ExpRequirement ?? (m.Level is { } l ? ExpTable.ToNext(l) : null);
            if (need is not > 0) return null;
            percent += 100.0 * m.ExpGained / need.Value;
        }
        return percent;
    }

    private static string? DateOf(SessionRecord r, SessionPictureSettings show, TimeZoneInfo zone) =>
        show.Date && r.Started != default ? TimeZoneInfo.ConvertTime(r.Started, zone).ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : null;

    private static List<PictureFigure> FiguresOf(PictureSession session, SessionPictureSettings show)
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
            Add("profit", "Profit", DisplayText.Compact(r.Profit).Replace('-', '−'));
        if (exp && figures[0].Label != "EXP") Add("exp", "EXP", DisplayText.Exp(r.ExpGained, r.ExpApproximate));
        if (show.Mesos && r.MesosPickedUp > 0) Add("mesos", "Mesos picked up", DisplayText.Compact(r.MesosPickedUp));
        if (r.Kills is { Own: > 0 } kills)
            Add("kills", "Kills", DisplayText.Number(kills.Own), kills.MissedUnknown ? ["at least"] : []);
        if (show.Party && r.Kills is { OfParty: > 0 } shared) Add("party", "Party kills", DisplayText.Number(shared.OfParty));
        return figures;
    }

    private static PictureDrops? DropsOf(PictureSession session, PictureItems items)
    {
        // In the order of the Drops panel; what doesn't count towards profit (potions, when left out) is no best drop. Only those
        // with an icon: the picture shows no names.
        var drops = Named(session.Record)
            .Select(d => (Item: d.Key, Count: d.Value, Worth: Worth(d.Key, d.Value, items), Icon: items.Icon(d.Key)))
            .Where(d => d.Worth.Counted && d.Icon is not null)
            .OrderByDescending(d => d.Worth.Value.Amount ?? -1).ThenByDescending(d => d.Count).ThenBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (drops.Count == 0) return null;
        var shown = drops.Take(MaxDrops).ToList();
        var priced = shown.Any(d => d.Worth.Value.Amount is not null);
        var more = drops.Count - shown.Count;
        return new PictureDrops(priced ? "Best drops" : "Drops",
            shown.Select(d => new PictureDrop(d.Item, d.Count > 1 ? DisplayText.ItemCount(d.Count) + "x" : null, d.Icon!.Value)).ToList(),
            more > 0 ? $"+ {more} more item{(more == 1 ? "" : "s")}" : null);
    }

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
}
