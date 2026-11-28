namespace PinPoint.Commands;

/// <summary>
/// A user-invokable action. Registering one gives it a rebindable global shortcut on the
/// Settings page and (optionally) a tray-menu entry — the main extension point for new features.
/// </summary>
public sealed class AppCommand
{
    /// <summary>Stable id; used as the settings key, so never rename a shipped one.</summary>
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string Description { get; init; }

    /// <summary>Segoe Fluent Icons glyph.</summary>
    public string Glyph { get; init; } = "";

    /// <summary>
    /// Optional small glyph drawn in the icon's corner, so variants of one thing read apart at a glance
    /// (New note vs Hide notes: the note icon, plus a little crossed-out eye).
    /// </summary>
    public string? BadgeGlyph { get; init; }

    public string? DefaultHotkey { get; init; }

    public bool ShowInTray { get; init; } = true;

    /// <summary>For toggle commands: current state (shown as a check mark in the tray).</summary>
    public Func<bool>? IsChecked { get; init; }

    public Func<bool>? CanExecute { get; init; }

    public required Action Execute { get; init; }
}

public static class CommandIds
{
    public const string PinActiveWindow = "pinActiveWindow";
    public const string SnipAndPin = "snipAndPin";
    public const string ToggleSeries = "toggleSeries";
    public const string StartSeries = "startSeries";
    public const string EndSeries = "endSeries";
    public const string QuickShot = "quickShot";
    public const string OpenSeriesFolder = "openSeriesFolder";
    public const string NewNote = "newNote";
    public const string NewTimer = "newTimer";
    public const string PinCopiedImage = "pinCopiedImage";
    public const string ToggleHideAll = "toggleHideAll";
    public const string ToggleHideNotes = "toggleHideNotes";
    public const string ToggleHideSnips = "toggleHideSnips";
    public const string ToggleHideWindows = "toggleHideWindows";
    public const string HidePinUnderMouse = "hidePinUnderMouse";
    public const string PeekPins = "peekPins";
    public const string NextPin = "nextPin";
    public const string LiftUnderMouse = "liftUnderMouse";
    public const string PreviousPin = "previousPin";
    public const string PinsToFront = "pinsToFront";
    public const string FadeAllPins = "fadeAllPins";
    public const string UnfadeAllPins = "unfadeAllPins";
    public const string UndoClose = "undoClosePin";
    public const string RedoClose = "redoClosePin";
    public const string ToggleClickThrough = "toggleClickThrough";
    public const string CloseAllSnips = "closeAllSnips";
    public const string MoreOpaque = "pinsMoreOpaque";
    public const string MoreTransparent = "pinsMoreTransparent";
}

public sealed class CommandRegistry
{
    private readonly List<AppCommand> _commands = [];

    public IReadOnlyList<AppCommand> All => _commands;

    public void Add(AppCommand command)
    {
        if (_commands.Exists(c => c.Id == command.Id))
            throw new InvalidOperationException($"Command '{command.Id}' is already registered.");
        _commands.Add(command);
    }

    public AppCommand Get(string id) => _commands.Find(c => c.Id == id)
        ?? throw new KeyNotFoundException($"Unknown command '{id}'.");
}
