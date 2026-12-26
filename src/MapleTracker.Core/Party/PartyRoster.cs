using System.Text.Json;
using System.Text.Json.Serialization;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Party;

/// <summary>Whether two fingerprints are of the same name.</summary>
public enum FingerprintMatch
{
    Different,
    Unsure,
    Same,
}

/// <summary>A row of the party panel as read.</summary>
/// <param name="Fingerprint">Opaque: only the comparison given to <see cref="PartyRoster"/> understands it. Null: not readable.</param>
/// <param name="Name">The name read for display; null when it wasn't.</param>
public sealed record PartyRow(string? Fingerprint, bool Lit, string? Name = null)
{
    public override string ToString() => Lit ? "lit row" : "grey row"; // never a name in a log
}

/// <summary>The party panel with its rows recognised: what <see cref="TrackerSession.FeedPartyPanel"/> takes.</summary>
/// <param name="Others">Without your own row. Rows that weren't recognised have no id.</param>
public sealed record PartyPresence(int Members, int Lit, IReadOnlyList<PartyMemberState> Others);

/// <summary>Someone seen in the party panel. Kept on this PC only.</summary>
public sealed class PartyMember
{
    /// <summary>Random: says nothing about who it is.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string? Name { get; set; }

    /// <summary>The player typed the name, so a reading doesn't replace it.</summary>
    public bool NameTyped { get; set; }

    public List<string> Fingerprints { get; init; } = [];

    /// <summary>This row is you.</summary>
    public bool You { get; set; }

    /// <summary>The player said so (or said not); otherwise it follows from the panel.</summary>
    public bool YouTyped { get; set; }

    /// <summary>The level the player typed. Only the player changes it.</summary>
    public int? TypedLevel { get; set; }

    public DateTimeOffset? TypedOn { get; set; }

    /// <summary>A higher level worked out from the kills, used in place of <see cref="TypedLevel"/> until the player types one.</summary>
    public int? InferredLevel { get; set; }

    public DateTimeOffset? InferredOn { get; set; }

    /// <summary>The level stopped fitting and nothing single replaces it: ask the player. Not used meanwhile.</summary>
    public bool NeedsCheck { get; set; }

    /// <summary>With <see cref="NeedsCheck"/>: the higher levels that would fit, when there are any. Not saved.</summary>
    [JsonIgnore]
    public IReadOnlyList<int> Candidates { get; internal set; } = [];

    /// <summary>The level to calculate with; null when not known or in doubt.</summary>
    [JsonIgnore]
    public int? Level => NeedsCheck ? null : InferredLevel ?? TypedLevel;

    /// <summary><see cref="Level"/> is worked out, not typed: show it with "≈".</summary>
    [JsonIgnore]
    public bool LevelInferred => !NeedsCheck && InferredLevel is not null;

    /// <summary>When the level (typed or inferred) was set.</summary>
    [JsonIgnore]
    public DateTimeOffset? LevelOn => InferredLevel is not null ? InferredOn : TypedOn;

    public override string ToString() => $"member {Id}"; // never a name in a log

    internal PartyMember Copy() => new()
    {
        Id = Id, Name = Name, NameTyped = NameTyped, Fingerprints = [.. Fingerprints], You = You, YouTyped = YouTyped,
        TypedLevel = TypedLevel, TypedOn = TypedOn, InferredLevel = InferredLevel, InferredOn = InferredOn, NeedsCheck = NeedsCheck,
        Candidates = Candidates,
    };
}

/// <summary>
/// The people you have been in a party with: how to recognise them in the party panel, and their levels. Kept in
/// party-members.json beside the settings; names, fingerprints and levels go nowhere else. Safe to use from any thread.
/// </summary>
/// <param name="compare">Compares two fingerprints (stored, read).</param>
public sealed class PartyRoster(Func<string, string, FingerprintMatch> compare, TimeProvider? time = null)
{
    public const int MinLevel = 1;
    public const int MaxLevel = 250;

    /// <summary>Someone new is only added when read this many times in a row: a half-drawn row isn't a person.</summary>
    public const int ReadingsToAdd = 3;

    /// <summary>Your row is always lit, so whoever is the only lit one this often is you.</summary>
    public const int ReadingsToBeYou = 10;

    public static string DefaultPath => Path.Combine(AppInfo.SettingsDirectory, "party-members.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private readonly object _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private List<PartyMember> _members = [];
    private List<(string Fingerprint, int Readings)> _new = [];
    private readonly Dictionary<string, int> _onlyLit = [];

    /// <summary>Raised (on the caller's thread) when something that is saved changed.</summary>
    public event Action? Changed;

    /// <summary>Changed since loaded or saved.</summary>
    public bool Dirty { get; private set; }

    /// <summary>Everyone known (copies: change them through the methods here).</summary>
    public IReadOnlyList<PartyMember> Members
    {
        get
        {
            lock (_lock) return _members.Select(m => m.Copy()).ToList();
        }
    }

    /// <summary>
    /// Who is in the panel. A row is a member when it matches that one only; new people are added after
    /// <see cref="ReadingsToAdd"/> readings. A row it isn't sure of gets no id, never the nearest member.
    /// </summary>
    public PartyPresence Resolve(IReadOnlyList<PartyRow> rows)
    {
        var changed = false;
        PartyPresence presence;
        lock (_lock)
        {
            var found = rows.Select(r => r.Fingerprint is { } print ? Find(print) : (null, false)).ToList();
            var seen = new List<(string, int)>();
            var members = new PartyMember?[rows.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                members[i] = found[i].Member;
                // Two rows can't be one person.
                if (members[i] is not null && found.Count(f => ReferenceEquals(f.Member, members[i])) > 1) members[i] = null;
                if (!found[i].New) continue;
                var print = rows[i].Fingerprint!;
                var readings = _new.Where(n => compare(n.Fingerprint, print) == FingerprintMatch.Same).Select(n => n.Readings).DefaultIfEmpty().Max() + 1;
                if (readings < ReadingsToAdd || seen.Any(s => compare(s.Item1, print) != FingerprintMatch.Different))
                {
                    seen.Add((print, readings));
                    continue;
                }
                _members.Add(members[i] = new PartyMember { Fingerprints = [print] });
                changed = true;
            }
            _new = seen;
            for (var i = 0; i < rows.Count; i++)
            {
                if (members[i] is not { NameTyped: false } m || string.IsNullOrWhiteSpace(rows[i].Name) || m.Name is not null) continue;
                m.Name = rows[i].Name!.Trim();
                changed = true;
            }
            changed |= FindYou(rows, members);

            var you = Enumerable.Range(0, rows.Count).Where(i => members[i]?.You == true).ToList();
            presence = new PartyPresence(rows.Count, rows.Count(r => r.Lit), you.Count == 1
                ? Enumerable.Range(0, rows.Count).Where(i => i != you[0])
                    .Select(i => new PartyMemberState(members[i]?.Id, rows[i].Lit, members[i]?.Level)).ToList()
                // Without your own row, nobody's part of the levels is known.
                : rows.Select(r => new PartyMemberState(null, r.Lit, null)).ToList());
            Dirty |= changed;
        }
        if (changed) Changed?.Invoke();
        return presence;
    }

    /// <summary>The one member this is surely of; or none, and whether it is surely nobody known.</summary>
    private (PartyMember? Member, bool New) Find(string print)
    {
        PartyMember? same = null;
        var unsure = false;
        foreach (var m in _members)
        {
            var matches = m.Fingerprints.Select(f => compare(f, print)).ToList();
            if (matches.Contains(FingerprintMatch.Same))
            {
                if (same is not null) return (null, false);
                same = m;
            }
            else if (matches.Count == 0 || matches.Contains(FingerprintMatch.Unsure)) unsure = true;
        }
        return (same, same is null && !unsure);
    }

    private bool FindYou(IReadOnlyList<PartyRow> rows, PartyMember?[] members)
    {
        if (members.Any(m => m is { You: true, YouTyped: true })) return false;
        var lit = Enumerable.Range(0, rows.Count).Where(i => rows[i].Lit).ToList();
        if (lit.Count != 1 || members[lit[0]] is not { YouTyped: false } only) return false;
        var count = _onlyLit[only.Id] = _onlyLit.GetValueOrDefault(only.Id) + 1;
        // Your bar is empty too while you are dead: then somebody else can be the only lit one for a while.
        var others = members.Where(m => m is not null && m != only).Max(m => _onlyLit.GetValueOrDefault(m!.Id, 0) as int?) ?? 0;
        if (only.You || count < ReadingsToBeYou || count < 10 * others) return false;
        foreach (var m in members.Where(m => m is not null)) m!.You = m == only;
        return true;
    }

    /// <summary>The player typed a level (null: not known). Typing the same one again confirms it.</summary>
    public void SetLevel(string id, int? level)
    {
        if (level is < MinLevel or > MaxLevel) throw new ArgumentOutOfRangeException(nameof(level));
        Change(id, m =>
        {
            m.TypedLevel = level;
            m.TypedOn = level is null ? null : _time.GetUtcNow();
            m.InferredLevel = null;
            m.InferredOn = null;
            m.NeedsCheck = false;
            m.Candidates = [];
        });
    }

    /// <summary>The player typed a name; empty: take the next one read.</summary>
    public void Rename(string id, string? name) => Change(id, m =>
    {
        m.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        m.NameTyped = m.Name is not null;
    });

    /// <summary>The player said whether this is their own character (there can be several).</summary>
    public void SetYou(string id, bool you) => Change(id, m => (m.You, m.YouTyped) = (you, true));

    /// <summary>These two are the same person: the first keeps its name and level, and is now recognised by both's fingerprints.</summary>
    public void Merge(string keep, string other)
    {
        if (keep == other) return;
        PartyMember? from;
        lock (_lock)
        {
            from = _members.Find(m => m.Id == other);
            if (from is null || _members.All(m => m.Id != keep)) return;
            _members.Remove(from);
        }
        Change(keep, m => m.Fingerprints.AddRange(from.Fingerprints.Except(m.Fingerprints).ToList()));
    }

    public void Forget(string id) => Change(id, m => _members.Remove(m));

    /// <summary>Forgets everyone and deletes the file, also what an interrupted save left.</summary>
    public void ForgetAll(string path)
    {
        lock (_lock)
        {
            _members = [];
            _new = [];
            _onlyLit.Clear();
            File.Delete(path);
            File.Delete(path + ".tmp");
            Dirty = false;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Takes in what the kills say about the levels (<see cref="TrackerSession.CheckPartyLevels"/>). When they don't fit:
    /// exactly one higher level explains them: it is used, as inferred; the typed one is kept. Otherwise everyone
    /// it can be needs a check, and their levels aren't used until then. Returns whether anything changed.
    /// </summary>
    public bool Apply(PartyLevelCheck check)
    {
        if (check.Fits) return false;
        lock (_lock)
        {
            var used = check.Used.Select(u => (Used: u, Member: _members.Find(m => m.Id == u.Id))).ToList();
            // A level changed since those kills: they say nothing about it.
            if (used.Any(u => u.Member is null || u.Member.Level != u.Used.Level || u.Member.LevelOn > check.Since)) return false;
            if (check.Higher is [var one])
            {
                var member = used.First(u => u.Used.Id == one.MemberId).Member!;
                member.InferredLevel = one.Level;
                member.InferredOn = _time.GetUtcNow();
            }
            else
            {
                foreach (var (state, member) in used)
                {
                    var levels = check.Higher.Where(h => h.MemberId == state.Id).Select(h => h.Level).ToList();
                    if (check.Higher.Count > 0 && levels.Count == 0) continue;
                    member!.NeedsCheck = true;
                    member.Candidates = levels;
                }
            }
            Dirty = true;
        }
        Changed?.Invoke();
        return true;
    }

    private void Change(string id, Action<PartyMember> change)
    {
        lock (_lock)
        {
            if (_members.Find(m => m.Id == id) is not { } member) return;
            change(member);
            Dirty = true;
        }
        Changed?.Invoke();
    }

    /// <summary>The roster saved at <paramref name="path"/>; empty when there is none or it can't be read.</summary>
    public static PartyRoster Load(string path, Func<string, string, FingerprintMatch> compare, TimeProvider? time = null)
    {
        var roster = new PartyRoster(compare, time);
        if (!File.Exists(path)) return roster;
        try
        {
            var members = JsonSerializer.Deserialize<List<PartyMember?>>(File.ReadAllText(path), Json) ?? [];
            roster._members = members.OfType<PartyMember>().Where(m => m is { Id.Length: > 0, Fingerprints.Count: > 0 }).DistinctBy(m => m.Id).ToList();
            foreach (var m in roster._members)
            {
                if (m.TypedLevel is < MinLevel or > MaxLevel) m.TypedLevel = null;
                if (m.InferredLevel is < MinLevel or > MaxLevel) m.InferredLevel = null;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unreadable: start empty rather than crash.
        }
        return roster;
    }

    public void Save(string path)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_members, Json));
            File.Move(temp, path, overwrite: true);
            Dirty = false;
        }
    }
}
