using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PinPoint.Core.Capture;
using PinPoint.Core.Diagnostics;
using PinPoint.Core.Geometry;
using PinPoint.Core.Interop;
using PinPoint.Core.Windows;
using PinPoint.Helpers;
using PinPoint.Services;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace PinPoint.Views;

/// <summary>
/// A floating, always-on-top snip. Drag to move, wheel to zoom, right-button+wheel for opacity,
/// middle-click/Esc to close, right-click for more. Text selection lives in ImagePinWindow.Text.cs.
/// </summary>
public sealed partial class ImagePinWindow : Window, IPinSurface
{
    private const double ZoomStep = 1.1;
    private const int MinZoomStep = -24; // ≈ 10 %
    private const int MaxZoomStep = 22;  // ≈ 800 %
    private const double OpacityStep = 0.1;

    private readonly nint _hwnd;
    private readonly bool _takesFocus;
    private readonly SnipStorage _storage;
    private readonly OcrService _ocr;
    private readonly SettingsService _settings;
    private readonly DispatcherQueueTimer _badgeTimer;
    private bool _isClosed;
    private bool _pointerOver;
    private bool _zoomQueued;
    private int _queuedZoomStep;
    private Win32.POINT _queuedZoomAnchor;

    private int _zoomStep;
    private double _opacity = 1.0;
    private bool _clickThrough;
    private bool _locked;
    private bool _rightHeld;
    private bool _scrolledWhileRightHeld;
    private readonly WindowDragger _drag;
    private string? _savedPath;

    public ImagePinWindow(CapturedFrame frame, SnipStorage storage, OcrService ocr, SettingsService settings, string? id = null)
    {
        InitializeComponent();
        // Clicking a pin brings it in front of the other pins (without taking focus from whatever you're in).
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => RaiseTopmost()), handledEventsToo: true);
        Id = id ?? $"snip-{Guid.NewGuid():N}";
        Frame = frame;
        _storage = storage;
        _ocr = ocr;
        _settings = settings;
        _takesFocus = settings.Current.PinsTakeFocus;
        _hwnd = this.GetHandle();
        _drag = new WindowDragger(AppWindow);

        WindowHelpers.MakeToolSurface(AppWindow, alwaysOnTop: true);
        WindowStyler.SetExStyleFlag(_hwnd, Win32.WS_EX_TOOLWINDOW, true);
        if (!_takesFocus) WindowStyler.SetExStyleFlag(_hwnd, Win32.WS_EX_NOACTIVATE, true);

        Bitmap = frame.ToWriteableBitmap();
        PinImage.Source = Bitmap;
        InitInk();

        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPositionChange || e.DidSizeChange) LayoutChanged?.Invoke(this, EventArgs.Empty);
        };

        Menu.Opened += (_, _) => IsShowingMenu = true;
        Menu.Closed += (_, _) => IsShowingMenu = false;

        _badgeTimer = DispatcherQueue.CreateTimer();
        _badgeTimer.IsRepeating = false;
        _badgeTimer.Tick += (_, _) =>
        {
            Badge.Opacity = 0;
            EndTextHint();
        };

        Closed += (_, _) =>
        {
            _isClosed = true;
            if (_zoomQueued) CompositionTarget.Rendering -= ApplyQueuedZoom;
            _badgeTimer.Stop();
            PinImage.Source = null;
        };
    }

    /// <summary>Raised when something shown in the Pins list changes (opacity, file name).</summary>
    public event EventHandler? Changed;

    public CapturedFrame Frame { get; }

    public WriteableBitmap Bitmap { get; }

    public string? SavedPath
    {
        get => _savedPath;
        set
        {
            _savedPath = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public nint Handle => _hwnd;

    /// <summary>Stable id (a board stores this snip's image as {Id}.png).</summary>
    public string Id { get; }

    /// <summary>Zoom in scroll notches from actual size (0 = 100%).</summary>
    public int CurrentZoomStep => _zoomStep;

    /// <summary>Locked snips can't be dragged or resized (so a stray click in a game can't move them).</summary>
    public bool IsLocked
    {
        get => _locked;
        set
        {
            _locked = value;
            if (value) _drag.Cancel();
        }
    }

    /// <summary>True while the right-click menu is open (PinManager must not re-order windows then).</summary>
    public bool IsShowingMenu { get; private set; }

    public bool IsInteracting => IsShowingMenu;

    public PixelRect ScreenBounds => WindowHelpers.GetClientScreenRect(_hwnd, AppWindow);

    public double PinOpacity
    {
        get => _opacity;
        set
        {
            _opacity = Math.Clamp(Math.Round(value, 2), 0.1, 1.0);
            ApplyLayering();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough == value) return;
            _clickThrough = value;
            WindowStyler.SetExStyleFlag(_hwnd, Win32.WS_EX_TRANSPARENT, value);
            ApplyLayering();
            SetHoverChrome(false);
            if (value)
            {
                // Can't select or draw on what can't be clicked.
                SetTextMode(false);
                SetDrawMode(false);
            }
        }
    }

    /// <summary>Shows the pin with its image exactly over <paramref name="client"/> (where it was snipped).</summary>
    public void ShowAt(PixelRect client)
    {
        // Move onto the target monitor first so any DPI change happens before sizing.
        AppWindow.Move(new PointInt32(client.X, client.Y));
        WindowHelpers.SetClientScreenRect(_hwnd, AppWindow, client);
        AppWindow.Show(activateWindow: _takesFocus);
        WindowHelpers.SetClientScreenRect(_hwnd, AppWindow, client);
        WindowStyler.RaiseTopmost(_hwnd);

        _ = DetectTextAsync(); // background; the "T" button appears if any text is found
    }

    /// <summary>Restores a snip opened from a board (call after <see cref="ShowAt"/> with its saved bounds).</summary>
    public void RestoreBoardState(int zoomStep, double opacity, IEnumerable<double[]> strokes, bool locked)
    {
        _zoomStep = zoomStep;
        if (opacity < 0.999) PinOpacity = opacity;
        SetStrokePoints(strokes);
        IsLocked = locked;
    }

    public void SetHidden(bool hidden)
    {
        if (hidden) AppWindow.Hide();
        else AppWindow.Show(activateWindow: false);
    }

    public void RaiseTopmost() => WindowStyler.RaiseTopmost(_hwnd);

    public PinLayout Layout => new(PinLayouts.WindowRect(_hwnd), _zoomStep);

    public void ApplyLayout(PinLayout layout)
    {
        PinLayouts.MoveWindow(_hwnd, layout.Window);
        _zoomStep = layout.ZoomStep;
    }

    public event EventHandler? LayoutChanged;

    /// <summary>Shows the snip fully opaque for a screen capture without changing its opacity setting.</summary>
    public bool SetTemporarilyOpaque(bool opaque)
    {
        if (_opacity >= 0.999) return false;
        if (opaque) WindowStyler.SetAlpha(_hwnd, 255);
        else ApplyLayering();
        return true;
    }

    /// <summary>Steps opacity up or down by 10 % and shows the new value on the snip.</summary>
    public void NudgeOpacity(int direction)
    {
        PinOpacity += direction * OpacityStep;
        ShowBadge($"Opacity {PinOpacity:P0}");
    }

    // ---- Pointer: drag, zoom, hover ----------------------------------------------------------

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(Root).Properties;
        if (properties.IsMiddleButtonPressed)
        {
            CloseByUser();
            e.Handled = true;
            return;
        }

        if (properties.IsRightButtonPressed)
        {
            // Menu decision waits for the release: a scroll while held means "fade", not "menu".
            _rightHeld = true;
            _scrolledWhileRightHeld = false;
            e.Handled = true;
            return;
        }

        if (!properties.IsLeftButtonPressed) return;

        if (_locked) ShowLockedBadge();
        else _drag.Begin(Root, e.Pointer);
        e.Handled = true;
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e) => _drag.Update();

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased)
        {
            bool showMenu = _rightHeld && !_scrolledWhileRightHeld && !RightPressWasErase;
            _rightHeld = false;
            if (showMenu) FlyoutFocus.ShowAt(this, Menu, Root, new FlyoutShowOptions { Position = point.Position });
            e.Handled = true;
            return;
        }

        _drag.End(Root, e.Pointer);
    }

    private void Root_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _drag.Cancel();

    private void Root_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(Root).Properties;
        int delta = properties.MouseWheelDelta;
        if (delta == 0) return;

        // Right button + wheel fades. The button state arrives with the wheel message itself, so it works
        // even over games that keep keyboard state from other apps (keyboard modifiers proved unreliable).
        if (properties.IsRightButtonPressed)
        {
            _scrolledWhileRightHeld = true;
            NudgeOpacity(delta > 0 ? 1 : -1);
        }
        else if (_locked)
        {
            ShowLockedBadge();
        }
        else
        {
            Win32.GetCursorPos(out var cursor);
            int from = _zoomQueued ? _queuedZoomStep : _zoomStep;
            QueueZoomStep(from + (delta > 0 ? 1 : -1), cursor);
        }

        e.Handled = true;
    }

    private void Root_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_locked) ResetZoom();
    }

    private void ShowLockedBadge() => ShowBadge("Locked · right-click to unlock", 1.4);

    private void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = true;
        SetHoverChrome(!_clickThrough);
    }

    private void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = false;
        if (!_drag.IsDragging && !_showingTextHint) SetHoverChrome(false);
    }

    private void SetHoverChrome(bool visible)
    {
        HoverOutline.Opacity = visible ? 1 : 0;
        HoverButtons.Opacity = visible ? 1 : 0;
        HoverButtons.IsHitTestVisible = visible;
    }

    // ---- Zoom / opacity ----------------------------------------------------------------------

    private void SetZoomStep(int step, Win32.POINT anchor)
    {
        step = Math.Clamp(step, MinZoomStep, MaxZoomStep);
        if (step == _zoomStep) return;

        var client = ScreenBounds;

        // Windows won't make a window bigger than (about) the whole screen. Asking anyway used to keep the far-off
        // position computed for the bigger size, flinging the snip off-screen. So growing stops at that limit.
        int frameW = AppWindow.Size.Width - client.Width, frameH = AppWindow.Size.Height - client.Height;
        int maxW = Win32.GetSystemMetrics(Win32.SM_CXMAXTRACK) - frameW, maxH = Win32.GetSystemMetrics(Win32.SM_CYMAXTRACK) - frameH;
        while (step > _zoomStep && (Frame.Width * Math.Pow(ZoomStep, step) > maxW || Frame.Height * Math.Pow(ZoomStep, step) > maxH)) step--;
        if (step == _zoomStep)
        {
            ShowBadge("Max size");
            return;
        }

        double zoom = Math.Pow(ZoomStep, step);

        // Keep the image point under the cursor fixed while scaling.
        double rx = client.Width > 0 ? (anchor.X - client.X) / (double)client.Width : 0.5;
        double ry = client.Height > 0 ? (anchor.Y - client.Y) / (double)client.Height : 0.5;
        int width = Math.Max(24, (int)Math.Round(Frame.Width * zoom));
        int height = Math.Max(24, (int)Math.Round(Frame.Height * zoom));
        int x = (int)Math.Round(anchor.X - rx * width);
        int y = (int)Math.Round(anchor.Y - ry * height);

        // And never so far off-screen it can't be seen or grabbed.
        int keep = (int)Math.Round(120 * WindowHelpers.GetScale(_hwnd));
        var target = ScreenFit.KeepReachable(new PixelRect(x, y, width, height), WindowEnumerator.GetMonitors(), keep);

        WindowHelpers.SetClientScreenRect(_hwnd, AppWindow, target, discardOldContent: true);
        _zoomStep = step;
        ShowBadge($"{zoom:P0}");
    }

    /// <summary>
    /// Wheel notches can arrive several per frame; resizing on each one shows in-between frames as
    /// jitter. Collect them and resize at most once per rendered frame.
    /// </summary>
    private void QueueZoomStep(int step, Win32.POINT anchor)
    {
        _queuedZoomStep = Math.Clamp(step, MinZoomStep, MaxZoomStep);
        _queuedZoomAnchor = anchor;
        if (_zoomQueued) return;
        _zoomQueued = true;
        CompositionTarget.Rendering += ApplyQueuedZoom;
    }

    private void ApplyQueuedZoom(object? sender, object e)
    {
        CompositionTarget.Rendering -= ApplyQueuedZoom;
        _zoomQueued = false;
        if (!_isClosed) SetZoomStep(_queuedZoomStep, _queuedZoomAnchor);
    }

    private void ResetZoom()
    {
        var client = ScreenBounds;
        SetZoomStep(0, new Win32.POINT { X = client.X + client.Width / 2, Y = client.Y + client.Height / 2 });
    }

    private void ApplyLayering()
    {
        if (_opacity < 0.999 || _clickThrough)
            WindowStyler.SetAlpha(_hwnd, (byte)Math.Round(_opacity * 255));
        else
            WindowStyler.ClearLayered(_hwnd);
    }

    private void ShowBadge(string text, double seconds = 0.9)
    {
        EndTextHint(); // any newer message replaces the first-time hint
        BadgeText.Text = text;
        Badge.Opacity = 1;
        _badgeTimer.Stop();
        _badgeTimer.Interval = TimeSpan.FromSeconds(seconds);
        _badgeTimer.Start();
    }

    // ---- Menu --------------------------------------------------------------------------------

    private void Menu_Opening(object sender, object e)
    {
        ShowInFolderItem.Visibility = SavedPath is null ? Visibility.Collapsed : Visibility.Visible;
        CopyTextItem.Visibility = SelectTextItem.Visibility = HasText ? Visibility.Visible : Visibility.Collapsed;
        SelectTextItem.IsChecked = _textMode;
        DrawItem.IsChecked = _drawMode;
        ClearDrawingItem.Visibility = _ink.Strokes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClickThroughItem.IsChecked = _clickThrough;
        LockItem.IsChecked = _locked;
        ActualSizeItem.IsEnabled = !_locked;
        Opacity100.IsChecked = _opacity > 0.9;
        Opacity80.IsChecked = _opacity is > 0.7 and <= 0.9;
        Opacity60.IsChecked = _opacity is > 0.5 and <= 0.7;
        Opacity40.IsChecked = _opacity <= 0.5;
        UpdateSecureMenu();
    }

    private async void Copy_Click(object sender, RoutedEventArgs e) => await CopyAsync();

    private async void Copy_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await CopyAsync();
    }

    private async Task CopyAsync()
    {
        if (IsShut) return;
        await _storage.CopyToClipboardAsync(Frame);
        ShowBadge("Copied");
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (IsShut) return;
            var picker = new FileSavePicker { SuggestedFileName = SnipStorage.CreateFileName() };
            picker.FileTypeChoices.Add("PNG image", [".png"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

            Windows.Storage.StorageFile? file;
            using (AppHost.Current.Pins.DialogInFront()) file = await picker.PickSaveFileAsync(); // dialog in front of pins
            if (file is null) return;

            await _storage.SaveToAsync(Frame, file.Path);
            ShowBadge("Saved");
        }
        catch (Exception ex)
        {
            Log.Error("Save as failed", ex);
            ShowBadge("Couldn't save");
        }
    }

    private void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SavedPath is null || !File.Exists(SavedPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{SavedPath}\"") { UseShellExecute = true });
    }

    private void Opacity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out double value))
            PinOpacity = value;
    }

    private void ClickThrough_Click(object sender, RoutedEventArgs e) => IsClickThrough = ClickThroughItem.IsChecked;

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        IsLocked = LockItem.IsChecked;
        ShowBadge(IsLocked ? "Locked in place" : "Unlocked");
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e) => ResetZoom();

    private void Close_Click(object sender, RoutedEventArgs e) => CloseByUser();

    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseByUser();
    }

    /// <summary>The user is closing this snip (middle-click, X, menu, Esc, Pins list): PinManager remembers it for undo.</summary>
    public event EventHandler? UserClosing;

    public void CloseByUser()
    {
        UserClosing?.Invoke(this, EventArgs.Empty);
        Close();
    }
}
