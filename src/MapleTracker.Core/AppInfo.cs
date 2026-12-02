namespace MapleTracker.Core;

public static class AppInfo
{
    public const string Name = "maplestory-classic-tracker";
    public const string Version = "0.1.0";

    /// <summary>The public project page, sent to meowdb.com in the User-Agent as NiaDB requires.</summary>
    public const string ProjectUrl = "https://github.com/matthijsgg/maplestory-classic-tracker";

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);

    public static string CacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name, "cache");
}
