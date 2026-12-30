using System;
using System.Security.Cryptography;
using System.Text;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing.Pool;

namespace MapleTracker.App;

/// <summary>
/// Keeps an API key (Cozy Markets) or the sharing install's secret encrypted in settings.json with Windows' DPAPI, for the
/// Windows user who made it: a copy of the settings file, or the data folder sent along with a diag.log, doesn't give it away.
/// </summary>
internal static class ApiKeyProtection
{
    // Ties the encrypted key to this use, so another program's DPAPI blob can't be passed off as it.
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("maplestory-classic-tracker/cozy-markets-key/v1");
    private static readonly byte[] PoolPurpose = Encoding.UTF8.GetBytes("maplestory-classic-tracker/pool-install-secret/v1");

    public static string Protect(string key) => Protect(key, Purpose);

    /// <summary>The key, or null when there is none or it can't be decrypted (another Windows user, another PC).</summary>
    public static string? Unprotect(string? stored) => Unprotect(stored, Purpose);

    private static string Protect(string key, byte[] purpose) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), purpose, DataProtectionScope.CurrentUser));

    private static string? Unprotect(string? stored, byte[] purpose)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The sharing install's secret, kept in <see cref="PoolSettings.ProtectedSecret"/>.</summary>
    public sealed class PoolSecret(AppSettings settings) : IPoolSecret
    {
        public string? Read() => Unprotect(settings.Pool.ProtectedSecret, PoolPurpose);

        public void Write(string? secret) => settings.Pool.ProtectedSecret = secret is null ? null : Protect(secret, PoolPurpose);
    }
}
