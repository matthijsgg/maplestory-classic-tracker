using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Diagnostics;

/// <summary>How the messages counted from a pickup log compare with the messages that really appeared.</summary>
/// <param name="Right">Counted messages matched to a real one, in order.</param>
/// <param name="Missed">Real messages not counted.</param>
/// <param name="Extra">Counted messages that match no real one (double counts, misreads).</param>
/// <param name="NamesExact">Of the right item messages, how many have the item's name exactly as in the truth.</param>
public sealed record PickupScore(int Truth, int Counted, int Right, int Missed, int Extra, int Items, int NamesExact)
{
    /// <summary>Share of the real messages counted right.</summary>
    public double Accuracy => Truth == 0 ? 1 : (double)Right / Truth;

    public override string ToString() =>
        $"{Right} of {Truth} right ({Accuracy:P1}), {Missed} missed, {Extra} extra; item names exact {NamesExact}/{Items}";

    /// <summary>A message as diag.log and truth files write it: "Exp 10", "Mesos 14", "Item 1 Tree Branch".</summary>
    public static string Describe(PickupEvent e) =>
        $"{e.Kind} {e.Amount}{(e.ItemName is null ? "" : " " + e.ItemName)}";

    /// <summary>The reverse of <see cref="Describe"/>; null if it isn't one.</summary>
    public static PickupEvent? ParseDescription(string text)
    {
        var parts = text.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !Enum.TryParse<PickupKind>(parts[0], ignoreCase: true, out var kind) ||
            !long.TryParse(parts[1], out var amount)) return null;
        if (kind == PickupKind.Item) return parts.Length == 3 ? new PickupEvent(kind, amount, parts[2]) : null;
        return parts.Length == 2 ? new PickupEvent(kind, amount) : null;
    }

    /// <summary>
    /// Matches counted messages to real ones in order (longest common subsequence). A counted item matches a
    /// real one with the same quantity whose name it could be a reading of ('?' for unknown letters, the
    /// start cut off), so a misread name still counts as a right count; <see cref="NamesExact"/> tells those apart.
    /// </summary>
    public static PickupScore Compare(IReadOnlyList<PickupEvent> truth, IReadOnlyList<PickupEvent> counted)
    {
        int n = truth.Count, m = counted.Count;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        for (var j = m - 1; j >= 0; j--)
            lcs[i, j] = Same(truth[i], counted[j]) ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        int right = 0, items = 0, exact = 0;
        for (int i = 0, j = 0; i < n && j < m;)
        {
            if (Same(truth[i], counted[j]) && lcs[i, j] == lcs[i + 1, j + 1] + 1)
            {
                right++;
                if (truth[i].Kind == PickupKind.Item)
                {
                    items++;
                    if (string.Equals(truth[i].ItemName, counted[j].ItemName, StringComparison.Ordinal)) exact++;
                }
                i++;
                j++;
            }
            else if (lcs[i + 1, j] >= lcs[i, j + 1]) i++;
            else j++;
        }
        return new PickupScore(n, m, right, n - right, m - right, items, exact);
    }

    private static bool Same(PickupEvent real, PickupEvent read) =>
        real.Kind == read.Kind && real.Amount == read.Amount &&
        (real.Kind != PickupKind.Item || FuzzyText.SameName(read.ItemName!, real.ItemName!, allowCutStart: true));
}
