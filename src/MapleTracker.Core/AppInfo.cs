using System.Reflection;

namespace MapleTracker.Core;

public static class AppInfo
{
    public const string Name = "maplestory-classic-tracker";

    /// <summary>The GitHub repository: its releases are where updates come from.</summary>
    public const string Repository = "matthijsgg/maplestory-classic-tracker";

    /// <summary>The public project page, sent in the User-Agent so sites can see who is asking.</summary>
    public const string ProjectUrl = "https://github.com/" + Repository;

    /// <summary>
    /// The version this program was built as: "0.1.4" for a release (the tag, without its "v"), "0.0.0" for a
    /// development build. Set by Directory.Build.props, or by <c>build.ps1 -Version</c>.
    /// </summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>Built as a release (from a tag): only then does it look for updates.</summary>
    public static bool IsReleaseBuild => Updates.AppVersion.TryParse(Version, out var v) && v > Updates.AppVersion.Zero;

    /// <summary>
    /// The data folder: %APPDATA%\maplestory-classic-tracker, or MAPLETRACKER_DATA_DIR when set (development: run the
    /// app against FakeGame without touching your own settings and sessions).
    /// </summary>
    public static string SettingsDirectory =>
        Environment.GetEnvironmentVariable("MAPLETRACKER_DATA_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);

    public static string CacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name, "cache");

    private static string ReadVersion()
    {
        // "0.1.4+3f2c…": the part after '+' is the commit the build came from.
        var informational = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = informational?.Split('+')[0].Trim();
        return string.IsNullOrEmpty(version) ? "0.0.0" : version;
    }
}
