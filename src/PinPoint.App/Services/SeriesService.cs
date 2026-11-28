using System.Diagnostics;
using PinPoint.Core.Capture;
using PinPoint.Core.Diagnostics;
using PinPoint.Core.Interop;
using PinPoint.Core.Windows;

namespace PinPoint.Services;

/// <summary>
/// Screens that belong together, saved together:
/// <list type="bullet">
/// <item><b>Start series</b> (one shortcut) opens a series. Every <b>Quick shot</b> (the whole screen under the
/// mouse, no selecting) and every Snip &amp; pin from then on is saved into its own folder, numbered in order.</item>
/// <item>The same shortcut <b>ends</b> it. Nothing to name or pick: the folder is named after the time and the
/// app you were in when it started, inside your snips folder.</item>
/// </list>
/// A quick shot outside a series is just saved to the snips folder.
/// </summary>
public sealed class SeriesService(PinManager pins, SnipStorage storage, SettingsService settings, Notifier notifier)
{
    private readonly IScreenCapture _capture = new HdrAwareScreenCapture();
    private string? _pendingName;
    private string? _folder;
    private int _count;

    /// <summary>The snip pinned by the last series capture: closed (and its drawing saved) when you move on.</summary>
    private Views.ImagePinWindow? _current;
    private string? _currentPath;

    public bool IsRecording => _pendingName is not null;

    public int Count => _count;

    /// <summary>The last series' folder (open or just ended), if it got any shots.</summary>
    public string? LastFolder { get; private set; }

    public event EventHandler? Changed;

    public void Toggle()
    {
        if (IsRecording) End();
        else Start();
    }

    /// <summary>Starts a series. Pressed during one, it ends that one and starts a fresh one.</summary>
    public void Start()
    {
        if (IsRecording) End();
        _pendingName = $"Series {DateTime.Now:yyyy-MM-dd HH-mm}{AppSuffix()}";
        _folder = null; // made on the first shot, so an empty series leaves nothing behind
        _count = 0;
        notifier.Show("", "Series started", "Snips and quick shots now go into one folder until you end it.", force: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void End()
    {
        if (!IsRecording) return;
        Release(close: false); // the last snip stays up, its drawing saved
        string? folder = _folder;
        int count = _count;
        _pendingName = null;
        _folder = null;
        _count = 0;
        if (folder is not null) LastFolder = folder;
        notifier.Show("", count == 0 ? "Series ended" : $"Series saved · {count} {(count == 1 ? "shot" : "shots")}",
            folder is null ? "Nothing was captured." : Path.GetFileName(folder), force: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Where the next capture goes while a series is open (numbered, so they sort in the order taken), or
    /// null with no series. Creates the folder on first use.
    /// </summary>
    public string? NextPath(string kind)
    {
        if (_pendingName is null) return null;
        if (_folder is null)
        {
            _folder = UniqueFolder(Path.Combine(settings.SnipFolder, _pendingName));
            Directory.CreateDirectory(_folder);
            LastFolder = _folder;
        }

        _count++;
        Changed?.Invoke(this, EventArgs.Empty);
        return Path.Combine(_folder, $"{_count:00} {kind} {DateTime.Now:HH-mm-ss}.png");
    }

    /// <summary>A series snip was just pinned and saved: it's the current one until the next capture.</summary>
    public void Adopt(Views.ImagePinWindow window, string path)
    {
        _current = window;
        _currentPath = path;
        window.UserClosing += (_, _) => { if (_current == window) Release(close: false); };
        window.Closed += (_, _) => { if (_current == window) (_current, _currentPath) = (null, null); }; // closed some other way (board switch)
    }

    /// <summary>
    /// Moving on to the next capture: the previous series snip closes (so it isn't in the next shot) after
    /// saving whatever was drawn on it. Returns true if a snip was closed, so the caller can let the screen settle.
    /// </summary>
    public bool FinishCurrent() => Release(close: true);

    private bool Release(bool close)
    {
        if (_current is not { } window || _currentPath is not { } path) return false;
        _current = null;
        _currentPath = null;

        var strokes = window.GetStrokePoints();
        if (strokes.Count > 0)
        {
            // Saved again at its own size with the drawing on it (the plain one was saved when it was captured).
            var frame = window.Frame;
            var item = new CollageImage(new Core.Geometry.PixelRect(0, 0, frame.Width, frame.Height), frame, null, strokes);
            _ = SaveDrawnAsync(item, path);
        }

        if (close) window.Close();
        return close;
    }

    private static async Task SaveDrawnAsync(CollageImage item, string path)
    {
        try
        {
            if (await CollageRenderer.RenderItemPngAsync(item, dark: true) is { } png) await File.WriteAllBytesAsync(path, png);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not save the drawing on {path}", ex);
        }
    }

    /// <summary>Saves the whole screen under the mouse straight away: into the series if one is open.</summary>
    public async void QuickShot()
    {
        try
        {
            if (FinishCurrent()) await Task.Delay(120); // let the closed snip leave the screen first
            Win32.GetCursorPos(out var cursor);
            var (monitor, _) = WindowEnumerator.GetMonitorAt(cursor.X, cursor.Y);
            CapturedFrame frame;
            using (pins.ShowSolidForCapture()) frame = _capture.Capture(monitor);

            string path = NextPath("Screen") ?? UniquePath(Path.Combine(settings.SnipFolder, $"Screen {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (settings.Current.CopySnipsToClipboard) await storage.CopyToClipboardAsync(frame);
            await storage.SaveToAsync(frame, path);
            notifier.Show("", IsRecording ? $"Shot {_count} saved" : "Screen saved", IsRecording ? null : Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Log.Error("Quick shot failed", ex);
            notifier.Show("", "Quick shot failed", ex.Message, force: true);
        }
    }

    public void OpenLastFolder()
    {
        string folder = LastFolder is { } last && Directory.Exists(last) ? last : settings.SnipFolder;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private static readonly string[] Browsers = ["Google Chrome", "Microsoft Edge", "Mozilla Firefox", "Brave", "Opera", "Vivaldi"];

    /// <summary>
    /// " · How to beat the boss": the window in front when the series started (for a browser, the page's title),
    /// made safe for a folder name.
    /// </summary>
    private static string AppSuffix()
    {
        string title = Win32.GetWindowText(Win32.GetForegroundWindow()).Trim();
        int dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && Browsers.Any(b => title[(dash + 3)..].Contains(b, StringComparison.OrdinalIgnoreCase))) title = title[..dash].Trim();
        if (title.Length == 0 || title.StartsWith("PinPoint", StringComparison.Ordinal)) return string.Empty;
        string safe = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c)).Trim();
        if (safe.Length > 40) safe = safe[..40].TrimEnd();
        return safe.Length == 0 ? string.Empty : " · " + safe;
    }

    private static string UniqueFolder(string path)
    {
        string candidate = path;
        for (int i = 2; Directory.Exists(candidate); i++) candidate = $"{path} ({i})";
        return candidate;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        for (int i = 2; ; i++)
        {
            string candidate = $"{stem} ({i}).png";
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
