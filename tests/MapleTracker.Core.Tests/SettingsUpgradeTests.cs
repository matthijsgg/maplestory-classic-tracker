using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tests;

public class SettingsUpgradeTests
{
    [Theory]
    [InlineData(250, 100)] // the old default, saved before 100 ms was: the pickup log missed lines in busy fights
    [InlineData(400, 400)] // anything else stays
    public void The_old_change_check_default_becomes_the_new_one(int saved, int loaded)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mt-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, $$"""{ "ChangeCheckIntervalMs": {{saved}} }""");
            Assert.Equal(loaded, new SettingsStore(path).Load().ChangeCheckIntervalMs);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
