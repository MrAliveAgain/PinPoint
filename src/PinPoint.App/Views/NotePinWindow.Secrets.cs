using System.Security.Cryptography;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PinPoint.Core.Security;
using PinPoint.Helpers;
using PinPoint.Services;

namespace PinPoint.Views;

/// <summary>
/// Secrets in notes, like a password manager:
/// <list type="bullet">
/// <item>Select text → <b>Make secret</b>: it becomes a 🔐, encrypted to your Windows account on disk.
/// <b>Copy secret</b> or <b>Show secrets</b> asks for Windows Hello (or your Windows password) first.</item>
/// <item><b>Lock note</b>: the whole note is encrypted and hidden until you unlock it. It locks itself
/// again after a minute left alone.</item>
/// </list>
/// The editor only ever holds the 🔐 version, except while secrets are shown (then it's read-only).
/// </summary>
public sealed partial class NotePinWindow
{
    private static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(30), OpenFor = TimeSpan.FromMinutes(1),
        ClipboardFor = TimeSpan.FromSeconds(30);

    private NoteSecrets _secrets = NoteSecrets.FromStored(string.Empty);
    /// <summary>A locked note: the whole thing is encrypted when stored.</summary>
    private bool _locked;
    /// <summary>While a locked note is shut: its encrypted text (nothing readable is in memory).</summary>
    private string? _lockedBlob;
    /// <summary>Secrets shown in plain text (the editor is read-only meanwhile).</summary>
    private bool _revealed;
    /// <summary>The last encryption of an open locked note, so saving unchanged text doesn't produce new bytes.</summary>
    private (string Inner, string Blob)? _lockCache;
    private DispatcherQueueTimer? _relockTimer;

    private bool IsShut => _locked && _lockedBlob is not null;

    /// <summary>The note as stored: secrets encrypted, a locked note entirely encrypted.</summary>
    public string Text => StoredText;

    /// <summary>Safe to show in lists and pictures: secrets as 🔐.</summary>
    public string TitleText => IsShut ? NoteSecrets.Marker + " Locked note" : _secrets.Display;

    public bool IsLockedNote => _locked;

    private bool IsEmpty => !_locked && string.IsNullOrWhiteSpace(_secrets.Display);

    private string StoredText
    {
        get
        {
            if (IsShut) return _lockedBlob!;
            string inner = _secrets.ToStored();
            if (!_locked) return inner;
            if (_lockCache is { } cache && cache.Inner == inner) return cache.Blob;
            string blob = NoteSecrets.Lock(inner);
            _lockCache = (inner, blob);
            return blob;
        }
    }

    private void LoadText(string stored)
    {
        if (NoteSecrets.IsLocked(stored))
        {
            _locked = true;
            _lockedBlob = stored;
        }
        else
        {
            _secrets = NoteSecrets.FromStored(stored);
        }

        Editor.Text = IsShut ? string.Empty : _secrets.Display;
        Editor.ClearUndoRedoHistory();
        HookSecretMenus();
        UpdateSecureUi();
    }

    /// <summary>Keeps each secret with its 🔐 as the user types (ignores the editor showing secrets or a shut note).</summary>
    private void TrackEdit()
    {
        if (_revealed || IsShut || Editor.Text == _secrets.Display) return;
        _secrets.Edit(Editor.Text);
    }

    // ---- Secrets inside the text --------------------------------------------------------------

    private void MakeSecret()
    {
        if (IsShut || _revealed) return;
        TrackEdit();
        if (!_secrets.MakeSecret(Editor.SelectionStart, Editor.SelectionLength, out int caret))
        {
            FlashHeader(Editor.SelectionLength == 0 ? "Select the text to hide first" : "Can't hide that");
            return;
        }

        Editor.Text = _secrets.Display;
        Editor.ClearUndoRedoHistory(); // undo must not bring the plain text back
        Editor.SelectionStart = caret;
        SaveSecureNow();
        FlashHeader("Hidden as " + NoteSecrets.Marker);
    }

    private async void CopySecret()
    {
        TrackEdit();
        if (_secrets.SecretAt(Editor.SelectionStart, Editor.SelectionLength) is not { } index)
        {
            FlashHeader("Put the cursor next to a " + NoteSecrets.Marker);
            return;
        }

        if (!await SecureGate.VerifyAsync(_hwnd, "Copy a secret from your PinPoint note")) return;
        if (TryReveal(() => _secrets.Reveal(index)) is not { } secret) return;
        SnipStorage.CopySecretToClipboard(secret, ClipboardFor);
        FlashHeader("Secret copied · clears in 30 s");
    }

    private async void ToggleSecretsShown()
    {
        if (_revealed)
        {
            HideSecrets();
            return;
        }

        TrackEdit();
        if (IsShut || _secrets.Count == 0) return;
        if (!await SecureGate.VerifyAsync(_hwnd, "Show the secrets in your PinPoint note")) return;
        if (TryReveal(_secrets.RevealAll) is not { } text) return;

        _revealed = true;
        Editor.IsReadOnly = true;
        Editor.Text = text;
        StartRelock(ShownFor);
        UpdateSecureUi();
        FlashHeader("Secrets shown · read-only for 30 s");
    }

    private void HideSecrets()
    {
        if (!_revealed) return;
        _revealed = false;
        Editor.IsReadOnly = false;
        Editor.Text = _secrets.Display;
        Editor.ClearUndoRedoHistory();
        UpdateSecureUi();
    }

    // ---- Locking the whole note ---------------------------------------------------------------

    /// <summary>Locking needs no check (anyone may hide a note); opening it again does.</summary>
    private void LockNote()
    {
        TrackEdit();
        if (!_locked && IsEmpty)
        {
            FlashHeader("Nothing to lock yet");
            return;
        }

        _locked = true;
        Shut();
        SecureGate.Forget(); // locking by hand means "ask again next time"
    }

    private void Shut()
    {
        if (!_locked || IsShut) return;
        HideSecrets();
        TrackEdit();
        _lockedBlob = StoredText;
        _secrets = NoteSecrets.FromStored(string.Empty);
        _lockCache = null;
        _relockTimer?.Stop();
        Editor.Text = string.Empty;
        Editor.ClearUndoRedoHistory();
        SaveSecureNow();
    }

    private async void UnlockNote()
    {
        if (!IsShut) return;
        if (!await SecureGate.VerifyAsync(_hwnd, "Unlock your PinPoint note")) return;
        if (!IsShut) return;
        string blob = _lockedBlob!;
        if (TryReveal(() => NoteSecrets.Unlock(blob)) is not { } inner) return;

        _secrets = NoteSecrets.FromStored(inner);
        _lockCache = (inner, blob); // unchanged until edited: no rewrite
        _lockedBlob = null;
        Editor.Text = _secrets.Display;
        Editor.ClearUndoRedoHistory();
        StartRelock(OpenFor);
        UpdateSecureUi();
    }

    /// <summary>Turns a locked note back into a normal one (only while it's open, so already checked).</summary>
    private void RemoveLock()
    {
        if (!_locked || IsShut) return;
        TrackEdit();
        _locked = false;
        _lockCache = null;
        _relockTimer?.Stop();
        SaveSecureNow();
    }

    private string? TryReveal(Func<string> reveal)
    {
        try
        {
            return reveal();
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            Core.Diagnostics.Log.Error("Could not decrypt a note secret", ex);
            FlashHeader("Can't open: it was locked on another Windows account");
            return null;
        }
    }

    // ---- Re-locking when left alone -----------------------------------------------------------

    private void StartRelock(TimeSpan after)
    {
        if (_relockTimer is null)
        {
            _relockTimer = DispatcherQueue.CreateTimer();
            _relockTimer.IsRepeating = false;
            _relockTimer.Tick += (_, _) =>
            {
                if (_revealed) HideSecrets();
                if (_locked && !IsShut) StartRelockOrShut();
            };
        }

        _relockTimer.Interval = after;
        RestartTimer(_relockTimer);
    }

    /// <summary>After hiding shown secrets in an open locked note, it still gets its own minute.</summary>
    private void StartRelockOrShut()
    {
        if (_relockTimer!.Interval == OpenFor) Shut();
        else StartRelock(OpenFor);
        UpdateSecureUi();
    }

    /// <summary>Typing or moving the mouse over the note keeps it open (shown secrets still close after 30 s).</summary>
    private void OnNoteActivity()
    {
        if (_relockTimer is { IsRunning: true } && !_revealed && _locked && !IsShut) RestartTimer(_relockTimer);
    }

    // ---- UI ----------------------------------------------------------------------------------

    private void SaveSecureNow()
    {
        _saveTimer.Stop();
        QueueTextSave(); // overwrite the plain text on disk straight away
        UpdateSecureUi();
    }

    private void UpdateSecureUi()
    {
        bool shut = IsShut;
        LockPanel.Visibility = shut ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = shut ? Visibility.Collapsed : Visibility.Visible;
        LockButton.Visibility = _locked ? Visibility.Visible : Visibility.Collapsed;
        LockButtonIcon.Glyph = shut ? "" : "";
        ToolTipService.SetToolTip(LockButton, shut ? "Unlock (Windows Hello or your Windows password)" : "Lock now");
        SaveButton.IsEnabled = !shut;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool _secretMenusHooked;

    private void HookSecretMenus()
    {
        if (_secretMenusHooked) return;
        _secretMenusHooked = true;
        Editor.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => OnNoteActivity()), handledEventsToo: true);
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => OnNoteActivity()), handledEventsToo: true);
        if (Editor.ContextFlyout is TextCommandBarFlyout context) context.Opening += (_, _) => AddSecretCommands(context.SecondaryCommands);
        if (Editor.SelectionFlyout is TextCommandBarFlyout selection) selection.Opening += (_, _) => AddSecretCommands(selection.PrimaryCommands);
    }

    /// <summary>Adds Make secret / Copy secret to the editor's own right-click and selection menus.</summary>
    private void AddSecretCommands(IList<ICommandBarElement> commands)
    {
        foreach (var old in commands.OfType<AppBarButton>().Where(b => "secret".Equals(b.Tag)).ToList()) commands.Remove(old);
        if (IsShut || _revealed) return;
        TrackEdit();
        if (Editor.SelectionLength > 0 && !Editor.SelectedText.Contains(NoteSecrets.Marker, StringComparison.Ordinal))
            commands.Add(SecretCommand("Make secret", "", MakeSecret));
        if (_secrets.SecretAt(Editor.SelectionStart, Editor.SelectionLength) is not null)
            commands.Add(SecretCommand("Copy secret", "", CopySecret));
    }

    private static AppBarButton SecretCommand(string label, string glyph, Action action)
    {
        var button = new AppBarButton { Label = label, Icon = new FontIcon { Glyph = glyph }, Tag = "secret" };
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => action();
        return button;
    }

    private void UpdateSecretMenuItems()
    {
        bool shut = IsShut;
        TrackEdit();
        LockNoteItem.Visibility = _locked ? Visibility.Collapsed : Visibility.Visible;
        UnlockNoteItem.Visibility = shut ? Visibility.Visible : Visibility.Collapsed;
        LockNowItem.Visibility = _locked && !shut ? Visibility.Visible : Visibility.Collapsed;
        RemoveLockItem.Visibility = _locked && !shut ? Visibility.Visible : Visibility.Collapsed;
        MakeSecretItem.IsEnabled = !shut && !_revealed && Editor.SelectionLength > 0;
        CopySecretItem.Visibility = !shut && _secrets.SecretAt(Editor.SelectionStart, Editor.SelectionLength) is not null
            ? Visibility.Visible : Visibility.Collapsed;
        ShowSecretsItem.Visibility = !shut && _secrets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSecretsItem.Text = _revealed ? "Hide secrets" : "Show secrets";
    }

    // ---- For the Pins list ----------------------------------------------------------------------

    public bool IsShutNote => IsShut;

    public void Secure() => LockNote();

    public void Unlock() => UnlockNote();

    public void LockNow() => Shut();

    /// <summary>The note's text as shown (secrets stay 🔐).</summary>
    public void CopyShownText()
    {
        if (IsShut) return;
        TrackEdit();
        SnipStorage.CopyTextToClipboard(_secrets.Display);
    }

    public void Duplicate() => DuplicateRequested?.Invoke(this, EventArgs.Empty);

    public async void SaveAsFile() => await SaveToFileAsync(askForPlace: true);

    public void SetClickThroughFromList(bool enabled) => SetOwnClickThrough(enabled);

    private void LockButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsShut) UnlockNote();
        else LockNote();
    }

    private void UnlockPanelButton_Click(object sender, RoutedEventArgs e) => UnlockNote();
    private void LockNote_Click(object sender, RoutedEventArgs e) => LockNote();
    private void UnlockNote_Click(object sender, RoutedEventArgs e) => UnlockNote();
    private void RemoveLock_Click(object sender, RoutedEventArgs e) => RemoveLock();
    private void MakeSecret_Click(object sender, RoutedEventArgs e) => MakeSecret();
    private void CopySecret_Click(object sender, RoutedEventArgs e) => CopySecret();
    private void ShowSecrets_Click(object sender, RoutedEventArgs e) => ToggleSecretsShown();
}
