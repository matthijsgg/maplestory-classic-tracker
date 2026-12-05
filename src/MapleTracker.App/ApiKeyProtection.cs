using System;
using System.Security.Cryptography;
using System.Text;

namespace MapleTracker.App;

/// <summary>
/// Keeps an API key (Cozy Markets) encrypted in settings.json with Windows' DPAPI, for the Windows user who entered it:
/// a copy of the settings file, or the data folder sent along with a diag.log, doesn't give the key away.
/// </summary>
internal static class ApiKeyProtection
{
    // Ties the encrypted key to this use, so another program's DPAPI blob can't be passed off as it.
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("maplestory-classic-tracker/cozy-markets-key/v1");

    public static string Protect(string key) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Purpose, DataProtectionScope.CurrentUser));

    /// <summary>The key, or null when there is none or it can't be decrypted (another Windows user, another PC).</summary>
    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
