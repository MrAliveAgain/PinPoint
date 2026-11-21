using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PinPoint.Helpers;

namespace PinPoint.Views;

/// <summary>
/// Secure snips: hidden behind a lock until Windows Hello (or your Windows password) says it's you, and
/// stored encrypted to your Windows account. Securing one also deletes its auto-saved copy in Pictures.
/// It locks itself again after a minute left alone. Board pictures always show it as a lock.
/// </summary>
public sealed partial class ImagePinWindow
{
    private static readonly TimeSpan SecureOpenFor = TimeSpan.FromMinutes(1);

    private bool _secure;
    private bool _shut;
    private DispatcherQueueTimer? _secureTimer;
    private bool _secureHooked;

    /// <summary>Secure: stored encrypted, shown only after a Windows check.</summary>
    public bool IsSecure => _secure;

    /// <summary>Secure and currently locked shut.</summary>
    public bool IsShut => _secure && _shut;

    /// <summary>Raised when the snip becomes secure or stops being secure (its stored image is rewritten).</summary>
    public event EventHandler? SecureChanged;

    /// <summary>A secure snip coming back from a board, undo or restart: starts shut.</summary>
    public void RestoreSecure(bool secure)
    {
        if (!secure) return;
        _secure = true;
        Shut();
    }

    private void MakeSecure()
    {
        if (_secure) return;
        _secure = true;
        string? removed = DeleteSavedCopy();
        Shut();
        SecureGate.Forget();
        SecureChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        ShowBadge(removed is null ? "Secured" : "Secured · its copy in Pictures was deleted", 2.5);
    }

    private void StopSecuring()
    {
        if (!_secure || _shut) return;
        _secure = false;
        _secureTimer?.Stop();
        SecureChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        ShowBadge("No longer secured");
    }

    private void Shut()
    {
        HookSecureActivity();
        _shut = true;
        _secureTimer?.Stop();
        SetTextMode(false);
        SetDrawMode(false);
        PinImage.Opacity = 0;
        InkLayer.Visibility = Visibility.Collapsed;
        DrawModeButton.Visibility = TextModeButton.Visibility = Visibility.Collapsed;
        SecureOverlay.Visibility = Visibility.Visible;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async void UnlockSecure()
    {
        if (!IsShut) return;
        if (!await SecureGate.VerifyAsync(_hwnd, "Show your secured PinPoint snip")) return;
        if (!IsShut) return;

        _shut = false;
        PinImage.Opacity = 1;
        InkLayer.Visibility = Visibility.Visible;
        DrawModeButton.Visibility = Visibility.Visible;
        if (HasText) TextModeButton.Visibility = Visibility.Visible;
        SecureOverlay.Visibility = Visibility.Collapsed;
        RestartSecureTimer();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void LockSecureNow()
    {
        Shut();
        SecureGate.Forget();
    }

    /// <summary>Removes the PNG PinPoint auto-saved when it was snipped (a plain copy would defeat the lock).</summary>
    private string? DeleteSavedCopy()
    {
        if (SavedPath is not { } path) return null;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            SavedPath = null;
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Core.Diagnostics.Log.Warn($"Could not delete the saved copy of a secured snip: {ex.Message}");
            return null;
        }
    }

    private void RestartSecureTimer()
    {
        if (_secureTimer is null)
        {
            _secureTimer = DispatcherQueue.CreateTimer();
            _secureTimer.IsRepeating = false;
            _secureTimer.Interval = SecureOpenFor;
            _secureTimer.Tick += (_, _) => Shut();
        }

        _secureTimer.Stop();
        _secureTimer.Start();
    }

    private void HookSecureActivity()
    {
        if (_secureHooked) return;
        _secureHooked = true;
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) =>
        {
            if (_secure && !_shut) RestartSecureTimer();
        }), handledEventsToo: true);
    }

    private void UpdateSecureMenu()
    {
        bool shut = IsShut;
        SecureItem.Visibility = _secure ? Visibility.Collapsed : Visibility.Visible;
        UnlockSecureItem.Visibility = shut ? Visibility.Visible : Visibility.Collapsed;
        LockSecureItem.Visibility = _secure && !shut ? Visibility.Visible : Visibility.Collapsed;
        StopSecuringItem.Visibility = _secure && !shut ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in new[] { CopyItem, CopyTextItem, SelectTextItem, DrawItem, SaveAsItem })
            item.IsEnabled = !shut;
    }

    // ---- For the Pins list ----------------------------------------------------------------------

    public void Secure() => MakeSecure();

    public void Unlock() => UnlockSecure();

    public void LockNow() => LockSecureNow();

    public async void CopyImage() => await CopyAsync();

    public void SaveAsFile() => SaveAs_Click(this, new RoutedEventArgs());

    private void Secure_Click(object sender, RoutedEventArgs e) => MakeSecure();
    private void UnlockSecure_Click(object sender, RoutedEventArgs e) => UnlockSecure();
    private void LockSecure_Click(object sender, RoutedEventArgs e) => LockSecureNow();
    private void StopSecuring_Click(object sender, RoutedEventArgs e) => StopSecuring();
}
