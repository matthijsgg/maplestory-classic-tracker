using System.Text.Json.Nodes;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Aggregate;

public sealed record DummyOptions
{
    public int Installs { get; init; } = 80;
    public int Days { get; init; } = 30;
    public int Seed { get; init; } = 1;

    /// <summary>The last day played. With the same seed and game data, the same end day gives the same files.</summary>
    public DateOnly EndDay { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow);

    public int MaxMaps { get; init; } = 25;
    public string Tracker { get; init; } = "0.5.0";
}

public sealed record DummyResult(IReadOnlyList<string> Contributions, JsonObject Truth);

/// <summary>
/// Fake players for building the shared-data layers before there are real ones (CONTRACT §5). Real map, monster and
/// item names, levels and EXP from the game data; kills per hour from the job, the level and the map; drops drawn from a
/// hidden table of true rates, written to truth.json with the special cases the server and aggregator must handle.
/// Deterministic for a seed, an end day and the same game data.
/// </summary>
public sealed class DummyGenerator
{
    /// <summary>
    /// Training maps to try first, low to high. Only names: everything about them (monsters, levels) comes from the game
    /// data. With other game data (tests), every map in its list is a candidate.
    /// </summary>
    private static readonly string[] PreferredMaps =
    [
        "Snail Hunting Ground I", "Hunting Ground Middle of the Forest I", "Henesys Hunting Ground I", "The Pig Beach",
        "Henesys Hunting Ground II", "Kerning City Middle Forest I", "The Road to the Dungeon", "Line 1 <Area 1>",
        "The Blue Mushroom Forest", "West Rocky Mountain I", "Tree Dungeon, Forest Up North I", "Sleepy Dungeon I",
        "Excavation Site I", "Ant Tunnel I", "Land of Wild Boar", "The Swamp of Despair I", "The Cave of Evil Eye I",
        "Monkey Forest I", "The Burnt Land I", "Lorang Lorang", "Golem's Temple I", "Lorang and Clang", "Remains <Tomb> I",
        "Drake Hunting Ground", "Wild Kargo's Area", "Drake's Meal Table", "Sanctuary Entrance I", "Golem's Temple III",
        "Remains <Tomb> III", "Dangerous Croko I", "The Tunnel That Lost Light I", "Deep Ant Tunnel I", "Perilous Descent I",
        "Decayed Tunnel I", "B1 <Area 1>",
    ];

    private static readonly string[][] Paths =
    [
        ["swordsman", "fighter"], ["swordsman", "page"], ["swordsman", "spearman"],
        ["magician", "fp-wizard"], ["magician", "il-wizard"], ["magician", "cleric"],
        ["archer", "hunter"], ["archer", "crossbowman"],
        ["rogue", "assassin"], ["rogue", "bandit"],
    ];

    private static readonly Dictionary<string, double> JobFactor = new()
    {
        ["beginner"] = 0.45, ["swordsman"] = 0.95, ["fighter"] = 1.1, ["page"] = 1.05, ["spearman"] = 1.15,
        ["magician"] = 0.85, ["fp-wizard"] = 1.25, ["il-wizard"] = 1.2, ["cleric"] = 0.9,
        ["archer"] = 1.0, ["hunter"] = 1.15, ["crossbowman"] = 1.1, ["rogue"] = 1.0, ["assassin"] = 1.2, ["bandit"] = 1.05,
    };

    private const double MissRate = 0.03, UnnamedRate = 0.01, EventMultiplier = 2, PartyExpShare = 0.55,
        PartyPickup = 0.45, CheatDrops = 10, CheatExp = 4;

    private readonly GameIndex _game;
    private readonly DummyOptions _o;
    private readonly Random _rng;
    private readonly TextWriter? _log;

    public DummyGenerator(GameIndex game, DummyOptions options, TextWriter? log = null)
    {
        _game = game;
        _o = options;
        _rng = new Random(options.Seed);
        _log = log;
    }

    private sealed record Mob(string Name, int Id, int Level, long Exp);

    /// <param name="Spawns">Spawn points per monster.</param>
    private sealed record MapPlan(string Name, string Key, List<(Mob Mob, double Share)> Mobs, double Level, double Density)
    {
        public double ExpPerKill => Mobs.Sum(m => m.Share * m.Mob.Exp);
    }

    private sealed record TrueDrop(string Item, double Rate, string Category, long Price);

    private sealed class Install
    {
        public string Id = "", Secret = "";
        public bool JobNull, FullLooter;
        public string[] Path = [];
        public double Level; // fractional: the part of the way to the next level
        public double Skill, PlayChance, Hours, PartyChance;
        public int FirstDay, LastDay;
        public MapPlan? Favorite;
        public string Role = "";
    }

    public DummyResult Generate()
    {
        var maps = PickMaps();
        if (maps.Count == 0) throw new InvalidOperationException("No map with monsters of known EXP in the game data.");
        _log?.WriteLine($"Maps: {maps.Count}, monsters {maps.SelectMany(m => m.Mobs).Select(m => m.Mob.Name).Distinct().Count()}, " +
                        $"levels {maps.Min(m => m.Level):0}–{maps.Max(m => m.Level):0}");
        var table = TrueRates(maps);
        var installs = MakeInstalls();
        var eventDays = Enumerable.Range(_o.Days - 10, 3).Where(d => d >= 0).ToHashSet();
        var start = _o.EndDay.AddDays(-(_o.Days - 1));
        var uploads = new List<(int Day, int Order, Upload Upload)>();
        var truthExp = new Dictionary<string, List<double>>();
        int partyRecords = 0, eventRecords = 0, jobNullRecords = 0, order = 0;

        foreach (var inst in installs)
        {
            for (var d = inst.FirstDay; d <= inst.LastDay; d++)
            {
                var oneDay = inst.Role == "oneDay";
                if (!oneDay && _rng.NextDouble() > inst.PlayChance) continue;
                var sessions = oneDay ? 2 : _rng.NextDouble() < 0.3 ? 2 : 1;
                for (var s = 0; s < sessions; s++)
                {
                    var session = Hex(32);
                    var day = Days.Format(start.AddDays(d));
                    var job = JobAt(inst, (int)inst.Level);
                    var upload = new Upload
                    {
                        Install = inst.Id, Tracker = _o.Tracker, GameData = _game.Version, Job = inst.JobNull ? null : job, Secret = inst.Secret,
                    };
                    var minutesLeft = Math.Clamp(inst.Hours / sessions * 60 * (0.6 + 0.8 * _rng.NextDouble()), 15, 280);
                    var segments = _rng.NextDouble() < 0.3 ? 2 : 1;
                    var party = _rng.NextDouble() < inst.PartyChance;
                    var stretchNo = 0;
                    for (var g = 0; g < segments; g++)
                    {
                        var minutes = Math.Round(minutesLeft / (segments - g) * (segments > 1 ? 0.7 + 0.6 * _rng.NextDouble() : 1), 1);
                        minutes = Math.Max(5, Math.Min(minutes, minutesLeft));
                        minutesLeft -= minutes;
                        var level = (int)inst.Level;
                        job = JobAt(inst, level);
                        var map = ChooseMap(maps, inst, level, job);
                        var mult = eventDays.Contains(d) ? EventMultiplier : 1;
                        var (stretches, stat, exp) = Play(inst, map, table, level, job, minutes, party, mult, day, session, ref stretchNo, g);
                        upload.Stretches.AddRange(stretches);
                        upload.Maps.Add(stat);
                        if (party) partyRecords += stretches.Count + 1;
                        if (mult != 1) eventRecords += stretches.Count + 1;
                        if (inst.JobNull) jobNullRecords += stretches.Count + 1;
                        if (!party && !inst.JobNull && inst.Role == "")
                        {
                            var cell = $"{map.Key}|{Days.Band(level)}|{job}";
                            if (!truthExp.ContainsKey(cell)) truthExp[cell] = [];
                            truthExp[cell].Add(KillsPerHour(map, Days.Band(level) + 2, job, 1) * map.ExpPerKill);
                        }
                        LevelUp(inst, exp);
                    }
                    uploads.Add((d, order++, upload));
                }
            }
        }

        var cases = new JsonObject();
        var lines = uploads.OrderBy(u => u.Day).ThenBy(u => u.Order).Select(u => u.Upload).ToList();
        // The planted cases (two cheaters, a one-day install, duplicates, refused records) need installs 3, 7 and 11 and
        // enough uploads around them; a small pool (a few friends) is made without them.
        if (installs.Any(i => i.Role == "oneDay")) AddSpecialCases(lines, installs, maps, table, start, cases);
        else Console.Error.WriteLine($"{installs.Count} installs: too few for the planted special cases (needs 12), made without them.");
        cases["party"] = new JsonObject { ["records"] = partyRecords };
        cases["event"] = new JsonObject
        {
            ["days"] = new JsonArray(eventDays.Order().Select(d => (JsonNode)Days.Format(start.AddDays(d))).ToArray()),
            ["multiplier"] = EventMultiplier, ["records"] = eventRecords,
        };
        cases["jobNull"] = new JsonObject
        {
            ["installs"] = new JsonArray(installs.Where(i => i.JobNull).Select(i => (JsonNode)i.Id).ToArray()), ["records"] = jobNullRecords,
        };

        var contributions = new List<string>();
        foreach (var u in lines) contributions.Add(Json.Write(u));
        // Duplicates: five uploads sent twice (a retry after a lost answer).
        var dupes = new JsonArray();
        var dupeCount = 0;
        foreach (var at in Enumerable.Range(0, 5).Select(_ => _rng.Next(contributions.Count / 2)).Distinct())
        {
            contributions.Add(contributions[at]);
            dupeCount++;
            foreach (var r in lines[at].Stretches) dupes.Add(r.Id);
            foreach (var r in lines[at].Maps) dupes.Add(r.Id);
        }
        cases["duplicates"] = new JsonObject { ["uploads"] = dupeCount, ["records"] = dupes };
        // An upload with a field the contract doesn't have: refused whole (400, unknown field).
        var unknownField = lines.First(l => l.Stretches.Count > 0);
        var withField = JsonNode.Parse(Json.Write(unknownField with { Stretches = [unknownField.Stretches[0] with { Id = Hex(32) + "-0" }], Maps = [] }))!.AsObject();
        withField["stretches"]![0]!.AsObject()["lootFilter"] = true;
        contributions.Add(withField.ToJsonString());
        cases["refusedUploads"] = new JsonArray(new JsonObject
        {
            ["install"] = unknownField.Install, ["status"] = 400, ["reason"] = "unknown field 'lootFilter'",
            ["records"] = new JsonArray((JsonNode)withField["stretches"]![0]!["id"]!.GetValue<string>()),
        });

        var truth = new JsonObject
        {
            ["seed"] = _o.Seed, ["endDay"] = Days.Format(_o.EndDay), ["days"] = _o.Days, ["installs"] = _o.Installs, ["gameData"] = _game.Version,
            ["drops"] = new JsonObject(table.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => KeyValuePair.Create(t.Key,
                (JsonNode?)new JsonObject(t.Value.Select(d => KeyValuePair.Create(d.Item, (JsonNode?)Stats.Sig(d.Rate, 4))))))),
            ["expPerHour"] = new JsonObject(truthExp.OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => KeyValuePair.Create(t.Key, (JsonNode?)Math.Round(t.Value.Average())))),
            ["maps"] = new JsonArray(maps.Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Name, ["key"] = m.Key, ["level"] = Math.Round(m.Level, 1),
                ["monsters"] = new JsonObject(m.Mobs.Select(x => KeyValuePair.Create(x.Mob.Name, (JsonNode?)Math.Round(x.Share, 3)))),
            }).ToArray()),
            ["cases"] = cases,
        };
        return new DummyResult(contributions, truth);
    }

    // ── Maps and monsters ────────────────────────────────────────────────────────────────────────────────────

    private List<MapPlan> PickMaps()
    {
        var names = PreferredMaps.Where(_game.IsMap).ToList();
        if (names.Count < 3) names = _game.Maps.Select(m => m.Name).Distinct(StringComparer.Ordinal).ToList();
        var keys = Keys.For(names);
        var result = new List<MapPlan>();
        foreach (var name in names)
        {
            var info = _game.MapsNamed(name)[0];
            if (_game.MapSpawns(info.Id) is not { Count: > 0 } spawns) continue;
            var mobs = new List<(Mob, int)>();
            foreach (var (id, count) in spawns.OrderByDescending(s => s.Value).ThenBy(s => s.Key))
            {
                if (_game.IsBoss(id) || _game.MobDetail(id) is not { Exp: > 0, Level: <= 70 } d) continue;
                // Two monsters giving the same EXP would be one "X or Y" to the tracker: keep the more common.
                if (mobs.Any(m => m.Item1.Exp == d.Exp || m.Item1.Name == d.Name)) continue;
                mobs.Add((new Mob(d.Name, d.Id, d.Level, d.Exp), count));
            }
            var total = (double)mobs.Sum(m => m.Item2);
            mobs = mobs.Where(m => m.Item2 / total >= 0.08).Take(4).ToList();
            if (mobs.Count == 0) continue;
            total = mobs.Sum(m => m.Item2);
            var shares = mobs.Select(m => (m.Item1, m.Item2 / total)).ToList();
            var level = shares.Sum(m => m.Item1.Level * m.Item2);
            var density = Math.Clamp(spawns.Values.Sum() * 30.0, 350, 1100);
            result.Add(new MapPlan(name, keys[name], shares, level, density));
        }
        // As many as asked for, spread over the levels.
        result = result.OrderBy(m => m.Level).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
        if (result.Count <= _o.MaxMaps) return result;
        return Enumerable.Range(0, _o.MaxMaps).Select(i => result[(int)Math.Round(i * (result.Count - 1.0) / (_o.MaxMaps - 1))]).Distinct().ToList();
    }

    /// <summary>The hidden true drop table: per monster its own Etc items, mesos, a few potions, equips and ores.</summary>
    private Dictionary<string, List<TrueDrop>> TrueRates(List<MapPlan> maps)
    {
        var mobs = maps.SelectMany(m => m.Mobs).Select(m => m.Mob).DistinctBy(m => m.Name).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        var drops = _game.Items.Where(i => i.CanDrop).ToList();
        var etcOwners = drops.Where(i => i.Category == "Etc")
            .Select(i => (Item: i, Owner: _game.Vocabulary.NamedAfter(i.Name)))
            .Where(x => x.Owner is not null).ToLookup(x => x.Owner!, x => x.Item);
        var equips = drops.Where(i => i.Category == "Equip" && _game.RequiredLevel(i.Id) is > 0).OrderBy(i => i.Id).ToList();
        var ores = drops.Where(i => i.Category == "Etc" && i.Name.EndsWith(" Ore", StringComparison.Ordinal)).OrderBy(i => i.Id).ToList();
        var table = new Dictionary<string, List<TrueDrop>>(StringComparer.Ordinal);
        foreach (var mob in mobs)
        {
            var list = new List<TrueDrop> { new(DropRates.Mesos, Range(0.55, 0.75), "Mesos", 0) };
            var own = etcOwners[GameIndex.LooseKey(mob.Name)].OrderBy(i => i.Name.Length).ThenBy(i => i.Id).Take(2).ToList();
            for (var k = 0; k < own.Count; k++)
                list.Add(new TrueDrop(own[k].Name, k == 0 ? Range(0.2, 0.55) : Range(0.04, 0.12), "Etc", Price(own[k], 5 + mob.Level)));
            foreach (var (name, rate) in Potions(mob.Level))
                if (_game.Item(name) is { } potion) list.Add(new TrueDrop(potion.Name, rate * Range(0.7, 1.3), "Use", Price(potion, 10)));
            var near = equips.Where(e => _game.RequiredLevel(e.Id) is { } r && r <= mob.Level && r >= mob.Level - 12).ToList();
            for (var k = 0; k < Math.Min(2, near.Count); k++)
            {
                var e = near[_rng.Next(near.Count)];
                if (list.Any(x => x.Item == e.Name)) continue;
                list.Add(new TrueDrop(e.Name, Range(0.003, 0.01), "Equip", Price(e, 50 + mob.Level * 20)));
            }
            if (mob.Level >= 20 && ores.Count > 0)
            {
                var ore = ores[_rng.Next(ores.Count)];
                list.Add(new TrueDrop(ore.Name, Range(0.004, 0.012), "Etc", Price(ore, 60)));
            }
            table[mob.Name] = list;
        }
        return table;
    }

    private static IEnumerable<(string, double)> Potions(int level) => level switch
    {
        < 20 => [("Red Potion", 0.03), ("Blue Potion", 0.015)],
        < 40 => [("Orange Potion", 0.025), ("Blue Potion", 0.02)],
        _ => [("White Potion", 0.02), ("Mana Elixir", 0.008)],
    };

    /// <summary>The NPC price the app would know: the cached one, else a made-up one (only inside the uploads' totals).</summary>
    private long Price(GameItem item, long guess) => _game.ItemDetail(item.Id, fetch: false)?.NpcSellPrice ?? guess;

    // ── Players ──────────────────────────────────────────────────────────────────────────────────────────────

    private List<Install> MakeInstalls()
    {
        var list = new List<Install>();
        for (var i = 0; i < _o.Installs; i++)
        {
            var role = i switch { 3 => "cheater", 7 => "expCheater", 11 => "oneDay", _ => "" };
            var r = _rng.NextDouble();
            var level = r < 0.3 ? Range(1, 15) : r < 0.7 ? Range(15, 35) : Range(35, 55);
            var first = _rng.NextDouble() < 0.2 ? _rng.Next(Math.Max(1, _o.Days - 8)) : 0;
            var inst = new Install
            {
                Id = Hex(32), Secret = Hex(64), Role = role,
                JobNull = role == "" && _rng.NextDouble() < 0.15,
                FullLooter = role == "cheater" || _rng.NextDouble() < 0.65,
                Path = Paths[_rng.Next(Paths.Length)],
                Level = Math.Floor(level),
                Skill = Math.Exp(Normal() * 0.15),
                PlayChance = Range(0.35, 0.85),
                Hours = Range(0.7, 2.5),
                PartyChance = _rng.NextDouble() < 0.3 ? 0.45 : 0.03,
                FirstDay = first,
                LastDay = _o.Days - 1,
            };
            if (role == "oneDay") inst.FirstDay = inst.LastDay = _o.Days - 3;
            if (role is "cheater" or "expCheater") inst.PartyChance = 0;
            list.Add(inst);
        }
        return list;
    }

    private static string JobAt(Install inst, int level) => level < 10 ? "beginner" : level < 30 ? inst.Path[0] : inst.Path[1];

    private MapPlan ChooseMap(List<MapPlan> maps, Install inst, int level, string job)
    {
        var fit = maps.Where(m => m.Level <= level + 2 && m.Level >= level - 14).ToList();
        if (fit.Count == 0) fit = [maps.MinBy(m => Math.Abs(m.Level - (level - 5)))!];
        if (inst.Favorite is { } fav && fit.Contains(fav) && _rng.NextDouble() < 0.6) return fav;
        var weights = fit.Select(m => KillsPerHour(m, level, job, 1) * m.ExpPerKill).ToList();
        var pick = _rng.NextDouble() * weights.Sum();
        var chosen = fit[^1];
        for (var k = 0; k < fit.Count; k++)
        {
            pick -= weights[k];
            if (pick <= 0)
            {
                chosen = fit[k];
                break;
            }
        }
        inst.Favorite = chosen;
        return chosen;
    }

    /// <summary>
    /// How many more kills an hour a party makes on a map than one player alone: 1.4–3.0, fixed per map (from its name, so
    /// no random draw moves). With <see cref="PartyExpShare"/> a player in a party gets 0.8–1.6× the EXP an hour of solo.
    /// </summary>
    internal static double PartyKillBoost(string map)
    {
        var h = 2166136261u;
        foreach (var c in map) h = (h ^ c) * 16777619u;
        return 1.4 + 1.6 * (h % 1000) / 1000.0;
    }

    private static double KillsPerHour(MapPlan map, int level, string job, double skill) =>
        map.Density * JobFactor.GetValueOrDefault(job, 1) * Math.Clamp(1 + 0.035 * (level - map.Level), 0.4, 1.5) * skill;

    private void LevelUp(Install inst, long exp)
    {
        var left = (double)exp;
        while (left > 0 && inst.Level < 69)
        {
            var level = (int)inst.Level;
            var need = ExpTable.ToNext(level) ?? long.MaxValue;
            var toGo = (1 - (inst.Level - level)) * need;
            if (left < toGo)
            {
                inst.Level += left / need;
                return;
            }
            left -= toGo;
            inst.Level = level + 1;
        }
    }

    /// <summary>One stay on one map: its 10-minute stretches and its map record. Returns the EXP gained.</summary>
    private (List<StretchRecord>, MapStatRecord, long) Play(Install inst, MapPlan map, Dictionary<string, List<TrueDrop>> table,
        int level, string job, double minutes, bool party, double mult, string day, string session, ref int stretchNo, int segment)
    {
        var kph = KillsPerHour(map, level, job, inst.Skill) * Math.Exp(Normal() * 0.1) * (party ? PartyKillBoost(map.Name) : 1);
        var expCheat = inst.Role == "expCheater" ? CheatExp : 1;
        var dropCheat = inst.Role == "cheater" ? CheatDrops : 1;
        var band = _rng.NextDouble() < 0.02 ? (int?)null : Days.Band(level);
        var approximate = (ExpTable.ToNext(level) ?? 0) >= ExpTable.MinPercentOnly;
        var fullLoot = inst.FullLooter && _rng.NextDouble() < 0.9;
        var stretches = new List<StretchRecord>();
        long exp = 0, allKills = 0, mesos = 0, value = 0;
        for (var t = 0.0; t < minutes - 0.5; t += 10)
        {
            var m = Math.Min(10, minutes - t);
            var weights = map.Mobs.Select(x => x.Share * Math.Exp(Normal() * 0.35)).ToList();
            var wsum = weights.Sum();
            var named = new Dictionary<string, long>(StringComparer.Ordinal);
            long unnamed = 0, missed = 0, mesoDrops = 0, mesoSum = 0;
            var drops = new Dictionary<string, (long Times, long Qty)>(StringComparer.Ordinal);
            for (var k = 0; k < map.Mobs.Count; k++)
            {
                var mob = map.Mobs[k].Mob;
                var kills = Poisson(kph * m / 60 * weights[k] / wsum);
                if (kills == 0) continue;
                allKills += kills;
                exp += (long)Math.Round(kills * mob.Exp * mult * (party ? PartyExpShare : 1) * expCheat);
                var miss = Binomial(kills, MissRate);
                missed += miss;
                var read = kills - miss;
                var noName = Binomial(read, UnnamedRate);
                unnamed += noName;
                if (read - noName > 0) named[mob.Name] = read - noName;
                foreach (var d in table[mob.Name])
                {
                    if (d.Item == DropRates.Mesos)
                    {
                        var n = Thin(Binomial(read, d.Rate), fullLoot ? 1 : 0.7, party);
                        mesoDrops += n;
                        for (var j = 0; j < n; j++) mesoSum += Math.Max(1, (long)Math.Round((3 + mob.Level * 2.5) * Range(0.6, 1.4)));
                        continue;
                    }
                    var got = dropCheat > 1 ? Poisson(read * d.Rate * dropCheat) : Binomial(read, d.Rate);
                    got = Thin(got, fullLoot ? 1 : d.Category switch { "Etc" => 0.6, "Use" => 0.8, _ => 0.95 }, party);
                    if (got == 0) continue;
                    var prev = drops.GetValueOrDefault(d.Item);
                    drops[d.Item] = (prev.Times + got, prev.Qty + got);
                    value += got * d.Price;
                }
            }
            // The cheater stays under the server's bound (pickups ≤ 3 a kill), or every record of theirs would be refused.
            var bound = (named.Values.Sum() + unnamed + missed) * 3 + 5;
            var picked = drops.Values.Sum(d => d.Times);
            if (dropCheat > 1 && picked > 0.9 * bound)
                foreach (var key in drops.Keys.ToList())
                {
                    var times = Math.Max(1, (long)(drops[key].Times * 0.9 * bound / picked));
                    drops[key] = (times, times);
                }
            mesos += mesoSum;
            if (named.Count == 0) continue;
            stretches.Add(new StretchRecord
            {
                Id = $"{session}-{stretchNo++}",
                Day = day,
                Map = map.Name,
                LevelBand = band,
                ExpMultiplier = mult,
                Party = party ? DropStretch.InParty : _rng.NextDouble() < 0.03 ? DropStretch.Unknown : DropStretch.Solo,
                FullLoot = fullLoot,
                Kills = named,
                UnnamedKills = unnamed,
                MissedKills = approximate ? null : missed,
                Drops = drops.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Select(d => new DropEntry(d.Key, d.Value.Times, d.Value.Qty)).ToList(),
                UnidentifiedDrops = Binomial(drops.Values.Sum(d => d.Times), 0.01),
                MesoDrops = mesoDrops,
                Mesos = mesoSum,
            });
        }
        var potionFactor = inst.Path[0] == "magician" ? 0.6 : 1.0;
        var stat = new MapStatRecord
        {
            Id = $"{session}-m{segment}",
            Day = day,
            Map = map.Name,
            LevelBand = band,
            ExpMultiplier = mult,
            Party = party ? DropStretch.InParty : DropStretch.Solo,
            PlayMinutes = Math.Round(minutes, 1),
            Exp = exp,
            ExpApproximate = approximate,
            Kills = allKills,
            Mesos = mesos,
            ItemsNpcValue = value,
            PotionCost = (long)Math.Round(minutes / 60 * level * 35 * potionFactor * Range(0.6, 1.4)),
        };
        return (stretches, stat, exp);
    }

    private long Thin(long n, double keep, bool party)
    {
        var p = keep * (party ? PartyPickup : 1);
        return p >= 1 ? n : Binomial(n, p);
    }

    // ── Special cases (CONTRACT §5) ──────────────────────────────────────────────────────────────────────────

    private void AddSpecialCases(List<Upload> uploads, List<Install> installs, List<MapPlan> maps,
        Dictionary<string, List<TrueDrop>> table, DateOnly start, JsonObject cases)
    {
        var cheater = installs.First(i => i.Role == "cheater");
        cases["cheater"] = new JsonObject { ["install"] = cheater.Id, ["dropMultiplier"] = CheatDrops };
        var expCheater = installs.First(i => i.Role == "expCheater");
        cases["expCheater"] = new JsonObject { ["install"] = expCheater.Id, ["expMultiplier"] = CheatExp };
        var oneDay = installs.First(i => i.Role == "oneDay");
        cases["oneDay"] = new JsonObject { ["install"] = oneDay.Id, ["day"] = Days.Format(start.AddDays(oneDay.FirstDay)) };

        // A stretch with more pickups than its kills allow: the server refuses that record only.
        var host = uploads.Where(u => u.Stretches.Count > 1 && installs.Any(i => i.Id == u.Install && i.Role == "")).Skip(10).First();
        var s0 = host.Stretches[0];
        var mob = s0.Kills.Keys.First();
        var item = table[mob].FirstOrDefault(d => d.Item != DropRates.Mesos)?.Item ?? "Red Potion";
        var bad = s0 with
        {
            Id = s0.Id.Split('-')[0] + "-" + (host.Stretches.Count + 900),
            Kills = new Dictionary<string, long> { [mob] = 2 }, UnnamedKills = 0, MissedKills = 0,
            Drops = [new DropEntry(item, 20, 20)], UnidentifiedDrops = 0, MesoDrops = 1, Mesos = 10,
        };
        host.Stretches.Add(bad);
        cases["refused"] = new JsonArray(new JsonObject { ["id"] = bad.Id, ["reason"] = "drops exceed kills" });

        // A monster name the game data doesn't have (a misread): left out of the totals, and counted.
        var victim = uploads.Where(u => u.Stretches.Count > 2 && installs.Any(i => i.Id == u.Install && i.Role == "")).Skip(25).First();
        var target = victim.Stretches[1];
        var real = target.Kills.Keys.First();
        var misread = Misspell(real);
        var kills = new Dictionary<string, long>(target.Kills);
        kills[misread] = kills[real];
        kills.Remove(real);
        victim.Stretches[1] = target with { Kills = kills };
        cases["unknownMonster"] = new JsonObject { ["name"] = misread, ["of"] = real, ["records"] = new JsonArray((JsonNode)target.Id) };
    }

    private string Misspell(string name)
    {
        for (var i = name.Length - 2; i > 0; i--)
        {
            if (!char.IsLetter(name[i]) || !char.IsLetter(name[i + 1]) || name[i] == name[i + 1]) continue;
            var c = name.ToCharArray();
            (c[i], c[i + 1]) = (c[i + 1], c[i]);
            var s = new string(c);
            if (!_game.IsMob(s)) return s;
        }
        return name + "x";
    }

    // ── Random numbers ───────────────────────────────────────────────────────────────────────────────────────

    private double Range(double lo, double hi) => lo + (hi - lo) * _rng.NextDouble();

    private double Normal()
    {
        var u1 = 1 - _rng.NextDouble();
        var u2 = _rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    private long Poisson(double lambda)
    {
        if (lambda <= 0) return 0;
        if (lambda > 30) return Math.Max(0, (long)Math.Round(lambda + Math.Sqrt(lambda) * Normal()));
        var l = Math.Exp(-lambda);
        long k = 0;
        var p = 1.0;
        do
        {
            k++;
            p *= _rng.NextDouble();
        } while (p > l);
        return k - 1;
    }

    private long Binomial(long n, double p)
    {
        if (n <= 0 || p <= 0) return 0;
        if (p >= 1) return n;
        if (n > 60)
        {
            var mean = n * p;
            var sd = Math.Sqrt(n * p * (1 - p));
            if (mean < 15) return Math.Min(n, Poisson(mean));
            return Math.Clamp((long)Math.Round(mean + sd * Normal()), 0, n);
        }
        long k = 0;
        for (var i = 0; i < n; i++)
            if (_rng.NextDouble() < p) k++;
        return k;
    }

    private string Hex(int length)
    {
        var bytes = new byte[length / 2];
        _rng.NextBytes(bytes);
        return Convert.ToHexStringLower(bytes);
    }
}
