using System.Text.Json;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Aggregate;

/// <summary>The rules a run uses (CONTRACT §4.9). The defaults are the standard profile; <see cref="Small"/> is for a few friends.</summary>
public sealed record AggregateOptions
{
    public const string StandardProfile = "standard";
    public const string SmallProfile = "small";
    public const string CustomProfile = "custom";

    /// <summary>The standard rules (PLAN §5): for a pool of strangers.</summary>
    public static AggregateOptions Standard { get; } = new();

    /// <summary>For a pool of a few friends who trust each other: every number shows, even one player's (CONTRACT §4.9).</summary>
    public static AggregateOptions Small { get; } = new()
    {
        Profile = SmallProfile, MinPlayers = 1, MinDays = 1, ThinPlayers = 2, NewInstallDays = 1, HoldOutliers = false, Cap = false,
    };

    /// <summary>Written into meta.json: "standard", "small", or "custom" when single values were changed.</summary>
    public string Profile { get; init; } = StandardProfile;

    /// <summary>A cell, rate or item shows only with this many players (PLAN §5).</summary>
    public int MinPlayers { get; init; } = 3;

    /// <summary>… and this many distinct days.</summary>
    public int MinDays { get; init; } = 2;

    /// <summary>Below this many players the website greys a number as thin. Only written into meta.json.</summary>
    public int ThinPlayers { get; init; } = 5;

    /// <summary>An install's records count once it has uploaded on this many distinct days (1: at once).</summary>
    public int NewInstallDays { get; init; } = 2;

    /// <summary>True: outliers are held and left out. False: they are still tested and listed, but counted.</summary>
    public bool HoldOutliers { get; init; } = true;

    /// <summary>True: one install counts for at most <see cref="MaxShare"/> of a cell's hours or a monster's kills.</summary>
    public bool Cap { get; init; } = true;

    /// <summary>The most of a cell's hours, or of a monster's kills, that count from one install (when <see cref="Cap"/>).</summary>
    public double MaxShare { get; init; } = 0.25;

    /// <summary>The EXP/h test judges a player only against at least this many others, whatever <see cref="MinPlayers"/> is.</summary>
    public int ExpOutlierMinOthers { get; init; } = 3;

    /// <summary>A player's pickups of an item this unlikely under everyone's rates (and over <see cref="DropOutlierRatio"/>× them) holds the player.</summary>
    public double OutlierP { get; init; } = 0.001;

    /// <summary>Pickups must also be at least this many times what everyone's rates expect (the test alone flags tiny excesses on huge counts).</summary>
    public double DropOutlierRatio { get; init; } = 2;

    /// <summary>A player's EXP/h on a map and level band over this many times the others' median holds the player.</summary>
    public double ExpOutlier { get; init; } = 3;

    /// <summary>Hours a player needs in a cell before the EXP/h test judges them.</summary>
    public double ExpOutlierMinHours { get; init; } = 0.5;

    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <param name="LeftOut">False when outliers aren't held (<see cref="AggregateOptions.HoldOutliers"/>): listed as a warning, but counted.</param>
public sealed record HeldInstall(string Install, IReadOnlyList<string> Reasons, bool LeftOut = true);

public sealed record UnknownName(string Kind, string Name, int Records);

/// <summary>What a run made: the public files by path under /data/v1/, and the private lists.</summary>
public sealed record AggregateOutput(
    string GameData,
    IReadOnlyDictionary<string, object> Files,
    IReadOnlyList<HeldInstall> Held,
    object Report,
    IReadOnlyCollection<int> MobIds,
    IReadOnlyCollection<int> ItemIds);

/// <summary>
/// Turns export lines (CONTRACT §3) into the static files (§4), by the rules of PLAN §5:
/// <list type="bullet">
/// <item>One game data build: the newest in the lines.</item>
/// <item>Installs whose status isn't ok, and installs with uploads on only one day, are left out.</item>
/// <item>Records naming a map, monster or item the build doesn't have are left out, and counted.</item>
/// <item>Players held: EXP/h on a map and level band over 3× the others' median, or pickups of an item a Poisson test
/// says are far over what everyone's rates allow (p &lt; 0.001, and at least 2× expected).</item>
/// <item>At most 25% of a cell's hours, or of a monster's kills, from one install.</item>
/// <item>Drop rates by <see cref="DropRates.Build"/> over solo stretches without an EXP event: full-loot ones when they
/// pass the threshold for that monster, else all (marked <c>fullLoot: false</c>).</item>
/// <item>EXP/h and the rest per cell: each player's own rate, then the median and 25th/75th percentiles across players.</item>
/// <item>Everything published needs 3 players and 2 days.</item>
/// </list>
/// </summary>
public sealed class Aggregator(GameIndex game, AggregateOptions? options = null)
{
    private readonly AggregateOptions _o = options ?? new AggregateOptions();

    internal sealed record S(string Install, string? Job, StretchRecord R)
    {
        public string Day => R.Day;
    }

    internal sealed record M(string Install, string? Job, MapStatRecord R)
    {
        public double Hours => R.PlayMinutes / 60;
    }

    private sealed record Range3(double Median, double Low, double High);

    /// <summary>A cell's numbers (training row, byLevel, byJob).</summary>
    /// <param name="ExpApproximate">More than half of the hours behind <paramref name="Exp"/> had EXP worked out from the bar's percentage.</param>
    private sealed record Cell(int Players, int Days, double Hours, Range3? Exp, bool ExpApproximate, Range3 Kills, Range3 Mesos, Range3 Profit, Range3 Potions);

    public AggregateOutput Run(IEnumerable<ExportLine> lines)
    {
        var all = lines.ToList();
        var builds = all.GroupBy(l => l.GameData).ToDictionary(g => g.Key, g => g.Count());
        var build = builds.Keys.MaxBy(VersionKey) ?? game.Version;
        if (build != game.Version)
            throw new InvalidOperationException($"The newest build in the data is {build}, but the game data loaded is {game.Version}.");

        var excluded = new Dictionary<string, int>();
        void Count(string why, int n = 1) => excluded[why] = excluded.GetValueOrDefault(why) + n;
        var unknown = new Dictionary<(string Kind, string Name), int>();
        var stretches = new List<S>();
        var mapStats = new List<M>();
        foreach (var line in all.Where(l => l.GameData == build).DistinctBy(l => (l.Kind, RecordId(l))))
        {
            if (line.InstallStatus != "ok")
            {
                Count($"install {line.InstallStatus}");
                continue;
            }
            if (line.InstallDays < _o.NewInstallDays)
            {
                Count(_o.NewInstallDays == 2 ? "install with one upload day" : $"install with fewer than {_o.NewInstallDays} upload days");
                continue;
            }
            try
            {
                if (line.Kind == ExportLine.Stretch)
                {
                    var r = Json.Read<StretchRecord>(line.Record);
                    r = r with { Map = game.CanonicalMap(r.Map) ?? r.Map }; // "Street: Name" from other clients
                    var bad = Unknown(r);
                    foreach (var u in bad) unknown[u] = unknown.GetValueOrDefault(u) + 1;
                    if (bad.Count > 0) Count("unknown name");
                    else stretches.Add(new S(line.Install, line.Job, r));
                }
                else if (line.Kind == ExportLine.MapStat)
                {
                    var r = Json.Read<MapStatRecord>(line.Record);
                    r = r with { Map = game.CanonicalMap(r.Map) ?? r.Map };
                    if (!game.IsMap(r.Map))
                    {
                        unknown[("map", r.Map)] = unknown.GetValueOrDefault(("map", r.Map)) + 1;
                        Count("unknown name");
                    }
                    else mapStats.Add(new M(line.Install, line.Job, r));
                }
                else Count("unknown kind");
            }
            catch (JsonException)
            {
                Count("unreadable record");
            }
        }

        // ── Players held for review ──
        var held = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Hold(string install, string reason)
        {
            if (!held.TryGetValue(install, out var list)) held[install] = list = [];
            list.Add(reason);
        }
        foreach (var (install, reason) in ExpOutliers(mapStats)) Hold(install, reason);
        foreach (var (install, reason) in DropOutliers(stretches.Where(s => !held.ContainsKey(s.Install)).ToList())) Hold(install, reason);
        if (_o.HoldOutliers)
        {
            Count("held install", stretches.Count(s => held.ContainsKey(s.Install)) + mapStats.Count(m => held.ContainsKey(m.Install)));
            stretches.RemoveAll(s => held.ContainsKey(s.Install));
            mapStats.RemoveAll(m => held.ContainsKey(m.Install));
        }

        return Build(build, stretches, mapStats, held, excluded, unknown, builds, all.Count);
    }

    private static string RecordId(ExportLine l) =>
        l.Record.ValueKind == JsonValueKind.Object && l.Record.TryGetProperty("id", out var id) ? id.GetString() ?? "" : $"seq{l.Seq}";

    private List<(string Kind, string Name)> Unknown(StretchRecord r)
    {
        var bad = new List<(string, string)>();
        if (!game.IsMap(r.Map)) bad.Add(("map", r.Map));
        bad.AddRange(r.Kills.Keys.Where(k => !game.IsMob(k)).Select(k => ("monster", k)));
        bad.AddRange(r.Drops.Where(d => game.Item(d.Item) is null).Select(d => ("item", d.Item)));
        return bad;
    }

    private static Version VersionKey(string v)
    {
        var parts = v.Split('.').Take(4).Select(p => int.TryParse(p, out var n) ? n : 0).ToList();
        while (parts.Count < 2) parts.Add(0);
        return parts.Count switch
        {
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
    }

    private static bool NoEvent(MapStatRecord r) => r.ExpMultiplier == 1;

    // ── Outliers ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Players whose EXP/h on a map and level band (solo, no event) is over 3× the median of the others there.</summary>
    internal IEnumerable<(string Install, string Reason)> ExpOutliers(IEnumerable<M> mapStats)
    {
        var cells = mapStats.Where(m => m.R.Party == DropStretch.Solo && NoEvent(m.R) && m.R.LevelBand is not null)
            .GroupBy(m => (m.R.Map, Band: m.R.LevelBand!.Value));
        var seen = new HashSet<string>();
        foreach (var cell in cells.OrderBy(c => c.Key.Map, StringComparer.Ordinal).ThenBy(c => c.Key.Band))
        {
            var rates = cell.GroupBy(m => m.Install).Select(g => (Install: g.Key, Hours: g.Sum(m => m.Hours), Rate: g.Sum(m => (double)m.R.Exp) / g.Sum(m => m.Hours)))
                .Where(p => p.Hours >= _o.ExpOutlierMinHours).ToList();
            foreach (var p in rates)
            {
                var others = rates.Where(o => o.Install != p.Install).Select(o => o.Rate).ToList();
                if (others.Count < _o.ExpOutlierMinOthers) continue;
                var median = Stats.Median(others);
                if (median > 0 && p.Rate > _o.ExpOutlier * median && seen.Add(p.Install))
                    yield return (p.Install, FormattableString.Invariant($"EXP/h {p.Rate:0} on {cell.Key.Map} (levels {cell.Key.Band}+) is {p.Rate / median:0.0}× the others' median {median:0}"));
            }
        }
    }

    /// <summary>
    /// Players whose pickups of an item are far over what everyone's rates expect from their kills (Poisson, upper tail).
    /// Rates from all solo stretches without an event, capped per install; expected from each of the player's stretches.
    /// </summary>
    internal IEnumerable<(string Install, string Reason)> DropOutliers(List<S> stretches)
    {
        var eligible = Cap(stretches.Where(s => s.R.Party == DropStretch.Solo && s.R.ExpMultiplier == 1).ToList());
        var result = DropRates.Build(eligible.Select(ToDrop), game.Vocabulary, EmptyTable);
        var rate = result.Monsters.SelectMany(m => m.Drops.Select(d => (m.Mob, d.Item, d.Rate)))
            .ToDictionary(x => (x.Mob, x.Item.ToLowerInvariant()), x => x.Rate);
        foreach (var player in eligible.GroupBy(s => s.Install).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var expected = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var observed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in player)
            {
                var named = s.R.Kills.Values.Sum();
                if (named == 0) continue;
                var scale = s.R.KillsRead / (double)named;
                var items = s.R.Drops.Select(d => d.Item).Append(DropRates.Mesos).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (var item in rate.Keys.Select(k => k.Item2).Distinct())
                {
                    var e = s.R.Kills.Sum(k => k.Value * scale * rate.GetValueOrDefault((k.Key, item)));
                    if (e > 0) expected[item] = expected.GetValueOrDefault(item) + e;
                }
                foreach (var d in s.R.Drops) observed[d.Item] = observed.GetValueOrDefault(d.Item) + d.Times;
                observed[DropRates.Mesos] = observed.GetValueOrDefault(DropRates.Mesos) + s.R.MesoDrops;
            }
            // p < 0.001 for the player as a whole: each of their items is tested at 0.001 / items (Bonferroni), or a
            // player with many items would be held for one lucky rare drop.
            var limit = _o.OutlierP / Math.Max(1, expected.Count);
            var worst = observed.Where(o => expected.ContainsKey(o.Key))
                .Select(o => (Item: o.Key, Obs: o.Value, Exp: expected[o.Key], P: Stats.PoissonAtLeast(o.Value, expected[o.Key])))
                .Where(x => x.P < limit && x.Obs >= _o.DropOutlierRatio * x.Exp)
                .OrderBy(x => x.P).ToList();
            if (worst.Count > 0)
                yield return (player.Key, FormattableString.Invariant($"picked up {worst[0].Item} {worst[0].Obs} times where everyone's rates expect {worst[0].Exp:0.#} ") +
                                          $"(p = {worst[0].P.ToString("0.##e+0", System.Globalization.CultureInfo.InvariantCulture)}; {worst.Count} item(s) like this)");
        }
    }

    private static readonly MapleTracker.Core.GameData.DropTable EmptyTable = new(new Dictionary<string, IReadOnlyList<string>>());

    private static DropStretch ToDrop(S s) => s.R.ToDropStretch("", "");

    // ── The 25% cap ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// At most <see cref="AggregateOptions.MaxShare"/> of each monster's kills from one install: an install's stretches,
    /// oldest first, are kept while none of its monsters goes over that share of all the kills of it (before the cap).
    /// </summary>
    internal List<S> Cap(List<S> stretches)
    {
        var total = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in stretches)
            foreach (var (mob, n) in s.R.Kills) total[mob] = total.GetValueOrDefault(mob) + n;
        var share = Share(stretches.Select(s => s.Install).Distinct().Count());
        var kept = new List<S>();
        foreach (var player in stretches.GroupBy(s => s.Install))
        {
            var mine = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var s in player.OrderBy(s => s.Day, StringComparer.Ordinal).ThenBy(s => s.R.Id, StringComparer.Ordinal))
            {
                if (s.R.Kills.Any(k => mine.GetValueOrDefault(k.Key) + k.Value > share * total[k.Key])) continue;
                foreach (var (mob, n) in s.R.Kills) mine[mob] = mine.GetValueOrDefault(mob) + n;
                kept.Add(s);
            }
        }
        return kept;
    }

    /// <summary>
    /// The share one install may have: <see cref="AggregateOptions.MaxShare"/>, but never less than an equal share (with
    /// fewer than 4 players 25% each can't be reached, and cutting everyone alike would change nothing but the totals).
    /// </summary>
    private double Share(int installs) => !_o.Cap ? 1 : Math.Max(_o.MaxShare, installs > 0 ? 1.0 / installs : 1);

    /// <summary>
    /// How much of each record counts under the cap on hours: an install's records, oldest first, count until it has
    /// <see cref="AggregateOptions.MaxShare"/> of the cell's hours (before the cap); the record crossing it counts in part.
    /// </summary>
    internal Dictionary<M, double> HourWeights(IReadOnlyList<M> records)
    {
        var cap = Share(records.Select(r => r.Install).Distinct().Count()) * records.Sum(r => r.Hours);
        var weights = new Dictionary<M, double>(ReferenceEqualityComparer.Instance);
        foreach (var player in records.GroupBy(r => r.Install))
        {
            var used = 0.0;
            foreach (var r in player.OrderBy(r => r.R.Day, StringComparer.Ordinal).ThenBy(r => r.R.Id, StringComparer.Ordinal))
            {
                var w = r.Hours <= 0 ? 0 : Math.Clamp((cap - used) / r.Hours, 0, 1);
                used += w * r.Hours;
                weights[r] = w;
            }
        }
        return weights;
    }

    // ── Cells ────────────────────────────────────────────────────────────────────────────────────────────────

    private bool Passes(int players, int days) => players >= _o.MinPlayers && days >= _o.MinDays;

    /// <summary>A cell's numbers, or null when it doesn't pass the threshold.</summary>
    private Cell? CellOf(IReadOnlyList<M> records)
    {
        var players = records.Select(r => r.Install).Distinct().Count();
        var days = records.Select(r => r.R.Day).Distinct().Count();
        if (!Passes(players, days)) return null;
        var w = HourWeights(records);
        var per = records.Where(r => w[r] > 0).GroupBy(r => r.Install).Select(g =>
        {
            var hours = g.Sum(r => w[r] * r.Hours);
            double Rate(Func<MapStatRecord, double> f) => g.Sum(r => w[r] * f(r.R)) / hours;
            // EXP from the bar's percentage (levels 57+, where the bar shows no number) counts too: without it those
            // levels would have no EXP/h at all. The cell says so when it is most of the hours.
            return (Install: g.Key, Hours: hours, ApproximateHours: g.Where(r => r.R.ExpApproximate).Sum(r => w[r] * r.Hours),
                Exp: (double?)Rate(r => r.Exp),
                Kills: Rate(r => r.Kills), Mesos: Rate(r => r.Mesos),
                Profit: Rate(r => r.Mesos + r.ItemsNpcValue - r.PotionCost), Potions: Rate(r => r.PotionCost));
        }).Where(p => p.Hours > 0).ToList();
        var exps = per.Where(p => p.Exp is not null).Select(p => p.Exp!.Value).ToList();
        var expHours = per.Where(p => p.Exp is not null).ToList();
        return new Cell(players, days, Stats.Round(per.Sum(p => p.Hours), 1),
            exps.Count >= _o.MinPlayers ? Range(exps) : null,
            exps.Count >= _o.MinPlayers && expHours.Sum(p => p.ApproximateHours) * 2 > expHours.Sum(p => p.Hours),
            Range(per.Select(p => p.Kills).ToList()), Range(per.Select(p => p.Mesos).ToList()),
            Range(per.Select(p => p.Profit).ToList()), Range(per.Select(p => p.Potions).ToList()));
    }

    private static Range3 Range(IReadOnlyList<double> values) =>
        new(Stats.Sig(Stats.Median(values), 3), Stats.Sig(Stats.Quantile(values, 0.25), 3), Stats.Sig(Stats.Quantile(values, 0.75), 3));

    private static object? R3(Range3? r) => r is null ? null : new { median = r.Median, low = r.Low, high = r.High };

    // ── The files ────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record MonsterRate(string Name, MonsterDropRates Rates, bool FullLoot, int Players, List<S> Basis);

    private AggregateOutput Build(string build, List<S> stretches, List<M> mapStats, Dictionary<string, List<string>> held,
        Dictionary<string, int> excluded, Dictionary<(string Kind, string Name), int> unknown, Dictionary<string, int> builds, int lineCount)
    {
        _stretches = stretches;
        _mapStats = mapStats;
        var at = _o.GeneratedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        var files = new Dictionary<string, object>(StringComparer.Ordinal);

        // Training rows: solo or party, no EXP event, level known.
        var training = mapStats.Where(m => m.R.Party is DropStretch.Solo or DropStretch.InParty && NoEvent(m.R) && m.R.LevelBand is not null).ToList();
        var rows = new List<(string Map, int Band, string Job, string Party, Cell Cell)>();
        foreach (var g in training.GroupBy(m => (m.R.Map, Band: m.R.LevelBand!.Value, m.R.Party)))
            foreach (var (job, records) in JobCuts(g.ToList()))
                if (CellOf(records) is { } cell) rows.Add((g.Key.Map, g.Key.Band, job, g.Key.Party, cell));

        // Drop rates.
        var monsters = MonsterRates(stretches);

        // Maps with enough players and days.
        var mapNames = stretches.Select(s => (s.R.Map, s.Install, s.Day)).Concat(mapStats.Select(m => (m.R.Map, m.Install, Day: m.R.Day)))
            .GroupBy(x => x.Map, StringComparer.Ordinal)
            .Where(g => Passes(g.Select(x => x.Install).Distinct().Count(), g.Select(x => x.Day).Distinct().Count()))
            .Select(g => g.Key).Concat(rows.Select(r => r.Map)).Distinct(StringComparer.Ordinal).ToList();
        var mapKeys = Keys.For(mapNames);

        // Monsters on those maps (killed or spawning there), and every monster with rates.
        var spawned = mapNames.ToDictionary(m => m, m => SpawnNames(m), StringComparer.Ordinal);
        var mobNames = monsters.Select(m => m.Name).Concat(spawned.Values.SelectMany(x => x))
            .Concat(stretches.Where(s => mapKeys.ContainsKey(s.R.Map)).SelectMany(s => s.R.Kills.Keys)).Distinct(StringComparer.Ordinal).ToList();
        var mobKeys = Keys.For(mobNames);

        // Map drops (per hour of solo play) before items, so their items get keys too.
        var mapDrops = mapNames.ToDictionary(m => m, MapDrops, StringComparer.Ordinal);
        var itemNames = monsters.SelectMany(m => Published(m)).Where(d => d.Rate.Item != DropRates.Mesos).Select(d => game.Item(d.Rate.Item)?.Name ?? d.Rate.Item)
            .Concat(mapDrops.Values.SelectMany(x => x).Select(d => d.Item)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var itemKeys = new Dictionary<string, string>(Keys.For(itemNames), StringComparer.OrdinalIgnoreCase);
        var mobIds = new HashSet<int>();
        var itemIds = new HashSet<int>();

        MobNumbers MobStats(string name, IEnumerable<int>? mapIds, out int? id)
        {
            var parts = GameIndex.MobsIn(name);
            var found = parts.Select(p => game.MobFor(p, mapIds)).ToList();
            id = parts.Length == 1 ? found[0]?.Id : null;
            if (id is { } i) mobIds.Add(i);
            var first = found[0];
            bool Same<T>(Func<MapleTracker.Core.GameData.GameMob, T> f) => found.All(x => x is not null && EqualityComparer<T>.Default.Equals(f(x), f(first!)));
            return new MobNumbers(
                first is not null && Same(x => x.Level) ? first.Level : null,
                first is not null && Same(x => x.MaxHp) ? first.MaxHp : null,
                first is not null && Same(x => x.Exp) ? first.Exp : null);
        }

        (int? Id, string? Category, long? Price) ItemInfo(string name)
        {
            var item = game.Item(name);
            if (item is null) return (null, null, null);
            itemIds.Add(item.Id);
            return (item.Id, item.Category.Length > 0 ? item.Category : null, game.ItemDetail(item.Id)?.NpcSellPrice);
        }

        string ItemName(string name) => game.Item(name)?.Name ?? name;

        // Kills per map per monster, for killShare.
        var killsOn = stretches.GroupBy(s => s.R.Map, StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => g.SelectMany(s => s.R.Kills).GroupBy(k => k.Key, StringComparer.Ordinal).ToDictionary(k => k.Key, k => (double)k.Sum(x => x.Value)),
            StringComparer.Ordinal);
        var mapIdsOf = mapNames.ToDictionary(m => m, m => game.MapsNamed(m).Select(i => i.Id).ToList(), StringComparer.Ordinal);
        string? Street(string map) => game.MapsNamed(map).Select(i => i.StreetName).FirstOrDefault(s => s.Length > 0);

        // ── maps/{key}.json ──
        foreach (var map in mapNames.OrderBy(m => mapKeys[m], StringComparer.Ordinal))
        {
            var kills = killsOn.GetValueOrDefault(map) ?? new Dictionary<string, double>();
            var total = kills.Values.Sum();
            var mobs = kills.Keys.Concat(spawned[map]).Distinct(StringComparer.Ordinal)
                .Select(n => (Name: n, Share: total > 0 ? kills.GetValueOrDefault(n) / total : 0))
                .OrderByDescending(x => x.Share).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
            var solo = training.Where(m => m.R.Map == map && m.R.Party == DropStretch.Solo).ToList();
            var byLevel = rows.Where(r => r.Map == map && r.Party == DropStretch.Solo && r.Job == "all").OrderBy(r => r.Band)
                .Select(r => new
                {
                    levelBand = r.Band, players = r.Cell.Players, hours = r.Cell.Hours, expPerHour = R3(r.Cell.Exp),
                    expApproximate = r.Cell.ExpApproximate, killsPerHour = R3(r.Cell.Kills), profitPerHour = R3(r.Cell.Profit),
                    potionCostPerHour = R3(r.Cell.Potions),
                }).ToList();
            var byJob = solo.Where(m => m.Job is not null).GroupBy(m => m.Job!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (Job: g.Key, Cell: CellOf(g.ToList()))).Where(x => x.Cell is not null)
                .Select(x => new { job = x.Job, players = x.Cell!.Players, hours = x.Cell.Hours, expPerHour = R3(x.Cell.Exp) }).ToList();
            var here = stretches.Where(s => s.R.Map == map).Select(s => (s.Install, s.Day)).Concat(mapStats.Where(m => m.R.Map == map).Select(m => (m.Install, Day: m.R.Day))).ToList();
            files[$"maps/{mapKeys[map]}.json"] = new
            {
                generatedAt = at, gameData = build, key = mapKeys[map], name = map, street = Street(map), ids = mapIdsOf[map],
                players = here.Select(x => x.Install).Distinct().Count(),
                hours = Stats.Round(mapStats.Where(m => m.R.Map == map).Sum(m => m.Hours), 1),
                monsters = mobs.Select(x =>
                {
                    var st = MobStats(x.Name, mapIdsOf[map], out var id);
                    return Merge(new { key = mobKeys[x.Name], name = x.Name, id }, st, new { killShare = Stats.Round(x.Share, 2) });
                }).ToList(),
                byLevel, byJob,
                party = PartySummary(map, rows, training),
                drops = mapDrops[map].Select(d =>
                {
                    var (id, _, price) = ItemInfo(d.Item);
                    return new { item = itemKeys[d.Item], name = ItemName(d.Item), id, perHour = Stats.Sig(d.PerHour, 3), perKill = Stats.Sig(d.PerKill, 2), npcPrice = price, players = d.Players };
                }).ToList(),
            };
        }

        // ── training.json ──
        files["training.json"] = new
        {
            generatedAt = at, gameData = build,
            maps = rows.Select(r => r.Map).Distinct(StringComparer.Ordinal).OrderBy(m => mapKeys[m], StringComparer.Ordinal).ToDictionary(m => mapKeys[m], m => (object)new
            {
                name = m, street = Street(m),
                monsters = (killsOn.GetValueOrDefault(m)?.OrderByDescending(k => k.Value).Select(k => k.Key) ?? []).Concat(spawned[m])
                    .Distinct(StringComparer.Ordinal).Select(n => mobKeys[n]).ToList(),
            }),
            rows = rows.OrderBy(r => mapKeys[r.Map], StringComparer.Ordinal).ThenBy(r => r.Band).ThenBy(r => JobOrder(r.Job)).ThenBy(r => r.Party, StringComparer.Ordinal)
                .Select(r => new
                {
                    map = mapKeys[r.Map], levelBand = r.Band, job = r.Job, party = r.Party, players = r.Cell.Players, days = r.Cell.Days,
                    hours = r.Cell.Hours, expPerHour = R3(r.Cell.Exp), expApproximate = r.Cell.ExpApproximate,
                    killsPerHour = R3(r.Cell.Kills), mesosPerHour = R3(r.Cell.Mesos),
                    profitPerHour = R3(r.Cell.Profit), potionCostPerHour = R3(r.Cell.Potions),
                }).ToList(),
        };

        // ── monsters/{key}.json, monsters.json, drop-rates.json ──
        var monsterList = new List<object>();
        var appRates = new Dictionary<string, object>(StringComparer.Ordinal);
        var itemMonsters = new Dictionary<string, List<(string Mob, DropRate Rate, int Players, double Kills)>>(StringComparer.OrdinalIgnoreCase);
        var mobIdOf = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var m in monsters.OrderBy(m => mobKeys[m.Name], StringComparer.Ordinal))
        {
            var key = mobKeys[m.Name];
            var drops = Published(m).ToList();
            var killedOn = m.Basis.Where(s => s.R.Kills.ContainsKey(m.Name)).Select(s => s.R.Map).Distinct(StringComparer.Ordinal)
                .SelectMany(map => mapIdsOf.GetValueOrDefault(map) ?? game.MapsNamed(map).Select(i => i.Id).ToList()).ToList();
            var st = MobStats(m.Name, killedOn, out var id);
            mobIdOf[m.Name] = id;
            var mesoRate = m.Rates.Drops.FirstOrDefault(d => d.Item == DropRates.Mesos);
            var mesoAverage = MesoAverage(m);
            var mesoPerKill = mesoRate is null ? 0 : mesoRate.Rate * mesoAverage;
            var itemDrops = drops.Where(d => d.Rate.Item != DropRates.Mesos).ToList();
            var value = mesoPerKill + itemDrops.Sum(d => d.Rate.Rate * d.Quantity * (ItemInfo(d.Rate.Item).Price ?? 0));
            var totalKills = stretches.Sum(s => s.R.Kills.GetValueOrDefault(m.Name));
            var mapsOf = stretches.Where(s => s.R.Kills.ContainsKey(m.Name)).GroupBy(s => s.R.Map, StringComparer.Ordinal)
                .Select(g => (Map: g.Key, Share: g.Sum(s => (double)s.R.Kills[m.Name]) / totalKills))
                .Where(x => mapKeys.ContainsKey(x.Map)).OrderByDescending(x => x.Share).ThenBy(x => x.Map, StringComparer.Ordinal).ToList();
            files[$"monsters/{key}.json"] = Merge(
                new { generatedAt = at, gameData = build, key, name = m.Name, id }, st,
                new
                {
                    kills = (long)Math.Round(m.Rates.Kills), players = m.Players, fullLoot = m.FullLoot,
                    mesos = mesoRate is null || !drops.Any(d => d.Rate.Item == DropRates.Mesos) ? null : (object)new
                    {
                        oneIn = Stats.Sig(1 / mesoRate.Rate, 2), average = Math.Round(mesoAverage), perKill = Math.Round(mesoPerKill),
                    },
                    valuePerKill = Math.Round(value),
                    drops = itemDrops.Select(d =>
                    {
                        var (iid, _, price) = ItemInfo(d.Rate.Item);
                        var (oneIn, low, high) = OneIn(d.Rate);
                        return new
                        {
                            item = itemKeys[d.Rate.Item], name = ItemName(d.Rate.Item), id = iid, oneIn, low, high,
                            drops = (long)Math.Round(d.Rate.Drops), players = d.Players, shared = d.Rate.Shared, npcPrice = price,
                            averageQuantity = Stats.Round(d.Quantity, 2),
                        };
                    }).ToList(),
                    maps = mapsOf.Select(x => new { map = mapKeys[x.Map], name = x.Map, killShare = Stats.Round(x.Share, 2) }).ToList(),
                });
            monsterList.Add(Merge(new { key, name = m.Name, id }, st, new
            {
                kills = (long)Math.Round(m.Rates.Kills), players = m.Players, maps = mapsOf.Select(x => mapKeys[x.Map]).ToList(),
                topDrops = itemDrops.Take(3).Select(d => new { item = itemKeys[d.Rate.Item], name = ItemName(d.Rate.Item), oneIn = OneIn(d.Rate).OneIn }).ToList(),
            }));
            appRates[m.Name] = new
            {
                kills = (long)Math.Round(m.Rates.Kills),
                players = m.Players,
                fullLoot = m.FullLoot,
                drops = drops.Select(d => new object[] { d.Rate.Item, Stats.Sig(d.Rate.Rate, 3), Stats.Sig(d.Rate.Low, 3), Stats.Sig(d.Rate.High, 3) }).ToList(),
            };
            foreach (var d in itemDrops)
            {
                if (!itemMonsters.TryGetValue(d.Rate.Item, out var l)) itemMonsters[d.Rate.Item] = l = [];
                l.Add((m.Name, d.Rate, d.Players, m.Rates.Kills));
            }
        }
        files["monsters.json"] = new { generatedAt = at, gameData = build, monsters = monsterList };
        files["drop-rates.json"] = new { generatedAt = at, gameData = build, monsters = appRates };

        // ── items.json, items/{key}.json ──
        var itemList = new List<object>();
        foreach (var item in itemNames.OrderBy(i => itemKeys[i], StringComparer.Ordinal))
        {
            var key = itemKeys[item];
            var (id, category, price) = ItemInfo(item);
            var from = (itemMonsters.GetValueOrDefault(item) ?? []).OrderByDescending(x => x.Rate.Rate).ThenBy(x => x.Mob, StringComparer.Ordinal).ToList();
            var onMaps = mapDrops.SelectMany(kv => kv.Value.Where(d => string.Equals(d.Item, item, StringComparison.OrdinalIgnoreCase))
                    .Select(d => (Map: kv.Key, Drop: d)))
                .OrderByDescending(x => x.Drop.PerHour).ThenBy(x => x.Map, StringComparer.Ordinal).ToList();
            files[$"items/{key}.json"] = new
            {
                generatedAt = at, gameData = build, key, name = ItemName(item), id, category, npcPrice = price,
                monsters = from.Select(x =>
                {
                    var (oneIn, low, high) = OneIn(x.Rate);
                    var st = MobStats(x.Mob, null, out var any);
                    return new { monster = mobKeys[x.Mob], name = x.Mob, id = mobIdOf.GetValueOrDefault(x.Mob, any), level = st.Level, oneIn, low, high, kills = (long)Math.Round(x.Kills), players = x.Players };
                }).ToList(),
                maps = onMaps.Select(x => new { map = mapKeys[x.Map], name = x.Map, perHour = Stats.Sig(x.Drop.PerHour, 3), players = x.Drop.Players, hours = Stats.Round(x.Drop.Hours, 1) }).ToList(),
            };
            itemList.Add(new
            {
                key, name = ItemName(item), id, category, npcPrice = price, monsters = from.Count,
                bestOneIn = from.Count > 0 ? OneIn(from[0].Rate).OneIn : (double?)null,
            });
        }
        files["items.json"] = new { generatedAt = at, gameData = build, items = itemList };

        // ── meta.json ──
        var jobsWithData = rows.Select(r => r.Job).Where(j => Jobs.Find(j) is not null).Distinct().Select(j => Jobs.Find(j)!)
            .OrderBy(j => JobOrder(j.Key)).ToList();
        files["meta.json"] = new
        {
            generatedAt = at, gameData = build, schema = 1, licence = "CC BY 4.0", profile = _o.Profile,
            minPlayers = _o.MinPlayers, minDays = _o.MinDays, thinPlayers = _o.ThinPlayers, newInstallDays = _o.NewInstallDays,
            holdOutliers = _o.HoldOutliers, maxShare = _o.Cap ? _o.MaxShare : (double?)null,
            totals = new
            {
                players = stretches.Select(s => s.Install).Concat(mapStats.Select(m => m.Install)).Distinct().Count(),
                hours = Stats.Round(mapStats.Sum(m => m.Hours), 1),
                kills = mapStats.Sum(m => m.R.Kills),
                stretches = stretches.Count,
                days = stretches.Select(s => s.Day).Concat(mapStats.Select(m => m.R.Day)).Distinct().Count(),
            },
            levelBands = rows.Select(r => r.Band).Distinct().Order().ToList(),
            jobs = jobsWithData.Select(j => new { key = j.Key, name = j.Name, group = j.Group, tier = j.Tier }).ToList(),
            groups = Jobs.Groups.Where(g => jobsWithData.Any(j => j.Group == g.Key)).Select(g => new { key = g.Key, name = g.Name }).ToList(),
            expTable = ExpTableList,
        };

        var report = new
        {
            generatedAt = at, gameData = build, lines = lineCount, builds,
            used = new { stretches = stretches.Count, mapStats = mapStats.Count },
            excluded,
            unknownNames = unknown.OrderByDescending(u => u.Value).Select(u => new UnknownName(u.Key.Kind, u.Key.Name, u.Value)).ToList(),
            rows = rows.Count, maps = mapNames.Count, monsters = monsters.Count, items = itemNames.Count,
        };
        var heldList = held.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => new HeldInstall(h.Key, h.Value, _o.HoldOutliers)).ToList();
        return new AggregateOutput(build, files, heldList, report, mobIds, itemIds);
    }

    /// <summary>EXP from each level to the next (Core's <see cref="ExpTable"/>): index 0 is level 1 → 2 (CONTRACT §4.1).</summary>
    internal static readonly IReadOnlyList<long> ExpTableList =
        Enumerable.Range(1, ExpTable.MaxLevel - 1).Select(l => ExpTable.ToNext(l)!.Value).ToList();

    /// <summary>
    /// Party against solo on one map (CONTRACT §4.3): per level band where both the party and the solo cell of all jobs
    /// have EXP an hour, party median ÷ solo median; the mean of those weighted by the party hours. Null without such a band.
    /// </summary>
    private static object? PartySummary(string map, List<(string Map, int Band, string Job, string Party, Cell Cell)> rows, List<M> training)
    {
        var pairs = rows.Where(r => r.Map == map && r.Job == "all" && r.Party == DropStretch.InParty && r.Cell.Exp is { Median: > 0 })
            .Select(p => (Party: p, Solo: rows.FirstOrDefault(s => s.Map == map && s.Job == "all" && s.Party == DropStretch.Solo && s.Band == p.Band)))
            .Where(x => x.Solo.Cell?.Exp is { Median: > 0 })
            .OrderBy(x => x.Party.Band).ToList();
        if (pairs.Count == 0) return null;
        var hours = pairs.Sum(x => x.Party.Cell.Hours);
        var ratio = hours > 0
            ? pairs.Sum(x => x.Party.Cell.Hours * x.Party.Cell.Exp!.Median / x.Solo.Cell.Exp!.Median) / hours
            : pairs.Average(x => x.Party.Cell.Exp!.Median / x.Solo.Cell.Exp!.Median);
        var bands = pairs.Select(x => x.Party.Band).ToHashSet();
        var players = training.Where(m => m.R.Map == map && m.R.Party == DropStretch.InParty && bands.Contains(m.R.LevelBand!.Value))
            .Select(m => m.Install).Distinct().Count();
        return new { ratio = Stats.Sig(ratio, 2), players, hours = Stats.Round(hours, 1), levelBands = bands.Order().ToList() };
    }

    /// <summary>"all", then each group, then each job, with the records of each (job null only under "all").</summary>
    private static IEnumerable<(string Job, List<M> Records)> JobCuts(List<M> records)
    {
        yield return ("all", records);
        foreach (var g in records.Where(r => Jobs.Find(r.Job)?.Group is not null).GroupBy(r => Jobs.Find(r.Job)!.Group!).OrderBy(g => g.Key, StringComparer.Ordinal))
            yield return (g.Key, g.ToList());
        foreach (var g in records.Where(r => Jobs.Find(r.Job) is not null).GroupBy(r => r.Job!).OrderBy(g => JobOrder(g.Key)))
            yield return (g.Key, g.ToList());
    }

    /// <summary>"all" first, then the groups, then the jobs, each in the contract's order.</summary>
    private static int JobOrder(string job)
    {
        if (job == "all") return 0;
        var g = Jobs.Groups.ToList().FindIndex(x => x.Key == job);
        if (g >= 0) return 1 + g;
        var j = Jobs.All.ToList().FindIndex(x => x.Key == job);
        return j >= 0 ? 100 + j : 1000;
    }

    private IReadOnlyList<string> SpawnNames(string map) =>
        game.MapsNamed(map).SelectMany(i => game.MapSpawns(i.Id)?.Keys ?? [])
            .Where(id => !game.IsBoss(id)).Select(id => game.Mobs.FirstOrDefault(m => m.Id == id)?.Name).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToList();

    // ── Drop rates ───────────────────────────────────────────────────────────────────────────────────────────

    private sealed record PublishedDrop(DropRate Rate, int Players, double Quantity);

    private IEnumerable<PublishedDrop> Published(MonsterRate m)
    {
        foreach (var d in m.Rates.Drops)
        {
            // A range reaching 0 can't be told from "doesn't drop it" (on maps with several monsters, the others may
            // explain every one): not shown as a fact.
            if (d.Low <= 0) continue;
            var with = m.Basis.Where(s => s.R.Kills.ContainsKey(m.Name) &&
                                          (d.Item == DropRates.Mesos ? s.R.MesoDrops > 0 : s.R.Drops.Any(x => string.Equals(x.Item, d.Item, StringComparison.OrdinalIgnoreCase))))
                .ToList();
            var players = with.Select(s => s.Install).Distinct().Count();
            if (!Passes(players, with.Select(s => s.Day).Distinct().Count())) continue;
            var entries = with.SelectMany(s => s.R.Drops.Where(x => string.Equals(x.Item, d.Item, StringComparison.OrdinalIgnoreCase))).ToList();
            var quantity = entries.Count > 0 ? entries.Sum(x => (double)x.Quantity) / entries.Sum(x => x.Times) : 1;
            yield return new PublishedDrop(d, players, quantity);
        }
    }

    /// <summary>Per monster: rates from its full-loot stretches when those pass the threshold, else from all its solo ones.</summary>
    private List<MonsterRate> MonsterRates(List<S> stretches)
    {
        var all = Cap(stretches.Where(s => s.R.Party == DropStretch.Solo && s.R.ExpMultiplier == 1).ToList());
        var full = all.Where(s => s.R.FullLoot).ToList();
        var fromAll = DropRates.Build(all.Select(ToDrop), game.Vocabulary, EmptyTable).Monsters.ToDictionary(m => m.Mob, StringComparer.Ordinal);
        var fromFull = DropRates.Build(full.Select(ToDrop), game.Vocabulary, EmptyTable).Monsters.ToDictionary(m => m.Mob, StringComparer.Ordinal);
        var result = new List<MonsterRate>();
        foreach (var (mob, rates) in fromAll.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            var fullBasis = full.Where(s => s.R.Kills.ContainsKey(mob)).ToList();
            if (fromFull.TryGetValue(mob, out var fr) && PassesBasis(fullBasis))
            {
                result.Add(new MonsterRate(mob, fr, true, fullBasis.Select(s => s.Install).Distinct().Count(), full));
                continue;
            }
            var basis = all.Where(s => s.R.Kills.ContainsKey(mob)).ToList();
            if (PassesBasis(basis)) result.Add(new MonsterRate(mob, rates, false, basis.Select(s => s.Install).Distinct().Count(), all));
        }
        return result;
    }

    private bool PassesBasis(List<S> basis) => Passes(basis.Select(s => s.Install).Distinct().Count(), basis.Select(s => s.Day).Distinct().Count());

    /// <summary>Mesos per meso drop: from stretches with only this monster when there are any, else every stretch with it.</summary>
    private static double MesoAverage(MonsterRate m)
    {
        var with = m.Basis.Where(s => s.R.Kills.ContainsKey(m.Name) && s.R.MesoDrops > 0).ToList();
        var alone = with.Where(s => s.R.Kills.Count == 1).ToList();
        var use = alone.Count > 0 ? alone : with;
        var drops = use.Sum(s => s.R.MesoDrops);
        return drops > 0 ? use.Sum(s => (double)s.R.Mesos) / drops : 0;
    }

    /// <summary>A rate as "1 in N" with its 95% range: low is the more frequent end (the smaller N); high null when the rate may be 0.</summary>
    internal static (double OneIn, double Low, double? High) OneIn(DropRate r) =>
        (Stats.Sig(1 / r.Rate, 2), Stats.Sig(1 / r.High, 2), r.Low > 0 ? Stats.Sig(1 / r.Low, 2) : null);

    private sealed record MapDrop(string Item, double PerKill, double PerHour, int Players, double Hours);

    /// <summary>Items picked up on a map: per kill over its solo stretches (no event), per hour by its solo kills an hour.</summary>
    private List<MapDrop> MapDrops(string map)
    {
        var solo = _stretches.Where(s => s.R.Map == map && s.R.Party == DropStretch.Solo && s.R.ExpMultiplier == 1).ToList();
        var kills = solo.Sum(s => (double)s.R.KillsRead);
        var stats = _mapStats.Where(m => m.R.Map == map && m.R.Party == DropStretch.Solo && NoEvent(m.R)).ToList();
        var hours = stats.Sum(m => m.Hours);
        if (kills <= 0 || hours <= 0) return [];
        var killsPerHour = stats.Sum(m => (double)m.R.Kills) / hours;
        return solo.SelectMany(s => s.R.Drops.Select(d => (S: s, D: d))).GroupBy(x => x.D.Item, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Item: game.Item(g.Key)?.Name ?? g.Key, Times: g.Sum(x => (double)x.D.Times),
                Players: g.Select(x => x.S.Install).Distinct().Count(), Days: g.Select(x => x.S.Day).Distinct().Count()))
            .Where(x => Passes(x.Players, x.Days))
            .Select(x => new MapDrop(x.Item, x.Times / kills, x.Times / kills * killsPerHour, x.Players, hours))
            .OrderByDescending(d => d.PerHour).ThenBy(d => d.Item, StringComparer.Ordinal).ToList();
    }

    private List<S> _stretches = [];
    private List<M> _mapStats = [];

    private sealed record MobNumbers(int? Level, long? Hp, long? Exp);

    private static object Merge(params object[] parts)
    {
        var o = new System.Text.Json.Nodes.JsonObject();
        foreach (var part in parts)
        {
            var node = JsonSerializer.SerializeToNode(part, Json.Options)!.AsObject();
            foreach (var (k, v) in node.ToList())
            {
                node.Remove(k);
                o[k] = v;
            }
        }
        return o;
    }
}
