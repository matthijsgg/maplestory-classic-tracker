namespace MapleTracker.Core.Tracking;

/// <summary>
/// The EXP each level needs in MapleStory Classic, levels 1–99 (from NiaDB's EXP table,
/// https://meowdb.com/msclassic/guides/exp-table-level-1-to-100). Level goals use it to weigh levels by the EXP
/// they take, rather than counting every level as an equal step.
/// </summary>
public static class ExpTable
{
    /// <summary>The highest level the table goes to.</summary>
    public const int MaxLevel = 100;

    /// <summary>
    /// The least a level needs for the status bar to show only a percentage. That starts at about 1M (level 57: 1,031,036);
    /// this is a little lower, as where exactly isn't confirmed. A bar without a number at a lower level is no such bar.
    /// </summary>
    public const long MinPercentOnly = 900_000;

    // EXP from level i + 1 to i + 2.
    private static readonly long[] Need =
    [
        15, 34, 57, 92, 135, 372, 560, 840, 1_242, 1_716,
        2_360, 3_216, 4_200, 5_460, 7_050, 8_840, 11_040, 13_716, 16_680, 20_216,
        24_402, 28_980, 34_320, 40_512, 47_216, 54_900, 63_666, 73_080, 83_720, 95_700,
        108_480, 122_760, 138_666, 155_540, 174_216, 194_832, 216_600, 240_500, 266_682, 294_216,
        324_240, 356_916, 391_160, 428_280, 468_450, 510_420, 555_680, 604_416, 655_200, 709_716,
        748_608, 789_631, 832_902, 878_545, 926_689, 977_471, 1_031_036, 1_087_536, 1_147_132, 1_209_994,
        1_276_301, 1_346_242, 1_420_016, 1_497_832, 1_579_913, 1_666_492, 1_757_815, 1_854_143, 1_955_750, 2_062_925,
        2_175_973, 2_295_216, 2_420_993, 2_553_663, 2_693_603, 2_841_212, 2_996_910, 3_161_140, 3_334_370, 3_517_093,
        3_709_829, 3_913_127, 4_127_566, 4_353_756, 4_592_341, 4_844_001, 5_109_452, 5_389_449, 5_684_790, 11_938_059,
        25_069_923, 52_646_838, 110_558_359, 232_172_553, 487_562_361, 1_023_880_958, 2_150_150_011, 4_515_315_023, 9_482_161_548,
    ];

    // Total EXP from level 1 to level i + 1.
    private static readonly long[] Total = Totals();

    private static long[] Totals()
    {
        var total = new long[Need.Length + 1];
        for (var i = 0; i < Need.Length; i++) total[i + 1] = total[i] + Need[i];
        return total;
    }

    /// <summary>EXP from <paramref name="level"/> to the next; null outside 1–99.</summary>
    public static long? ToNext(int level) => level >= 1 && level < MaxLevel ? Need[level - 1] : null;

    /// <summary>Total EXP from level 1 to reaching <paramref name="level"/>; null outside 1–100.</summary>
    public static long? ToReach(int level) => level >= 1 && level <= MaxLevel ? Total[level - 1] : null;

    /// <summary>Total EXP from level 1 to <paramref name="percent"/>% into <paramref name="level"/>; null outside 1–99.</summary>
    public static double? At(int level, double percent) =>
        ToReach(level) is { } reach && ToNext(level) is { } next ? reach + Math.Clamp(percent, 0, 100) / 100 * next : null;
}
