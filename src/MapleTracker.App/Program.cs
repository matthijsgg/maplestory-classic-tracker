using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace MapleTracker.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // One instance at a time.
        var updated = args.Any(a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase));
        using var mutex = new Mutex(true, @"Local\MapleTracker.SingleInstance", out var first);
        // Started by an update: the version before it is still closing down. Wait for it.
        if (!first && updated) first = WaitForPreviousToExit(mutex);
        if (!first)
        {
            MessageBox.Show("MapleTracker is already running: look for the orange \"M\" in the tray (notification area).\n\n" +
                            "To change diagnostics, right-click that icon, or choose Exit there first and start it again.",
                "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        var diagnostics = args.Any(a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase)) ||
                          Environment.GetEnvironmentVariable("MAPLETRACKER_DIAG") == "1";
        var app = new TrackerApp(diagnostics, updated);
        return app.Run();
    }

    private static bool WaitForPreviousToExit(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.FromSeconds(60));
        }
        catch (AbandonedMutexException)
        {
            return true; // it exited without letting go: ours now
        }
    }
}
