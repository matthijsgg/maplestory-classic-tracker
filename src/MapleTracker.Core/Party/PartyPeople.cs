namespace MapleTracker.Core.Party;

/// <summary>A member as the Party page shows them.</summary>
/// <param name="Title">The name, or "Member 2 (name not read)".</param>
/// <param name="InParty">In your party now; <paramref name="Here"/>: and on your map.</param>
/// <param name="LevelNote">What to say about the level; empty when there is nothing to say.</param>
/// <param name="Asks">The level needs the player's answer.</param>
/// <param name="Answers">Levels to pick with one click, each a <see cref="PartyRoster.SetLevel"/>.</param>
public sealed record PartyPerson(PartyMember Member, string Title, bool InParty, bool Here, string LevelNote, bool Asks, IReadOnlyList<LevelAnswer> Answers);

public sealed record LevelAnswer(string Text, int Level);

/// <summary>What the Party page shows, from the roster (docs/PARTY-STATS-PLAN.md, P4). For the screen only.</summary>
public static class PartyPeople
{
    /// <summary>The most levels offered as buttons; with more, the player types it.</summary>
    public const int MaxAnswers = 6;

    /// <summary>Everyone known: those in the party now first, in the panel's order, then the others, the last met first.</summary>
    /// <param name="inPanel"><see cref="PartyRoster.InPanel"/>, or empty when not in a party.</param>
    public static IReadOnlyList<PartyPerson> List(IReadOnlyList<PartyMember> members, IReadOnlyList<PartyMemberSeen> inPanel)
    {
        var place = new Dictionary<string, int>();
        for (var i = 0; i < inPanel.Count; i++)
            if (inPanel[i].Id is { } id) place[id] = i;
        return members.Select((m, i) => (Member: m, Index: i))
            .OrderBy(x => place.GetValueOrDefault(x.Member.Id, int.MaxValue)).ThenByDescending(x => x.Index)
            .Select(x =>
            {
                var here = place.TryGetValue(x.Member.Id, out var row) && inPanel[row].Lit;
                var (note, asks, answers) = Level(x.Member);
                return new PartyPerson(x.Member, Title(x.Member, x.Index), place.ContainsKey(x.Member.Id), here, note, asks, answers);
            }).ToList();
    }

    private static string Title(PartyMember m, int index) => m.Name ?? $"Member {index + 1} (name not read)";

    private static (string Note, bool Asks, IReadOnlyList<LevelAnswer> Answers) Level(PartyMember m)
    {
        if (m.You) return ("Your own level is in Settings.", false, []);
        var typed = m.TypedLevel;
        if (m.NeedsCheck)
        {
            var known = m.InferredLevel ?? typed;
            // More than one member may be asked when the kills don't tell whose level it is, so "still" is an answer too.
            var answers = m.Candidates.Count <= MaxAnswers ? m.Candidates.Select(l => new LevelAnswer($"{l}", l)).ToList() : [];
            if (known is { } k) answers.Add(new LevelAnswer($"Still {k}", k));
            return ("The kills don't fit the levels any more. " + (known is { } now ? $"Is {now} still right?" : "What is the level now?") +
                (m.Candidates.Count > MaxAnswers ? $" It could be {m.Candidates.Min()} to {m.Candidates.Max()}: type it." : ""), true, answers);
        }
        if (m.InferredLevel is { } inferred)
            return ($"≈ {inferred}" + (typed is { } t ? $", typed {t}" : ""), false, [new LevelAnswer($"{inferred} is right", inferred)]);
        return (typed is null ? "Level not known yet" : "", false, []);
    }

    /// <summary>
    /// Who two members that are one person can be merged into: the first of the two that is you, else that has a level, else a typed
    /// name; else <paramref name="chosen"/>. The other's level and name are lost.
    /// </summary>
    public static (PartyMember Keep, PartyMember Drop) ToMerge(PartyMember chosen, PartyMember other) =>
        Worth(other) > Worth(chosen) ? (other, chosen) : (chosen, other);

    private static int Worth(PartyMember m) => (m.You ? 8 : 0) + (m.TypedLevel is not null ? 4 : 0) + (m.NameTyped ? 2 : 0) + (m.Name is not null ? 1 : 0);

    /// <summary>Who <paramref name="member"/> can be the same person as: not somebody who is in the party beside them.</summary>
    public static IReadOnlyList<PartyPerson> CanBe(PartyPerson member, IReadOnlyList<PartyPerson> all) =>
        all.Where(o => o.Member.Id != member.Member.Id && !(o.InParty && member.InParty)).ToList();
}
