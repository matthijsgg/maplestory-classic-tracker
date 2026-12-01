namespace MapleTracker.Core;

public static class AppInfo
{
    public const string Name = "maplestory-classic-tracker";
    public const string Version = "0.1.0";

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);

    public static string CacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name, "cache");
}
