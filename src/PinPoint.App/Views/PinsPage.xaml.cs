using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PinPoint.Commands;
using PinPoint.Core.Windows;
using PinPoint.ViewModels;
using PinPoint.Views;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;

namespace PinPoint.Views;

public sealed partial class PinsPage : Page
{
    private readonly AppHost _host = AppHost.Current;

    public PinsPage()
    {
        InitializeComponent();
        PinList.ItemsSource = _host.Pins.Items;

        Loaded += (_, _) =>
        {
            _host.Pins.StateChanged += OnPinsChanged;
            _host.Pins.Items.CollectionChanged += OnItemsChanged;
            _host.HotkeysChanged += OnPinsChanged;
            _host.Series.Changed += OnPinsChanged;
            PinItem.OpacityEdited += OnOpacityEdited;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            _host.Pins.StateChanged -= OnPinsChanged;
            _host.Pins.Items.CollectionChanged -= OnItemsChanged;
            _host.HotkeysChanged -= OnPinsChanged;
            _host.Series.Changed -= OnPinsChanged;
            PinItem.OpacityEdited -= OnOpacityEdited;
        };
    }

    private bool _syncingOpacity;

    /// <summary>Dragging a selected row's slider fades every other selected pin to the same value.</summary>
    private void OnOpacityEdited(PinItem source, double percent)
    {
        if (_syncingOpacity || PinList.SelectedItems.Count < 2 || !PinList.SelectedItems.Contains(source)) return;

        _syncingOpacity = true;
        try
        {
            foreach (var other in PinList.SelectedItems.OfType<PinItem>().ToList())
            {
                if (other != source && other.SupportsOpacity) other.OpacityPercent = percent;
            }
        }
        finally
        {
            _syncingOpacity = false;
        }
    }

    private void OnPinsChanged(object? sender, EventArgs e) => Refresh();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var pins = _host.Pins;
        foreach (var item in pins.Items) item.Refresh(); // eyes, locks and toggles follow the pins
        EmptyState.Visibility = pins.HasPins ? Visibility.Collapsed : Visibility.Visible;
        PinList.Visibility = pins.HasPins ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectHint.Visibility = pins.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        HideAllToggle.IsEnabled = ClickThroughToggle.IsEnabled = pins.HasPins;
        HideAllToggle.IsChecked = pins.IsHidden;
        HideNotesToggle.IsEnabled = pins.HasNotesOpen;
        HideSnipsToggle.IsEnabled = pins.HasSnips;
        HideNotesToggle.IsChecked = pins.HasNotesOpen && pins.AreNotesHidden;
        HideSnipsToggle.IsChecked = pins.HasSnips && pins.AreSnipsHidden;
        QuickSlotsToggle.IsChecked = _host.QuickSlots.IsVisible;
        SeriesToggle.IsChecked = _host.Series.IsRecording;
        SeriesText.Text = _host.Series.IsRecording ? $"Series · {_host.Series.Count}" : "Series";
        PeekToggle.IsEnabled = pins.HasPins;
        PeekToggle.IsChecked = pins.IsPeeking;
        HideWindowsToggle.IsEnabled = pins.HasWindowPins;
        HideWindowsToggle.IsChecked = pins.HasWindowPins && pins.AreWindowsHidden;
        ClickThroughToggle.IsChecked = pins.IsClickThrough;

        var snip = _host.Commands.Get(CommandIds.SnipAndPin);
        SnipHotkeyText.Text = _host.Settings.GetHotkey(snip)?.ToDisplayString() ?? string.Empty;
        ShowDelay();

        BuildShortcutHints();
        BuildMouseHints();
    }

    /// <summary>Mouse gestures handled by ImagePinWindow. Keep in sync with its pointer handlers.</summary>
    private static readonly (string[] Inputs, string Action)[] s_mouseControls =
    [
        (["Drag"], "Move"),
        (["Scroll"], "Resize"),
        (["Hold right-click", "Scroll"], "Fade"),
        (["Double-click"], "Original size"),
        (["Middle-click"], "Close"),
        (["Click T", "Drag over text"], "Copy text (T shows on hover)"),
        (["Click pen", "Drag"], "Draw · right-drag erases"),
        (["Right-click"], "Copy, save, opacity, lock and more"),
        (["Drop image files here"], "Pin them like snips"),
    ];

    // ---- Drop image files (or a picture from a browser) onto the window to pin them -------------

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Contains(StandardDataFormats.Bitmap)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Pin on top";
    }

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (await _host.Snips.PinFromDataAsync(e.DataView) == 0)
                _host.Notifier.Show("", "Nothing to pin", "Only images can be pinned (PNG, JPEG, GIF, WebP…).", force: true);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.Log.Error("Pinning dropped images failed", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void BuildMouseHints()
    {
        MouseHints.Children.Clear();
        foreach (var (inputs, action) in s_mouseControls)
            MouseHints.Children.Add(CreateHintRow(inputs, action, joinWithPlus: true));
    }

    private void BuildShortcutHints()
    {
        ShortcutHints.Children.Clear();
        foreach (var command in _host.Commands.All)
        {
            if (_host.Settings.GetHotkey(command) is not { } hotkey) continue;
            ShortcutHints.Children.Add(CreateHintRow(hotkey.DisplayParts, command.Title, joinWithPlus: false));
        }
    }

    /// <summary>
    /// A row of key caps followed by what they do (wrapping, never cut off, if the window is narrow).
    /// Mouse combos get a "+" between caps.
    /// </summary>
    private static Grid CreateHintRow(IReadOnlyList<string> caps, string action, bool joinWithPlus)
    {
        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        for (int i = 0; i < caps.Count; i++)
        {
            if (joinWithPlus && i > 0)
            {
                keys.Children.Add(new TextBlock
                {
                    Text = "+",
                    Margin = new Thickness(2, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                });
            }

            keys.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["KeyCapStyle"],
                Child = new TextBlock
                {
                    Text = caps[i],
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            });
        }

        var text = new TextBlock
        {
            Text = action,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(text, 1);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(keys);
        row.Children.Add(text);
        return row;
    }

    private async void Snip_Click(object sender, RoutedEventArgs e)
    {
        // Get our own window out of the shot first.
        if (XamlRoot?.ContentIslandEnvironment?.AppWindowId is { } id &&
            Microsoft.UI.Windowing.AppWindow.GetFromWindowId(id)?.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.Minimize();
            await Task.Delay(250); // let the minimise animation finish
        }

        _host.Snips.StartAfter(_host.Settings.Current.SnipDelaySeconds);
    }

    private void Delay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        int seconds = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);
        _host.Settings.Update(s => s.SnipDelaySeconds = seconds);
        ShowDelay();
    }

    private void ShowDelay()
    {
        int seconds = _host.Settings.Current.SnipDelaySeconds;
        DelayText.Text = seconds > 0 ? $"{seconds}s" : string.Empty; // just the clock when there's no delay
        DelayText.Visibility = seconds > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in new[] { Delay0, Delay3, Delay5, Delay10 })
            item.IsChecked = (string)item.Tag == seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void WindowMenu_Opening(object sender, object e)
    {
        WindowMenu.Items.Clear();
        var windows = WindowEnumerator.GetPinnableWindows();

        if (windows.Count == 0)
        {
            WindowMenu.Items.Add(new MenuFlyoutItem { Text = "No windows found", IsEnabled = false });
            return;
        }

        foreach (var window in windows)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = window.Title.Length > 70 ? window.Title[..67] + "…" : window.Title,
                IsChecked = _host.Pins.IsWindowPinned(window.Handle),
            };
            ToolTipService.SetToolTip(item, window.ProcessName);

            nint handle = window.Handle;
            item.Click += (_, _) =>
            {
                if (_host.Pins.IsWindowPinned(handle)) _host.Pins.UnpinWindow(handle);
                else _host.Pins.PinWindow(handle);
            };
            WindowMenu.Items.Add(item);
        }
    }

    private void NewNote_Click(object sender, RoutedEventArgs e) => _host.Pins.CreateNote();

    private void NewTimer_Click(object sender, RoutedEventArgs e) => _host.Pins.CreateTimer();

    private void HideAll_Click(object sender, RoutedEventArgs e) => _host.Pins.ToggleHidden();

    private void HideNotes_Click(object sender, RoutedEventArgs e) => _host.Pins.ToggleNotesHidden();

    private void HideSnips_Click(object sender, RoutedEventArgs e) => _host.Pins.ToggleSnipsHidden();

    private void HideWindows_Click(object sender, RoutedEventArgs e) => _host.Pins.ToggleWindowsHidden();

    private void Peek_Click(object sender, RoutedEventArgs e) => _host.Pins.TogglePeek();

    private void QuickSlots_Click(object sender, RoutedEventArgs e) => _host.QuickSlots.Toggle();

    private void Series_Click(object sender, RoutedEventArgs e) => _host.Series.Toggle();

    private void ClickThrough_Click(object sender, RoutedEventArgs e) => _host.Pins.ToggleClickThrough();

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinItem item }) item.Remove();
    }

    private void CopyText_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinItem item }) item.CopyText();
    }

    // ---- A pin's row: everything without hunting for the pin on screen ------------------------

    private void HidePin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinItem item }) item.ToggleHidden();
    }

    private void Row_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInsideControl(source)) return; // slider or button
        if (sender is FrameworkElement { DataContext: PinItem item }) item.BringToFront();
    }

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PinItem item } row) return;
        e.Handled = true;
        ShowPinMenu(item, row, e.GetPosition(row));
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinItem item } button) ShowPinMenu(item, button, null);
    }

    private void ShowPinMenu(PinItem item, FrameworkElement target, Windows.Foundation.Point? at)
    {
        var menu = new MenuFlyout();
        AddAction(menu, item.IsPinHidden ? new PinAction("Show", "\uE7B3", item.ToggleHidden) : new PinAction("Hide", "\uED1A", item.ToggleHidden));
        AddAction(menu, new PinAction("Bring to front", "\uE74A", item.BringToFront));
        AddAction(menu, new PinAction("Move next to this window", "\uE8A7", () => BringHere(item)));
        var actions = item.Actions.ToList();
        if (actions.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var action in actions) AddAction(menu, action);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddAction(menu, new PinAction(item.RemoveLabel, "\uE711", item.Remove));

        if (at is { } point) menu.ShowAt(target, point);
        else menu.ShowAt(target);
    }

    private static void AddAction(MenuFlyout menu, PinAction action)
    {
        if (action.Separator)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            return;
        }

        MenuFlyoutItem entry = action.Checked is { } isChecked
            ? new ToggleMenuFlyoutItem { IsChecked = isChecked }
            : new MenuFlyoutItem();
        entry.Text = action.Label;
        entry.Icon = new FontIcon { Glyph = action.Glyph };
        entry.Click += (_, _) => action.Run();
        menu.Items.Add(entry);
    }

    /// <summary>Moves the pin beside this window (and shows it), for a pin that's somewhere hard to reach.</summary>
    private void BringHere(PinItem item)
    {
        nint main = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        item.BringToFront();
        _host.Pins.BringBeside(item.Handle, PinLayouts.WindowRect(main));
    }

    private static bool IsInsideControl(DependencyObject source)
    {
        for (var node = source; node is not null and not ListViewItem; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (node is ButtonBase or Slider) return true;
        return false;
    }
}
