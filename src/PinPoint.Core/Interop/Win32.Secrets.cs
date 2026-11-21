using System.Runtime.InteropServices;

namespace PinPoint.Core.Interop;

/// <summary>DPAPI (encryption tied to the Windows account) and the Windows credential prompt.</summary>
public static unsafe partial class Win32
{
    public const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    public const uint CREDUIWIN_ENUMERATE_CURRENT_USER = 0x200;
    public const uint CRED_PACK_PROTECTED_CREDENTIALS = 0x1;
    public const int LOGON32_LOGON_INTERACTIVE = 2;
    public const int LOGON32_PROVIDER_DEFAULT = 0;
    public const uint ERROR_CANCELLED = 1223;

    [StructLayout(LayoutKind.Sequential)]
    public struct DATA_BLOB
    {
        public uint cbData;
        public nint pbData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CREDUI_INFOW
    {
        public int cbSize;
        public nint hwndParent;
        public nint pszMessageText;
        public nint pszCaptionText;
        public nint hbmBanner;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CryptProtectData(ref DATA_BLOB pDataIn, nint szDataDescr, ref DATA_BLOB pOptionalEntropy,
        nint pvReserved, nint pPromptStruct, uint dwFlags, out DATA_BLOB pDataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CryptUnprotectData(ref DATA_BLOB pDataIn, nint ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        nint pvReserved, nint pPromptStruct, uint dwFlags, out DATA_BLOB pDataOut);

    [LibraryImport("kernel32.dll")]
    public static partial nint LocalFree(nint hMem);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint hObject);

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(nint pv);

    [LibraryImport("credui.dll")]
    public static partial uint CredUIPromptForWindowsCredentialsW(ref CREDUI_INFOW pUiInfo, uint dwAuthError, ref uint pulAuthPackage,
        nint pvInAuthBuffer, uint ulInAuthBufferSize, out nint ppvOutAuthBuffer, out uint pulOutAuthBufferSize, nint pfSave, uint dwFlags);

    [LibraryImport("credui.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredUnPackAuthenticationBufferW(uint dwFlags, nint pAuthBuffer, uint cbAuthBuffer,
        char* pszUserName, ref uint pcchMaxUserName, char* pszDomainName, ref uint pcchMaxDomainName,
        char* pszPassword, ref uint pcchMaxPassword);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LogonUserW(char* lpszUsername, char* lpszDomain, char* lpszPassword,
        int dwLogonType, int dwLogonProvider, out nint phToken);
}
