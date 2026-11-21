using Microsoft.UI.Xaml.Media;
using PinPoint.Core.Windows;
using PinPoint.Services;
using PinPoint.Views;

namespace PinPoint.ViewModels;

/// <summary>One thing a pin can do, for its row's menu. <paramref name="Checked"/> makes it a toggle.</summary>
public sealed record PinAction(string Label, string Glyph, Action Run, bool? Checked = null, bool Separator = false)
{
    public static readonly PinAction Divider = new(string.Empty, string.Empty, () => { }, Separator: true);
}

/// <summary>One row in the Pins list. Subclass per pin kind.</summary>
public abstract class PinItem : ObservableObject
{
    protected static PinManager Pins => AppHost.Current.Pins;

    /// <summary>Hidden right now (by its eye, its kind, Hide all or "hide pin under mouse").</summary>
    public abstract bool IsPinHidden { get; }

    public abstract void SetPinHidden(bool hidden);

    public void ToggleHidden() => SetPinHidden(!IsPinHidden);

    public string HideGlyph => IsPinHidden ? "\uED1A" : "\uE7B3";

    public string HideTip => IsPinHidden ? "Hidden · click to show it" : "Hide just this pin";

    /// <summary>Hidden rows fade back, so what's on screen reads at a glance.</summary>
    public double RowOpacity => IsPinHidden ? 0.5 : 1;

    /// <summary>Shows it if hidden and lifts it above the other pins.</summary>
    public abstract void BringToFront();

    public abstract nint Handle { get; }

    /// <summary>Everything this pin can do, for its row's ⋯ and right-click menu (common actions come first).</summary>
    public virtual IEnumerable<PinAction> Actions => [];

    public abstract string Title { get; }

    public abstract string Subtitle { get; }

    public abstract string Glyph { get; }

    public virtual ImageSource? Thumbnail => null;

    public bool IsGlyphVisible => Thumbnail is null;

    public abstract bool SupportsOpacity { get; }

    /// <summary>10–100, bound to the row's slider.</summary>
    public abstract double OpacityPercent { get; set; }

    /// <summary>
    /// A row's slider changed this pin's opacity (the Pins page then fades the other selected pins to match).
    /// Only raised by the setter, i.e. the slider; hotkeys and wheel fades go straight to the window.
    /// </summary>
    public static event Action<PinItem, double>? OpacityEdited;

    protected void OnOpacityEdited(double percent) => OpacityEdited?.Invoke(this, percent);

    public abstract string RemoveLabel { get; }

    public abstract void Remove();

    /// <summary>True when this pin has recognised text that can be copied.</summary>
    public virtual bool CanCopyText => false;

    public virtual void CopyText()
    {
    }

    /// <summary>Called when the pin changes (title, opacity, text found) so the row stays current.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(OpacityPercent));
        OnPropertyChanged(nameof(CanCopyText));
        OnPropertyChanged(nameof(IsPinHidden));
        OnPropertyChanged(nameof(HideGlyph));
        OnPropertyChanged(nameof(HideTip));
        OnPropertyChanged(nameof(RowOpacity));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(IsGlyphVisible));
    }
}

public sealed class WindowPinItem(PinnedWindow pin, PinManager manager) : PinItem
{
    public PinnedWindow Pin { get; } = pin;

    public override string Title => Pin.Title;

    public override string Subtitle => string.IsNullOrEmpty(Pin.ProcessName) ? "Window" : $"Window · {Pin.ProcessName}";

    public override string Glyph => ""; // app window

    public override bool SupportsOpacity => Pin.SupportsOpacity;

    public override double OpacityPercent
    {
        get => Math.Round(Pin.Opacity * 100);
        set
        {
            if (Math.Abs(value - OpacityPercent) < 0.5) return;
            manager.SetOpacity(Pin, value / 100);
            OnPropertyChanged();
            OnOpacityEdited(value);
        }
    }

    public override string RemoveLabel => "Unpin";

    public override void Remove() => manager.Unpin(Pin);

    public override bool IsPinHidden => Pin.IsHidden;

    public override void SetPinHidden(bool hidden) => manager.SetPinHidden(Pin, hidden);

    public override void BringToFront() => manager.BringToFront(Pin);

    public override nint Handle => Pin.Handle;

    public override IEnumerable<PinAction> Actions =>
    [
        new("Switch to it", "\uE8A7", () => Core.Interop.Win32.ForceForeground(Pin.Handle)),
        .. Pin.SupportsOpacity
            ? new[] { new PinAction("Click-through", "\uE8B0", () => manager.SetClickThrough(Pin, !Pin.IsClickThrough), Pin.IsClickThrough) }
            : [],
    ];
}

public sealed class SnipPinItem : PinItem
{
    public SnipPinItem(ImagePinWindow window)
    {
        Window = window;
        window.Changed += (_, _) => Refresh();
    }

    public ImagePinWindow Window { get; }

    public override string Title => Window.IsSecure ? "Secured snip" : Window.SavedPath is { } path ? Path.GetFileNameWithoutExtension(path) : "Snip";

    public override string Subtitle => $"{Window.Frame.Width} × {Window.Frame.Height}";

    public override string Glyph => Window.IsSecure ? "\uE8D7" : ""; // lock or crop

    public override ImageSource? Thumbnail => Window.IsSecure ? null : Window.Bitmap;

    public override bool SupportsOpacity => true;

    public override double OpacityPercent
    {
        get => Math.Round(Window.PinOpacity * 100);
        set
        {
            if (Math.Abs(value - OpacityPercent) < 0.5) return;
            Window.PinOpacity = value / 100;
            OnPropertyChanged();
            OnOpacityEdited(value);
        }
    }

    public override string RemoveLabel => "Close";

    public override void Remove() => Window.CloseByUser();

    public override bool CanCopyText => Window.HasText && !Window.IsShut;

    public override void CopyText() => Window.CopyAllText();

    public override bool IsPinHidden => Pins.IsPinHidden(Window);

    public override void SetPinHidden(bool hidden) => Pins.SetPinHidden(Window, hidden);

    public override void BringToFront() => Pins.BringToFront(Window);

    public override nint Handle => Window.Handle;

    public override IEnumerable<PinAction> Actions
    {
        get
        {
            var w = Window;
            if (w.IsShut)
                return [new("Unlock", "\uE785", w.Unlock)];
            var list = new List<PinAction>
            {
                new("Copy image", "\uE8C8", w.CopyImage),
            };
            if (CanCopyText) list.Add(new("Copy text", "\uE8D2", CopyText));
            list.Add(new("Save as…", "\uE792", w.SaveAsFile));
            list.Add(PinAction.Divider);
            list.Add(new("Click-through", "\uE8B0", () => { w.IsClickThrough = !w.IsClickThrough; Pins.NotifyChanged(); }, w.IsClickThrough));
            list.Add(new("Lock in place", "\uE718", () => w.IsLocked = !w.IsLocked, w.IsLocked));
            list.Add(w.IsSecure ? new("Lock now", "\uE8D7", w.LockNow) : new("Secure snip", "\uE8D7", w.Secure));
            return list;
        }
    }
}

public sealed class TimerPinItem : PinItem
{
    public TimerPinItem(TimerPinWindow window)
    {
        Window = window;
        window.Changed += (_, _) => Refresh();
    }

    public TimerPinWindow Window { get; }

    public override string Title => Window.Title;

    public override string Subtitle => Window.IsRunning ? "Timer · running" : "Timer";

    public override string Glyph => ""; // stopwatch

    public override bool SupportsOpacity => true;

    public override double OpacityPercent
    {
        get => Math.Round(Window.PinOpacity * 100);
        set
        {
            if (Math.Abs(value - OpacityPercent) < 0.5) return;
            Window.PinOpacity = value / 100;
            OnPropertyChanged();
            OnOpacityEdited(value);
        }
    }

    public override string RemoveLabel => "Close";

    public override void Remove() => Window.CloseTimer();

    public override bool IsPinHidden => Pins.IsPinHidden(Window);

    public override void SetPinHidden(bool hidden) => Pins.SetPinHidden(Window, hidden);

    public override void BringToFront() => Pins.BringToFront(Window);

    public override nint Handle => Window.Handle;

    public override IEnumerable<PinAction> Actions =>
    [
        new(Window.IsRunning ? "Pause" : "Start", Window.IsRunning ? "\uE769" : "\uE768", () => { Window.StartPause(); Refresh(); }),
        new("Reset", "\uE72C", () => { Window.ResetTimer(); Refresh(); }),
        PinAction.Divider,
        new("Click-through", "\uE8B0", () => { Window.IsClickThrough = !Window.IsClickThrough; Pins.NotifyChanged(); }, Window.IsClickThrough),
    ];
}

public sealed class NotePinItem : PinItem
{
    public NotePinItem(NotePinWindow window)
    {
        Window = window;
        window.Changed += (_, _) => Refresh();
    }

    public NotePinWindow Window { get; }

    /// <summary>The note's first line, like a sticky note's title.</summary>
    public override string Title
    {
        get
        {
            string first = Window.TitleText.Split('\r', '\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? string.Empty;
            return first.Length == 0 ? "Empty note" : first.Length > 60 ? first[..57] + "…" : first;
        }
    }

    public override string Subtitle =>
        Window.ExportPath is { } path ? $"Note · saved as {Path.GetFileName(path)}" : "Note";

    public override string Glyph => Window.IsLockedNote ? "\uE72E" : ""; // quick note

    public override bool SupportsOpacity => true;

    public override double OpacityPercent
    {
        get => Math.Round(Window.PinOpacity * 100);
        set
        {
            if (Math.Abs(value - OpacityPercent) < 0.5) return;
            Window.PinOpacity = value / 100;
            OnPropertyChanged();
            OnOpacityEdited(value);
        }
    }

    public override string RemoveLabel => "Close";

    public override void Remove() => Window.CloseNoteByUser();

    public override bool CanCopyText => !Window.IsShutNote;

    public override void CopyText() => Window.CopyShownText();

    public override bool IsPinHidden => Pins.IsPinHidden(Window);

    public override void SetPinHidden(bool hidden) => Pins.SetPinHidden(Window, hidden);

    public override void BringToFront() => Pins.BringToFront(Window);

    public override nint Handle => Window.Handle;

    public override IEnumerable<PinAction> Actions
    {
        get
        {
            var w = Window;
            if (w.IsShutNote) return [new("Unlock", "\uE785", w.Unlock)];
            return
            [
                new("Copy text", "\uE8C8", w.CopyShownText),
                new("Duplicate", "\uE8C8", w.Duplicate),
                new("Save as .txt…", "\uE74E", w.SaveAsFile),
                PinAction.Divider,
                new("Click-through", "\uE8B0", () => w.SetClickThroughFromList(!w.IsClickThrough), w.IsClickThrough),
                w.IsLockedNote ? new("Lock now", "\uE72E", w.LockNow) : new("Secure note", "\uE72E", w.Secure),
            ];
        }
    }
}
