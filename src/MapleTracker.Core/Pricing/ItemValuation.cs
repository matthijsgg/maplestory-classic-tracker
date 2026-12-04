using System.Text.Json.Serialization;
using MapleTracker.Core.GameData;

namespace MapleTracker.Core.Pricing;

/// <summary>The kinds of item that are valued alike in profit (docs/MAPLESTORY-IO-PLAN.md, step 10b).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ValueCategory
{
    Equip,

    /// <summary>Use: armor, weapon and special scrolls.</summary>
    Scrolls,

    /// <summary>Use: potions and food.</summary>
    PotionsAndFood,

    /// <summary>Use: everything else (arrows, throwing stars, return scrolls, …).</summary>
    OtherUse,

    Etc,
    Setup,
}

/// <summary>What a looted item counts for: what an NPC pays, what it fetches on the Free Market, or the better of the two.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ValueChoice
{
    Npc,
    FreeMarket,
    Best,
}

/// <summary>An item's value in profit: the amount, and whether it fell back to NPC because no FM price was known.</summary>
public readonly record struct ItemValue(long? Amount, bool AtNpcForLackOfFm);

/// <summary>Values looted items by category: an item the game data doesn't know is valued at NPC.</summary>
public static class ItemValuation
{
    public static readonly IReadOnlyList<ValueCategory> Categories = Enum.GetValues<ValueCategory>();

    /// <summary>Scrolls and equipment sell on the Free Market when that pays more; the rest goes to an NPC.</summary>
    public static ValueChoice Default(ValueCategory category) =>
        category is ValueCategory.Equip or ValueCategory.Scrolls ? ValueChoice.Best : ValueChoice.Npc;

    public static string Label(ValueCategory category) => category switch
    {
        ValueCategory.Scrolls => "Use: scrolls",
        ValueCategory.PotionsAndFood => "Use: potions and food",
        ValueCategory.OtherUse => "Use: other (arrows, stars, return scrolls…)",
        ValueCategory.Setup => "Set-up",
        _ => category.ToString(),
    };

    /// <summary>The item's category from the game data; null for an item it doesn't know (or Cash).</summary>
    public static ValueCategory? CategoryOf(GameItem? item) => item switch
    {
        null => null,
        { Category: "Equip" } => ValueCategory.Equip,
        { Category: "Use", Group: "Armor Scroll" or "Weapon Scroll" or "Special Scroll" } => ValueCategory.Scrolls,
        { IsConsumable: true } => ValueCategory.PotionsAndFood,
        { Category: "Use" } => ValueCategory.OtherUse,
        { Category: "Etc" } => ValueCategory.Etc,
        { Category: "Setup" } => ValueCategory.Setup,
        _ => null,
    };

    /// <summary>
    /// The value by the choice: FM (NPC when no FM price is known, flagged), or Best (FM when it pays more than NPC).
    /// </summary>
    public static ItemValue Value(long? npc, long? fm, ValueChoice choice) => choice switch
    {
        ValueChoice.FreeMarket => fm is not null ? new(fm, false) : new(npc, npc is not null),
        ValueChoice.Best => fm is { } f && (npc is not { } n || f > n) ? new(f, false) : new(npc, false),
        _ => new(npc, false),
    };
}
