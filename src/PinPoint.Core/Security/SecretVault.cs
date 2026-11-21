using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PinPoint.Core.Interop;

namespace PinPoint.Core.Security;

/// <summary>
/// Encrypts secrets with Windows' Data Protection API, tied to the signed-in Windows account (the way browsers
/// keep saved passwords). Only this Windows user on this PC can decrypt them; copying the files elsewhere,
/// or another account on the same PC, gets nothing readable. Showing a secret is gated separately by
/// a Windows Hello / password check in the app.
/// </summary>
public static class SecretVault
{
    private static readonly byte[] Entropy = "PinPoint secret v1"u8.ToArray();

    /// <summary>Marks an encrypted file (a secure snip's image), so a plain PNG is never mistaken for one.</summary>
    private static readonly byte[] FileMagic = "PPSECRET1\n"u8.ToArray();

    public static string ProtectString(string secret) => Convert.ToBase64String(Protect(Encoding.UTF8.GetBytes(secret)));

    public static string UnprotectString(string sealedSecret) => Encoding.UTF8.GetString(Unprotect(Convert.FromBase64String(sealedSecret)));

    public static byte[] ProtectFile(byte[] contents) => [.. FileMagic, .. Protect(contents)];

    public static bool IsProtectedFile(ReadOnlySpan<byte> contents) => contents.StartsWith(FileMagic);

    public static byte[] UnprotectFile(byte[] contents) =>
        IsProtectedFile(contents) ? Unprotect(contents[FileMagic.Length..]) : contents;

    public static unsafe byte[] Protect(byte[] data)
    {
        fixed (byte* input = data, entropy = Entropy)
        {
            var inBlob = new Win32.DATA_BLOB { cbData = (uint)data.Length, pbData = (nint)input };
            var entropyBlob = new Win32.DATA_BLOB { cbData = (uint)Entropy.Length, pbData = (nint)entropy };
            if (!Win32.CryptProtectData(ref inBlob, 0, ref entropyBlob, 0, 0, Win32.CRYPTPROTECT_UI_FORBIDDEN, out var outBlob))
                throw new CryptographicException(Marshal.GetLastPInvokeError());
            return TakeBlob(outBlob);
        }
    }

    public static unsafe byte[] Unprotect(byte[] data)
    {
        fixed (byte* input = data, entropy = Entropy)
        {
            var inBlob = new Win32.DATA_BLOB { cbData = (uint)data.Length, pbData = (nint)input };
            var entropyBlob = new Win32.DATA_BLOB { cbData = (uint)Entropy.Length, pbData = (nint)entropy };
            if (!Win32.CryptUnprotectData(ref inBlob, 0, ref entropyBlob, 0, 0, Win32.CRYPTPROTECT_UI_FORBIDDEN, out var outBlob))
                throw new CryptographicException(Marshal.GetLastPInvokeError());
            return TakeBlob(outBlob);
        }
    }

    private static byte[] TakeBlob(Win32.DATA_BLOB blob)
    {
        try
        {
            var bytes = new byte[blob.cbData];
            Marshal.Copy(blob.pbData, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            Win32.LocalFree(blob.pbData);
        }
    }
}
