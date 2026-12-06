namespace MapleTracker.Core.Updates;

/// <summary>
/// Puts a new MapleTracker.exe in place of the running one. Windows won't overwrite a running program, but it does let
/// it be renamed: the running exe becomes MapleTracker.exe.old, the new one takes its name, and the next start removes
/// the .old one (<see cref="CleanUp"/>).
/// </summary>
public static class ExeSwap
{
    public static string OldPath(string exe) => exe + ".old";

    public static string NewPath(string exe) => exe + ".new";

    /// <summary>Swaps <paramref name="newExe"/> in for <paramref name="exe"/>. On failure, <paramref name="exe"/> is as it was.</summary>
    /// <exception cref="IOException">or <see cref="UnauthorizedAccessException"/>: the folder can't be written to.</exception>
    public static void Install(string exe, string newExe)
    {
        var old = OldPath(exe);
        if (File.Exists(old)) File.Delete(old); // a leftover from an update whose clean-up didn't run
        File.Move(exe, old);
        try
        {
            File.Move(newExe, exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>Removes what an update left next to <paramref name="exe"/>. True when nothing is left.</summary>
    public static bool CleanUp(string exe)
    {
        var clean = true;
        foreach (var path in new[] { OldPath(exe), NewPath(exe) })
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                clean = false; // the old program hasn't quite exited yet
            }
        }
        return clean;
    }
}
