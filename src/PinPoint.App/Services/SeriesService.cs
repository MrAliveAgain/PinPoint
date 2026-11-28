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

    public void Start()
    {
        if (IsRecording) return;
        _pendingName = $"Series {DateTime.Now:yyyy-MM-dd HH-mm}{AppSuffix()}";
        _folder = null; // made on the first shot, so an empty series leaves nothing behind
        _count = 0;
        notifier.Show("", "Series started", "Quick shots and snips now go into one folder. Same shortcut to end it.", force: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void End()
    {
        if (!IsRecording) return;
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

    /// <summary>Saves the whole screen under the mouse straight away: into the series if one is open.</summary>
    public async void QuickShot()
    {
        try
        {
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
