namespace MapleTracker.Core.Diagnostics;

/// <summary>What happened in one reading of the game window, as far as screenshots are concerned.</summary>
/// <param name="PickupLineUnread">A line of the pickup log looked like text but did not read as a pickup.</param>
/// <param name="QuickSlotUnknownDigit">A quick slot count has a digit without a template (8 and 9 at first).</param>
/// <param name="LevelUnknownDigit">A level box has a digit no template clearly fits (4, 6, 7, 8 and 9 aren't confirmed yet).</param>
/// <param name="ExpBonusUnread">The bar showed a party bonus whose yellow line wasn't read (docs/PARTY-EXP-PLAN.md, Step 1).</param>
/// <param name="ShopWindowOpened">An NPC shop window just opened (its frames are what step 8 of docs/MAPLESTORY-IO-PLAN.md is built from).</param>
/// <param name="QuickSlotUnknownIcon">A quick slot with a count holds an item no potion or food icon fits (docs/MAPLESTORY-IO-PLAN.md, 6b).</param>
public sealed record ScreenshotSignals(
    bool StatusReadable,
    bool PickupLineUnread,
    bool PickupRecognized,
    bool InventoryOpen,
    bool HpOrMpJumped,
    bool MapChanged,
    bool LevelUp,
    bool Death,
    bool QuickSlotUnknownDigit = false,
    bool LevelUnknownDigit = false,
    bool ExpBonusUnread = false,
    bool QuickSlotUnknownIcon = false,
    bool ShopWindowOpened = false);

/// <summary>
/// Decides when a diagnostics screenshot of the game window is worth saving: at moments that show something
/// the readers need to handle (pickup messages, the open inventory, a potion being used, a new map), plus one
/// after a quiet spell. Each kind of moment backs off: after each screenshot it causes, it waits twice as long
/// before the next (up to <see cref="MaxBackoff"/>), so a session starts with several examples of each and then
/// slows down to a few an hour. No two screenshots are closer than <see cref="MinimumGap"/>, except level-ups
/// and deaths, which are rare and always kept.
/// </summary>
public sealed class ScreenshotPolicy
{
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromMinutes(10);

    // Most useful first: when several apply at once, the first one names the screenshot.
    // The interval is the wait after the first screenshot of that kind; it doubles after each one.
    private static readonly (string Reason, TimeSpan FirstInterval)[] Rules =
    [
        ("levelup", TimeSpan.Zero),
        ("death", TimeSpan.Zero),
        ("unreadable", TimeSpan.FromMinutes(1)),
        ("pickup-unrecognized", TimeSpan.FromMinutes(1)),
        ("exp-bonus-unread", TimeSpan.FromMinutes(1)),
        ("quickslot-unknown-digit", TimeSpan.FromMinutes(1)),
        ("quickslot-unknown-icon", TimeSpan.FromMinutes(1)),
        ("shop-window", TimeSpan.FromMinutes(1)),
        ("level-unknown-digit", TimeSpan.FromMinutes(1)),
        ("potion", TimeSpan.FromMinutes(1)),
        ("inventory", TimeSpan.FromMinutes(2)),
        ("map", TimeSpan.FromSeconds(30)),
        ("pickup", TimeSpan.FromMinutes(2)),
    ];

    private readonly Dictionary<string, (DateTimeOffset Last, int Count)> _history = new();
    private DateTimeOffset _lastAny = DateTimeOffset.MinValue;

    /// <summary>The reason to save a screenshot now (used in its file name), or null.</summary>
    public string? Decide(DateTimeOffset now, ScreenshotSignals s)
    {
        var tooSoon = now - _lastAny < MinimumGap;
        foreach (var (reason, first) in Rules)
        {
            if (!Applies(reason, s)) continue;
            if (first > TimeSpan.Zero)
            {
                if (tooSoon) continue;
                if (_history.TryGetValue(reason, out var h) && now - h.Last < Backoff(first, h.Count)) continue;
            }
            return Take(reason, now);
        }

        // Nothing special for a while: one screenshot to show what the screen looks like.
        return now - _lastAny >= QuietPeriod ? Take("periodic", now) : null;
    }

    private string Take(string reason, DateTimeOffset now)
    {
        var count = _history.TryGetValue(reason, out var h) ? h.Count : 0;
        _history[reason] = (now, count + 1);
        _lastAny = now;
        return reason;
    }

    private static TimeSpan Backoff(TimeSpan first, int count)
    {
        var wait = first * Math.Pow(2, Math.Min(count - 1, 10));
        return wait < MaxBackoff ? wait : MaxBackoff;
    }

    private static bool Applies(string reason, ScreenshotSignals s) => reason switch
    {
        "levelup" => s.LevelUp,
        "death" => s.Death,
        "unreadable" => !s.StatusReadable,
        "pickup-unrecognized" => s.PickupLineUnread,
        "exp-bonus-unread" => s.ExpBonusUnread,
        "quickslot-unknown-digit" => s.QuickSlotUnknownDigit,
        "quickslot-unknown-icon" => s.QuickSlotUnknownIcon,
        "shop-window" => s.ShopWindowOpened,
        "level-unknown-digit" => s.LevelUnknownDigit,
        "potion" => s.HpOrMpJumped,
        "inventory" => s.InventoryOpen,
        "map" => s.MapChanged,
        "pickup" => s.PickupRecognized,
        _ => false,
    };
}
