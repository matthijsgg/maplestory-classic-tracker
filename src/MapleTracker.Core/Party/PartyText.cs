using System.Globalization;

namespace MapleTracker.Core.Party;

public enum PartyLineKind
{
    /// <summary>Starts the block: what the parts below add up to.</summary>
    Heading,
    Part,
    Stat,
    Note,
}

/// <summary>One line of the party block in the stats window. A <see cref="PartyLineKind.Note"/> has no label.</summary>
public sealed record PartyLine(PartyLineKind Kind, string Label, string Value);

/// <summary>
/// The party figures as text, the same in the HUD, the stats window and the History page. What is shown follows from how wide the
/// ranges are, so it gets more exact by itself when they get narrower.
/// </summary>
public static class PartyText
{
    /// <summary>Up to this wide (10 points of the damage) a figure is one number, "≈41%"; wider, it is the range, "30–60%".</summary>
    public const double WidestNumber = 0.10;

    /// <summary>Wider than this says nothing at a glance: the HUD then says what is missing.</summary>
    public const double WidestRange = 0.40;

    /// <summary>From here on, more kills hardly make a range narrower (docs/PARTY-STATS-PLAN.md).</summary>
    private const int EnoughKills = 120;

    /// <summary>The HUD's party line, without the word "Party" before it: "≈+21% · you ≈41%", or what is missing.</summary>
    public static string Hud(PartySummary s)
    {
        if (!s.ShowsFigures) return Short(s.Problem);
        var f = s.Figures!;
        if (Width(f.YourDamage) > WidestRange) return s.Used < EnoughKills ? "too few kills to tell yet" : "can't tell your part of the damage";
        var you = "you " + Damage(f, margin: false);
        return f.Gain is { } g && GainWidth(g) <= WidestRange ? $"{Gain(g, f.MarginKnown, margin: false)} · {you}" : you;
    }

    /// <summary>What is in the way, in the few words the HUD has room for.</summary>
    public static string Short(PartyProblem problem) => problem switch
    {
        PartyProblem.Away => "nobody else on your map",
        PartyProblem.YourLevel => "set your level in Settings",
        PartyProblem.WhoIsYou => "say who you are in MapleTracker",
        PartyProblem.NamesNotRead => "names not read yet",
        PartyProblem.MemberLevel => "type levels in MapleTracker",
        PartyProblem.LevelDoesNotFit => "a level doesn't fit",
        PartyProblem.NoMonsters => "this map's monsters aren't known",
        _ => "no shared kills yet",
    };

    /// <summary>The same as a sentence, with what to do about it.</summary>
    private static string Long(PartyProblem problem, bool now) => problem switch
    {
        PartyProblem.Away => "Nobody else of your party is on your map.",
        PartyProblem.YourLevel => now ? "Your level isn't known: set it in MapleTracker → Settings." : "Your level wasn't known.",
        PartyProblem.WhoIsYou => now ? "Say which name is yours in MapleTracker → Party." : "It wasn't known which name was yours.",
        PartyProblem.NamesNotRead => now ? "Not every name in the party panel can be read." : "Not every name in the party panel could be read.",
        PartyProblem.MemberLevel => now ? "Type the level of everyone in your party in MapleTracker → Party." : "Somebody's level wasn't known.",
        PartyProblem.LevelDoesNotFit => now ? "A level doesn't fit the kills: check it in MapleTracker → Party." : "The kills didn't fit the levels.",
        PartyProblem.NoMonsters => "The map's monsters weren't known.",
        _ => "No shared kills yet.",
    };

    /// <summary>The whole block for the stats window.</summary>
    /// <param name="number">How the app writes an amount of EXP.</param>
    public static IReadOnlyList<PartyLine> Block(PartySummary s, Func<double, string> number)
    {
        if (!s.ShowsFigures)
        {
            var why = Long(s.Problem, s.ProblemNow || s.Kills == 0);
            return [new(PartyLineKind.Heading, "Party EXP", "–"), new(PartyLineKind.Note, "", why),
                .. s.Kills > 0 ? [new PartyLine(PartyLineKind.Note, "", Coverage(s))] : Array.Empty<PartyLine>()];
        }
        var lines = Figures(s.Figures!, number);
        lines.Add(new(PartyLineKind.Note, "", "Compared with doing the same damage alone, with the same monsters to hit."));
        lines.Add(new(PartyLineKind.Note, "", Coverage(s) + (s.LeftOut > 0 && s.Problem != PartyProblem.None
            ? $" {Count(s.LeftOut)} left out: {LowerFirst(Long(s.Problem, s.ProblemNow))}" : "")));
        return lines;
    }

    private static List<PartyLine> Figures(PartyFigures f, Func<double, string> number) =>
    [
        new(PartyLineKind.Heading, "Party EXP", Amount(f.Exp, number)),
        new(PartyLineKind.Part, "Level part", Amount(f.LevelPart, number)),
        new(PartyLineKind.Part, "Damage part", Amount(f.DamagePart, number)),
        new(PartyLineKind.Part, "Bonus", Amount(f.Bonus, number)),
        new(PartyLineKind.Stat, "Your damage", Damage(f, margin: true)),
        new(PartyLineKind.Stat, "Same damage solo", Amount(f.SoloExp, number)),
        new(PartyLineKind.Stat, "Party gave you", f.Gain is { } g ? Gain(g, f.MarginKnown, margin: true) : "too little damage to tell"),
    ];

    /// <summary>"From 520 of 560 party kills; read 97% of kills."</summary>
    private static string Coverage(PartySummary s) =>
        (s.Used == s.Kills ? "From " : s.ShowsFigures ? $"From {Count(s.Used)} of " : "") + $"{Count(s.Kills)} party kill{(s.Kills == 1 ? "" : "s")}" +
        (s.ReadShare is { } read ? $"; read {Math.Floor(read * 100 + 1e-9).ToString("0", Inv)}% of kills." : "; how many weren't read isn't known.");

    /// <summary>A saved session's party, for the History page.</summary>
    public static IReadOnlyList<string> Saved(SessionParty p, Func<double, string> number)
    {
        var about = string.Join(" · ", new[]
        {
            Together(p),
            $"{Count(p.Kills)} party kill{(p.Kills == 1 ? "" : "s")}",
            p.Used > 0 && p.Used < p.Kills ? $"figures from {Count(p.Used)}" : null,
            p.ReadPercent is { } read ? $"read {Math.Floor(read).ToString("0", Inv)}% of kills" : null,
        }.OfType<string>());
        if (p.Figures() is not { } f) return [about, "No figures. " + Long(p.Problem ?? PartyProblem.NoKillsYet, now: false)];
        return
        [
            about,
            $"Party EXP {Amount(f.Exp, number)} = level part {Amount(f.LevelPart, number)} + damage part {Amount(f.DamagePart, number)} + bonus {Amount(f.Bonus, number)}",
            $"You did {Damage(f, margin: true)} of the damage · same damage solo {Amount(f.SoloExp, number)}" +
                (f.Gain is { } g ? $" · party gave you {Gain(g, f.MarginKnown, margin: true)}" : ""),
        ];
    }

    /// <summary>
    /// A saved session's party for a shared picture, in the same words: its size, what it gave, and how many of the party kills that
    /// is from when not all. Null without figures. Never who they were.
    /// </summary>
    public static IReadOnlyList<string>? Picture(SessionParty p)
    {
        if (p.Figures() is not { } f) return null;
        var parts = new[]
        {
            Together(p),
            f.Gain is { } g ? $"party gave you {Gain(g, f.MarginKnown, margin: true)}" : null,
            f.Gain is not null && p.Used < p.Kills ? $"figures from {Count(p.Used)} of {Count(p.Kills)} party kills" : null,
        }.OfType<string>().ToList();
        return parts.Count > 0 ? parts : null;
    }

    private static string? Together(SessionParty p) => p.Members > 1 ? $"up to {p.Members} together" : null;

    private static double Width(ValueRange r) => r.High - r.Low;

    /// <summary>
    /// The gain compares two amounts, so it is as uncertain as they are: ±5% of the EXP is 5 points at +0% but 20 points at +300%.
    /// </summary>
    private static double GainWidth(ValueRange g) => Width(g) / (1 + g.Mid);

    private static string Damage(PartyFigures f, bool margin)
    {
        var d = f.YourDamage;
        if (Width(d) > WidestNumber) return $"{(f.MarginKnown ? "" : "≈")}{Down(d.Low)}–{Up(d.High)}%";
        return $"≈{Points(d.Mid)}%" + Margin(d, f.MarginKnown && margin);
    }

    private static string Gain(ValueRange g, bool marginKnown, bool margin)
    {
        if (GainWidth(g) <= WidestNumber) return "≈" + Signed(Points(g.Mid)) + "%" + Margin(g, marginKnown && margin);
        var (low, high) = (Down(g.Low), Up(g.High));
        return (marginKnown ? "" : "≈") + (low >= 0 ? $"+{low}–{high}%" : $"{Signed(low)} to {Signed(high)}%");
    }

    private static string Margin(ValueRange r, bool shown) => shown ? $" (±{Math.Max(1, Up(r.Margin))}%)" : "";

    /// <summary>An amount of EXP: exact when it is, "≈" when known within 10%, else the range.</summary>
    private static string Amount(ValueRange r, Func<double, string> number) =>
        Width(r) < 0.5 ? number(Math.Round(r.Mid))
        : Width(r) <= WidestNumber * r.High ? "≈" + number(Math.Round(r.Mid))
        : $"{number(Math.Floor(r.Low))}–{number(Math.Ceiling(r.High))}";

    // Ranges are rounded outwards, so that what is inside stays inside.
    private static int Down(double part) => (int)Math.Floor(part * 100 + 1e-9);
    private static int Up(double part) => (int)Math.Ceiling(part * 100 - 1e-9);
    private static int Points(double part) => (int)Math.Round(part * 100, MidpointRounding.AwayFromZero);

    private static string Signed(int points) => points > 0 ? $"+{Count(points)}" : points < 0 ? $"−{Count(-points)}" : "0";

    private static string Count(int n) => n.ToString("#,0", Inv);

    private static string LowerFirst(string s) => char.ToLowerInvariant(s[0]) + s[1..];

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
}
