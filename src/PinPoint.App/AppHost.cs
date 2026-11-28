using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PinPoint.Commands;
using PinPoint.Core.Diagnostics;
using PinPoint.Core.Hotkeys;
using PinPoint.Core.Interop;
using PinPoint.Core.Shell;
using PinPoint.Helpers;
using PinPoint.Services;
using PinPoint.Views;

namespace PinPoint;

/// <summary>
/// Composition root: creates and wires every service, owns the tray icon, hotkeys and the
/// manager window. To add a feature, add a service here and register an <see cref="AppCommand"/>.
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly Dictionary<string, Hotkey> _hotkeyConflicts = new(StringComparer.Ordinal);
    private MessageWindow? _messageWindow;
    private TrayIcon? _tray;
    private ManagerWindow? _manager;
    private bool _disposed;

    public AppHost(DispatcherQueue dispatcher)
    {
        Current = this;
        Dispatcher = dispatcher;
        Settings = new SettingsService(dispatcher);
        Notifier = new Notifier(Settings);
        Storage = new SnipStorage(Settings);
        Ocr = new OcrService();
        Pins = new PinManager(dispatcher, Settings, Storage, Ocr, Notifier);
        Snips = new SnipService(Pins, Storage, Settings, Notifier);
        Series = new SeriesService(Pins, Storage, Settings, Notifier);
        Snips.SeriesPath = Series.NextPath;
        Snips.Series = Series;
        Boards = new BoardService(dispatcher, Pins, Settings);
        RegisterCommands();
        QuickSlots = new QuickSlots(dispatcher, Settings, Commands, Pins);

        // The primary glass drop takes its colour from the chosen Gleam light, live.
    }

    public QuickSlots QuickSlots { get; }

    /// <summary>For XAML pages, which the Frame constructs without arguments.</summary>
    public static AppHost Current { get; private set; } = null!;

    public DispatcherQueue Dispatcher { get; }

    public SettingsService Settings { get; }

    public Notifier Notifier { get; }

    public SnipStorage Storage { get; }

    public OcrService Ocr { get; }

    public PinManager Pins { get; }

    public SnipService Snips { get; }

    public SeriesService Series { get; }

    public BoardService Boards { get; }

    public CommandRegistry Commands { get; } = new();

    public HotkeyService? Hotkeys { get; private set; }

    /// <summary>Commands whose shortcut is taken by another app.</summary>
    public IReadOnlyDictionary<string, Hotkey> HotkeyConflicts => _hotkeyConflicts;

    public event EventHandler? HotkeysChanged;

    public void Start()
    {
        NativeTheme.EnableDarkMenus();

        _messageWindow = new MessageWindow();
        Hotkeys = new HotkeyService(_messageWindow);
        ApplyHotkeys();

        _tray = new TrayIcon(_messageWindow, WindowHelpers.IconPath, "PinPoint") { MenuFactory = BuildTrayMenu };
        _tray.Invoked += () => ShowManager();

        Pins.RestoreNotes(); // notes that were open last time come back where they were
        QuickSlots.RestoreIfVisible();
        // Developer check: PinPoint.exe --show-quick-slots opens them (and remembers it like the toggle).
        if (Environment.GetCommandLineArgs().Contains("--show-quick-slots")) QuickSlots.Show();
        _ = Boards.RestoreLastAsync(); // and so does the board you were working on

        // Last line of defence: never leave other apps' windows topmost/transparent behind us.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreExternalWindows();
    }

    /// <summary>(Re)registers every command's shortcut from settings.</summary>
    public void ApplyHotkeys()
    {
        if (Hotkeys is null) return;

        _hotkeyConflicts.Clear();
        foreach (var command in Commands.All)
        {
            var hotkey = Settings.GetHotkey(command);
            if (!Hotkeys.Register(command.Id, hotkey, command.Execute) && hotkey is { } taken)
                _hotkeyConflicts[command.Id] = taken;
        }

        HotkeysChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ShowManager(string? page = null)
    {
        if (_disposed) return;

        if (_manager is null)
        {
            _manager = new ManagerWindow();
            _manager.Closed += OnManagerClosed;
        }

        _manager.ShowAndActivate(page);
    }

    /// <summary>Runs an action by its id (from "PinPoint.exe --run id"). Unknown ids are logged, not fatal.</summary>
    public void RunCommand(string id)
    {
        var command = Commands.All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (command is null)
        {
            Log.Warn($"--run: no action called '{id}'");
            return;
        }

        Log.Info($"--run {command.Id}");
        command.Execute();
    }

    public void Exit()
    {
        Log.Info("Exiting");
        Dispose();
        Application.Current.Exit();
    }

    public void RestoreExternalWindows()
    {
        try
        {
            Pins.RestoreExternalWindows();
        }
        catch (Exception ex)
        {
            Log.Error("Restore failed", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Boards.FlushForExit(); // before pins close: the open board is saved as it looks right now
        Settings.Flush();
        _manager?.Close();
        QuickSlots.Close();
        Pins.Dispose();
        Snips.Close();
        Notifier.Close();
        _tray?.Dispose();
        Hotkeys?.Dispose();
        _messageWindow?.Dispose();
    }

    private void RegisterCommands()
    {
        Commands.Add(new AppCommand
        {
            Id = CommandIds.PinActiveWindow,
            Title = "Pin active window",
            Description = "Keep the window you're using on top of everything. Press again to unpin.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+P",
            ShowInTray = false, // the tray itself is the active window when its menu is open
            Execute = Pins.TogglePinForegroundWindow,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.SnipAndPin,
            Title = "Snip & pin",
            Description = "Grab any part of the screen and pin it on top instantly.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+S",
            Execute = Snips.Start,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.StartSeries,
            Title = "Start a series",
            Description = "Every snip and quick shot after this is saved, numbered, into one new folder (named after the page or app you're in). Pressed during a series, it starts a fresh one.",
            Glyph = "\uE7C8",
            DefaultHotkey = "Ctrl+Alt+Home",
            ShowInTray = false,
            Execute = Series.Start,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.EndSeries,
            Title = "End the series",
            Description = "Finish the series: the last snip is saved (drawing and all) and the folder is complete.",
            Glyph = "\uE73E",
            DefaultHotkey = "Ctrl+Alt+End",
            ShowInTray = false,
            Execute = Series.End,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.ToggleSeries,
            Title = "Series",
            Description = "Start a series, or end the one that's running (for the tray and quick slots).",
            Glyph = "\uE7C8",
            IsChecked = () => Series.IsRecording,
            Execute = Series.Toggle,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.QuickShot,
            Title = "Quick shot",
            Description = "Save the whole screen under your mouse in one press, nothing to select. Goes into the open series, or else your snips folder.",
            Glyph = "\uE722",
            DefaultHotkey = "Ctrl+Alt+Q",
            Execute = Series.QuickShot,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.OpenSeriesFolder,
            Title = "Open series folder",
            Description = "Open the folder of the last series (or your snips folder).",
            Glyph = "\uE838",
            Execute = Series.OpenLastFolder,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.NewNote,
            Title = "New note",
            Description = "Open a blank note that floats on top. It saves as you type and comes back after a restart.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+N",
            Execute = Pins.CreateNote,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.NewTimer,
            Title = "New timer",
            Description = "Pin a small stopwatch or countdown on top. Right-click it to switch modes or pick a time.",
            Glyph = "",
            Execute = Pins.CreateTimer,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.PinCopiedImage,
            Title = "Pin copied image",
            Description = "Pin a picture you've copied (from a browser, an image viewer, a screenshot, or image files in Explorer) on top, like a snip. You can also drag image files onto this window.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+I", // not V: Office uses Ctrl+Alt+V for Paste Special
            Execute = Snips.PinFromClipboard,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.ToggleHideAll,
            Title = "Hide all pins",
            Description = "Clear every pin out of the way, then bring them all back.",
            Glyph = "\uED1A",
            DefaultHotkey = "Ctrl+Alt+H",
            IsChecked = () => Pins.IsAnyHidden,
            CanExecute = () => Pins.HasPins,
            Execute = Pins.ToggleHidden,
        });

        // No default shortcuts (free to bind on the Settings page, so nothing clashes with games).
        Commands.Add(new AppCommand
        {
            Id = CommandIds.ToggleHideNotes,
            Title = "Hide all notes",
            Description = "Hide every note (snips stay), then bring them back.",
            Glyph = "\uE70B",
            BadgeGlyph = "\uED1A",
            IsChecked = () => Pins.AreNotesHidden,
            CanExecute = () => Pins.HasNotesOpen,
            Execute = Pins.ToggleNotesHidden,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.ToggleHideSnips,
            Title = "Hide all snips",
            Description = "Hide every pinned screenshot (notes stay), then bring them back.",
            Glyph = "\uE7A8",
            BadgeGlyph = "\uED1A",
            IsChecked = () => Pins.AreSnipsHidden,
            CanExecute = () => Pins.HasSnips,
            Execute = Pins.ToggleSnipsHidden,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.ToggleHideWindows,
            Title = "Hide pinned windows",
            Description = "Hide every app window you've pinned on top (snips and notes stay), then bring them back.",
            Glyph = "\uE737",
            BadgeGlyph = "\uED1A",
            IsChecked = () => Pins.AreWindowsHidden,
            CanExecute = () => Pins.HasWindowPins,
            Execute = Pins.ToggleWindowsHidden,
        });

        Commands.Add(new AppCommand
        {
            Id = Services.QuickSlots.ToggleCommandId,
            Title = "Quick slots",
            Description = "Floating glass buttons for any PinPoint action, one click each. Right-click a slot to pick its action; drag to move them.",
            Glyph = "",
            IsChecked = () => QuickSlots.IsVisible,
            Execute = () => QuickSlots.Toggle(),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.PeekPins,
            Title = "Peek past pins",
            Description = "Slide your snips, notes and timers out to the screen edges to get at what's under them. Tap to toggle; hold to peek just while held.",
            Glyph = "\uE7C4", // windows stepping aside (not the eye: that's Hide all)
            DefaultHotkey = "Ctrl+Alt+D", // D for desktop, like Win+D. (Space was taken by another app here; P is Pin window.)
            IsChecked = () => Pins.IsPeeking,
            CanExecute = () => Pins.HasPins,
            Execute = Pins.PeekFromShortcut,
        });
        Pins.PeekKey = () => Settings.GetHotkey(Commands.Get(CommandIds.PeekPins))?.Key;

        Commands.Add(new AppCommand
        {
            Id = CommandIds.PinsToFront,
            Title = "Bring pins to front",
            Description = "Lift every pin back on top, for pins buried under other pins or windows.",
            Glyph = "",
            BadgeGlyph = "",
            CanExecute = () => Pins.HasPins,
            Execute = Pins.BringAllToFront,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.LiftUnderMouse,
            Title = "Lift window under mouse",
            Description = "Bring the app window your mouse is over to the very front (marked with a coloured border); press again over it to put it back.",
            Glyph = "",
            BadgeGlyph = "",
            DefaultHotkey = "Ctrl+Alt+L",
            ShowInTray = false,
            Execute = Pins.ToggleLiftUnderMouse,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.NextPin,
            Title = "Next pin",
            Description = "Bring the next pin to the front, cycling through them (like Alt+Tab, just for pins).",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+Right",
            ShowInTray = false,
            Execute = () => Pins.CyclePins(+1),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.PreviousPin,
            Title = "Previous pin",
            Description = "Bring the previous pin to the front, cycling backwards.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+Left",
            ShowInTray = false,
            Execute = () => Pins.CyclePins(-1),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.FadeAllPins,
            Title = "Fade all pins",
            Description = "Make every pin a step more see-through at once.",
            Glyph = "",
            BadgeGlyph = "",
            CanExecute = () => Pins.HasPins,
            Execute = () => Pins.NudgeAllOpacity(-1),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.UnfadeAllPins,
            Title = "Unfade all pins",
            Description = "Make every pin a step more solid at once.",
            Glyph = "",
            BadgeGlyph = "",
            CanExecute = () => Pins.HasPins,
            Execute = () => Pins.NudgeAllOpacity(+1),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.HidePinUnderMouse,
            Title = "Hide pin under mouse",
            Description = "Hide the snip, note or timer your mouse is over. Press it with the mouse off your pins to bring the hidden ones back.",
            Glyph = "\uE8B0",
            BadgeGlyph = "\uED1A",
            ShowInTray = false,
            Execute = Pins.HidePinUnderMouse,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.UndoClose,
            Title = "Undo",
            Description = "Step back: undo the last move, resize or zoom of a pin, or bring back the one you closed (middle-click happens). Press again to keep going back.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+Z",
            CanExecute = () => Pins.CanUndoClose,
            Execute = Pins.UndoClose,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.RedoClose,
            Title = "Redo",
            Description = "Step forward again after an Undo.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+Y",
            ShowInTray = false,
            CanExecute = () => Pins.CanRedoClose,
            Execute = Pins.RedoClose,
        });

        Pins.UndoShortcut = () => Settings.GetHotkey(Commands.Get(CommandIds.UndoClose))?.ToDisplayString();

        Commands.Add(new AppCommand
        {
            Id = CommandIds.ToggleClickThrough,
            Title = "Click-through pins",
            Description = "Let clicks pass through pins to the game underneath.",
            Glyph = "",
            DefaultHotkey = "Ctrl+Alt+G",
            IsChecked = () => Pins.IsClickThrough,
            CanExecute = () => Pins.HasPins,
            Execute = Pins.ToggleClickThrough,
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.MoreTransparent,
            Title = "Fade pin",
            Description = "Press to make the pin under your mouse more see-through, or every pin if the mouse isn't over one. Works on pinned windows too. (On a snip you can also hold right-click and scroll.)",
            Glyph = "\uE706",
            BadgeGlyph = "\uE738",
            DefaultHotkey = "Ctrl+Alt+Down",
            ShowInTray = false,
            Execute = () => Pins.NudgeOpacity(-1),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.MoreOpaque,
            Title = "Unfade pin",
            Description = "Press to make the pin under your mouse more solid again, or every pin if the mouse isn't over one.",
            Glyph = "\uE706",
            BadgeGlyph = "\uE710",
            DefaultHotkey = "Ctrl+Alt+Up",
            ShowInTray = false,
            Execute = () => Pins.NudgeOpacity(+1),
        });

        Commands.Add(new AppCommand
        {
            Id = CommandIds.CloseAllSnips,
            Title = "Close all snips",
            Description = "Close every pinned snip (saved files are kept).",
            Glyph = "",
            CanExecute = () => Pins.HasSnips,
            Execute = Pins.CloseAllSnips,
        });
    }

    private List<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>();
        foreach (var command in Commands.All.Where(c => c.ShowInTray))
        {
            string text = Settings.GetHotkey(command) is { } hotkey ? $"{command.Title}\t{hotkey.ToDisplayString()}" : command.Title;
            items.Add(new TrayMenuItem(text, Deferred(command.Execute),
                IsChecked: command.IsChecked?.Invoke() ?? false,
                IsEnabled: command.CanExecute?.Invoke() ?? true));
        }

        items.Add(new TrayMenuItem("All notes at 50% opacity", Deferred(Pins.ToggleNotesHalfFaded),
            IsChecked: Pins.AreNotesHalfFaded, IsEnabled: Pins.HasNotesOpen));

        items.Add(new TrayMenuItem("Snip after a delay")
        {
            Children = [.. new[] { 3, 5, 10 }.Select(s => new TrayMenuItem($"In {s} seconds", Deferred(() => Snips.StartAfter(s))))],
        });

        items.Add(TrayMenuItem.Separator);
        items.Add(new TrayMenuItem("Open snips folder", Deferred(Storage.OpenFolder)));
        items.Add(new TrayMenuItem("Boards") { Children = BuildBoardsMenu(Deferred) });
        items.Add(new TrayMenuItem("Open PinPoint", Deferred(() => ShowManager())));
        items.Add(new TrayMenuItem("Settings", Deferred(() => ShowManager(ManagerWindow.SettingsPageTag))));
        items.Add(TrayMenuItem.Separator);
        items.Add(new TrayMenuItem("Exit", Deferred(Exit)));
        return items;

        // Run after the modal menu loop has fully unwound (e.g. snipping needs the menu gone first).
        Action Deferred(Action action) => () => Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => action());
    }

    /// <summary>
    /// Boards from the tray, so switching mid-game doesn't need the main window: recent boards (the open one
    /// ticked), a quick save of what's pinned, close, and the Boards page.
    /// </summary>
    private List<TrayMenuItem> BuildBoardsMenu(Func<Action, Action> deferred)
    {
        const int MaxListed = 10;
        var items = new List<TrayMenuItem>();
        foreach (var board in Boards.List().Take(MaxListed))
        {
            bool current = board.Id == Boards.CurrentId;
            items.Add(new TrayMenuItem(board.Name.Replace("&", "&&"), current ? null : deferred(() => OpenBoardFromTray(board.Id, board.Name)), IsChecked: current));
        }

        if (items.Count > 0) items.Add(TrayMenuItem.Separator);
        if (!Boards.IsBoardOpen)
        {
            items.Add(new TrayMenuItem("Save what's pinned as a board", deferred(QuickSaveBoard), IsEnabled: Boards.HasPinsToSave));
        }
        else
        {
            items.Add(new TrayMenuItem("Close board", deferred(() => _ = Boards.CloseBoardAsync())));
        }

        items.Add(new TrayMenuItem("Manage boards…", deferred(() => ShowManager(ManagerWindow.BoardsPageTag))));
        return items;
    }

    /// <summary>
    /// No dialogs from the tray (you may be in a game): pins that aren't in a board yet are saved as a new
    /// board first, so switching never loses anything.
    /// </summary>
    private async void OpenBoardFromTray(string id, string name)
    {
        try
        {
            string? savedAs = null;
            if (Boards.HasUnsavedPins)
            {
                savedAs = Boards.SuggestName();
                if (!await Boards.SaveAsNewAsync(savedAs))
                {
                    Notifier.Show("", "Couldn't save what's pinned", "Nothing was changed. The log has the details.", force: true);
                    return;
                }
            }

            await Boards.OpenAsync(id);
            Notifier.Show("", $"Opened “{name}”", savedAs is null ? null : $"What was pinned before is saved as “{savedAs}”.");
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open board {id} from the tray", ex);
            Notifier.Show("", "Couldn't open that board", ex.Message, force: true);
        }
    }

    private async void QuickSaveBoard()
    {
        string name = Boards.SuggestName();
        if (await Boards.SaveAsNewAsync(name)) Notifier.Show("", $"Saved as “{name}”", "Rename it on the Boards page if you like.");
        else Notifier.Show("", "Couldn't save the board", "Nothing was changed. The log has the details.", force: true);
    }

    private void OnManagerClosed(object sender, WindowEventArgs args)
    {
        bool toTray = _manager?.ClosedToTray == true;
        _manager = null;

        // Give the closed window's memory back now rather than whenever the runtime next gets round to it.
        Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });

        if (_disposed || toTray || Settings.Current.HasShownTrayHint) return;

        Notifier.Show("", "PinPoint is still running", "It lives in the system tray. Right-click the icon to exit.", force: true);
        Settings.Update(s => s.HasShownTrayHint = true);
    }
}
