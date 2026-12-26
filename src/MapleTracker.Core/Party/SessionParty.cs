using System.Text.Json.Serialization;

namespace MapleTracker.Core.Party;

/// <summary>A range as saved: rounded outwards.</summary>
public sealed record SessionRange(double Low, double High);

/// <summary>
/// The party part of a line in sessions.jsonl: <see cref="PartySummary"/> without anything about who the others were (no names, no
/// ids, nobody's level). Percentages in points: 41.2 is 41.2%.
/// </summary>
public sealed record SessionParty
{
    /// <summary>The most people of the party on your map at once, you included.</summary>
    public int Members { get; init; }

    /// <summary>Party kills read.</summary>
    public int Kills { get; init; }

    /// <summary>The kills the figures cover; 0 without figures.</summary>
    public int Used { get; init; }

    /// <summary>How many % of the party kills were read; null when not known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ReadPercent { get; init; }

    /// <summary>Why there are no figures, or none for some kills.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(ProblemConverter))]
    public PartyProblem? Problem { get; init; }

    /// <summary>The used kills' EXP without the bonus.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ShareExp { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionRange? BonusExp { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionRange? DamageExp { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionRange? YourDamagePercent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionRange? SoloExp { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionRange? GainPercent { get; init; }

    /// <summary>As <see cref="PartyFigures.MarginKnown"/>. Only written when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MarginKnown { get; init; }

    /// <summary>Null when no kill was shared: there is nothing to keep then.</summary>
    public static SessionParty? From(PartySummary? s)
    {
        if (s is not { Kills: > 0 }) return null;
        var f = s.Figures;
        return new SessionParty
        {
            Members = s.Members, Kills = s.Kills, Used = s.Used,
            ReadPercent = s.ReadShare is { } read ? Math.Floor(read * 1000) / 10 : null,
            Problem = s.Problem == PartyProblem.None ? null : s.Problem,
            ShareExp = f?.Share, BonusExp = Exp(f?.Bonus), DamageExp = Exp(f?.DamagePart), SoloExp = Exp(f?.SoloExp),
            YourDamagePercent = Percent(f?.YourDamage), GainPercent = Percent(f?.Gain), MarginKnown = f?.MarginKnown ?? false,
        };

        static SessionRange? Exp(ValueRange? r) => r is { } x ? new SessionRange(Math.Floor(x.Low + 1e-6), Math.Ceiling(x.High - 1e-6)) : null;
        static SessionRange? Percent(ValueRange? r) => r is { } x ? new SessionRange(Math.Floor(x.Low * 1000 + 1e-6) / 10, Math.Ceiling(x.High * 1000 - 1e-6) / 10) : null;
    }

    /// <summary>The figures again; null when there were none (or the line lacks some).</summary>
    public PartyFigures? Figures()
    {
        if (ShareExp is not { } share || BonusExp is not { } bonus || DamageExp is not { } damage || SoloExp is not { } solo ||
            YourDamagePercent is not { } you) return null;
        return new PartyFigures(Used, share, new ValueRange(share - damage.High, share - damage.Low), Range(damage), Range(bonus),
            Range(you, 100), Range(solo), GainPercent is { } gain ? Range(gain, 100) : null, MarginKnown);

        static ValueRange Range(SessionRange r, double per = 1) => new(r.Low / per, r.High / per);
    }

    /// <summary>By name; a reason this version doesn't know (from a newer one) is none, so that the line still loads.</summary>
    private sealed class ProblemConverter : JsonConverter<PartyProblem?>
    {
        public override PartyProblem? Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options)
        {
            if (reader.TokenType != System.Text.Json.JsonTokenType.String)
            {
                reader.Skip();
                return null;
            }
            return Enum.TryParse<PartyProblem>(reader.GetString(), ignoreCase: true, out var problem) && Enum.IsDefined(problem) ? problem : null;
        }

        public override void Write(System.Text.Json.Utf8JsonWriter writer, PartyProblem? value, System.Text.Json.JsonSerializerOptions options) =>
            writer.WriteStringValue(value?.ToString());
    }
}
