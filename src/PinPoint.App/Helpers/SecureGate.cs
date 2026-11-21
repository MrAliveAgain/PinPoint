using PinPoint.Core.Diagnostics;
using PinPoint.Core.Security;
using Windows.Security.Credentials.UI;

namespace PinPoint.Helpers;

/// <summary>
/// Asks Windows whether it's really you before a secret is shown or copied: Windows Hello (PIN, fingerprint
/// or face) where it's set up, otherwise your Windows password. Like a password manager, one check covers
/// the next minute, so revealing a few things in a row doesn't keep asking.
/// </summary>
public static class SecureGate
{
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);
    private static DateTime _trustedUntil;
    private static bool _asking;

    public static async Task<bool> VerifyAsync(nint owner, string reason)
    {
        if (DateTime.UtcNow < _trustedUntil) return true;
        if (_asking) return false; // one prompt at a time

        _asking = true;
        try
        {
            bool ok = await AskAsync(owner, reason);
            if (ok) _trustedUntil = DateTime.UtcNow + Grace;
            return ok;
        }
        finally
        {
            _asking = false;
        }
    }

    /// <summary>Ends the grace minute (e.g. when the user locks something again by hand).</summary>
    public static void Forget() => _trustedUntil = default;

    private static async Task<bool> AskAsync(nint owner, string reason)
    {
        try
        {
            if (await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available)
            {
                var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(owner, reason);
                return result == UserConsentVerificationResult.Verified;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Windows Hello check failed, asking for the password instead: {ex.Message}");
        }

        using (AppHost.Current.Pins.DialogInFront())
            return WindowsPasswordCheck.Prompt(owner, "PinPoint", reason);
    }
}
