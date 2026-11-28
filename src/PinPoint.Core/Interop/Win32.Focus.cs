using System.Runtime.InteropServices;

namespace PinPoint.Core.Interop;

public static unsafe partial class Win32
{
    private const byte VK_MENU = 0x12;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    public static partial nint WindowFromPoint(POINT point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BringWindowToTop(nint hWnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint hWndParent, nint hWndChildAfter, string? lpszClass, string? lpszWindow);

    [LibraryImport("user32.dll")]
    private static partial nint GetParent(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint SetFocus(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    private const uint EM_SETSEL = 0x00B1;

    /// <summary>
    /// Puts the cursor in a Save dialog's file name box with the suggested name selected, so typing replaces it.
    /// The file name box is an Edit inside a plain ComboBox (the address bar's sits in a ComboBoxEx32).
    /// Returns false if the box isn't there yet.
    /// </summary>
    public static bool FocusFileNameBox(nint dialog)
    {
        nint edit = FindFileNameEdit(dialog, depth: 0);
        if (edit == 0) return false;

        uint current = GetCurrentThreadId();
        uint target = GetWindowThreadProcessId(edit, out _);
        bool attached = target != current && AttachThreadInput(current, target, true);
        try
        {
            SetFocus(edit);
            SendMessageW(edit, EM_SETSEL, 0, -1);
        }
        finally
        {
            if (attached) AttachThreadInput(current, target, false);
        }

        return true;
    }

    private static nint FindFileNameEdit(nint parent, int depth)
    {
        if (depth > 8) return 0;
        for (nint child = FindWindowExW(parent, 0, null, null); child != 0; child = FindWindowExW(parent, child, null, null))
        {
            if (!IsWindowVisible(child)) continue;
            if (GetClassName(child) == "Edit" && GetParent(child) is var combo && GetClassName(combo) == "ComboBox"
                && GetClassName(GetParent(combo)) != "ComboBoxEx32")
                return child;
            nint found = FindFileNameEdit(child, depth + 1);
            if (found != 0) return found;
        }

        return 0;
    }

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

    /// <summary>
    /// Gives <paramref name="hwnd"/> keyboard focus even when Windows' foreground lock would refuse a plain
    /// SetForegroundWindow (e.g. we were clicked through a window that never activates, like a snip):
    /// borrows the current foreground thread's input state for the switch, then, if that's still refused,
    /// taps Alt (which lifts the lock) and tries once more. Returns whether it ended up in front.
    /// </summary>
    public static bool ForceForeground(nint hwnd)
    {
        if (GetForegroundWindow() == hwnd) return true;
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return true;

        nint foreground = GetForegroundWindow();
        uint current = GetCurrentThreadId();
        uint target = foreground != 0 ? GetWindowThreadProcessId(foreground, out _) : 0;
        bool attached = target != 0 && target != current && AttachThreadInput(current, target, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(current, target, false);
        }

        if (GetForegroundWindow() == hwnd) return true;

        keybd_event(VK_MENU, 0, 0, 0);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, 0);
        SetForegroundWindow(hwnd);
        return GetForegroundWindow() == hwnd;
    }
}
