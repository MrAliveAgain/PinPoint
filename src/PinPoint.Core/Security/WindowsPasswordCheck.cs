using System.Runtime.InteropServices;
using PinPoint.Core.Diagnostics;
using PinPoint.Core.Interop;

namespace PinPoint.Core.Security;

/// <summary>
/// The fallback for PCs without Windows Hello: Windows' own credential prompt for the signed-in user, then a
/// check of what was typed with LogonUser. PinPoint never sees more than this one check, and wipes the
/// password straight after.
/// </summary>
public static class WindowsPasswordCheck
{
    /// <summary>Blocks until the user answers. True only if they typed this Windows account's password.</summary>
    public static unsafe bool Prompt(nint owner, string caption, string message)
    {
        uint error = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            nint captionPtr = Marshal.StringToHGlobalUni(caption), messagePtr = Marshal.StringToHGlobalUni(message);
            nint buffer = 0;
            uint size = 0;
            try
            {
                var info = new Win32.CREDUI_INFOW
                {
                    cbSize = sizeof(Win32.CREDUI_INFOW),
                    hwndParent = owner,
                    pszCaptionText = captionPtr,
                    pszMessageText = messagePtr,
                };
                uint package = 0;
                uint result = Win32.CredUIPromptForWindowsCredentialsW(ref info, error, ref package, 0, 0,
                    out buffer, out size, 0, Win32.CREDUIWIN_ENUMERATE_CURRENT_USER);
                if (result != 0) return false; // cancelled (ERROR_CANCELLED) or no prompt
                if (Check(buffer, size)) return true;
                error = 1326; // ERROR_LOGON_FAILURE: the prompt says the password was wrong
            }
            finally
            {
                if (buffer != 0)
                {
                    new Span<byte>((void*)buffer, (int)size).Clear();
                    Win32.CoTaskMemFree(buffer);
                }

                Marshal.FreeHGlobal(captionPtr);
                Marshal.FreeHGlobal(messagePtr);
            }
        }

        return false;
    }

    private static unsafe bool Check(nint buffer, uint size)
    {
        const int Max = 514;
        char* user = stackalloc char[Max], domain = stackalloc char[Max], password = stackalloc char[Max];
        try
        {
            uint userLength = Max, domainLength = Max, passwordLength = Max;
            if (!Win32.CredUnPackAuthenticationBufferW(Win32.CRED_PACK_PROTECTED_CREDENTIALS, buffer, size,
                    user, ref userLength, domain, ref domainLength, password, ref passwordLength))
            {
                Log.Warn($"Could not read the Windows credential prompt's answer ({Marshal.GetLastPInvokeError()})");
                return false;
            }

            // "DOMAIN\user" (or "MicrosoftAccount\name@example.com") comes back in the user name.
            var name = new ReadOnlySpan<char>(user, (int)Math.Min(userLength, Max)).TrimEnd('\0');
            int slash = name.IndexOf('\\');
            string account = slash >= 0 ? name[(slash + 1)..].ToString() : name.ToString();
            string? domainName = slash >= 0 ? name[..slash].ToString() : (domainLength > 1 ? new string(domain).TrimEnd('\0') : null);

            fixed (char* accountPtr = account)
            fixed (char* domainPtr = domainName)
            {
                if (!Win32.LogonUserW(accountPtr, domainPtr, password, Win32.LOGON32_LOGON_INTERACTIVE, Win32.LOGON32_PROVIDER_DEFAULT, out var token))
                    return false;
                Win32.CloseHandle(token);
                return true;
            }
        }
        finally
        {
            new Span<char>(password, Max).Clear();
        }
    }
}
