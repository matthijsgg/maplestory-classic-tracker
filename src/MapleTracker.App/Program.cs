using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Velopack;

namespace MapleTracker.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First, before anything else: the installer starts MapleTracker briefly with its own arguments when it installs,
        // updates or uninstalls it, and this answers them and exits. Started normally (or from a development build), it
        // does nothing.
        VelopackApp.Build().Run();

        // One instance at a time.
        using var mutex = new Mutex(true, @"Local\MapleTracker.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show("MapleTracker is already running: look for the orange \"M\" in the tray (notification area).\n\n" +
                            "To change diagnostics, right-click that icon, or choose Exit there first and start it again.",
                "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        var diagnostics = args.Any(a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase)) ||
                          Environment.GetEnvironmentVariable("MAPLETRACKER_DIAG") == "1";
        var app = new TrackerApp(diagnostics);
        return app.Run();
    }
}
