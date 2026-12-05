using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Honest.AppRouter.Core.Services;

namespace Honest.AppRouter.Infrastructure.Security;

/// <summary>
/// Защита секретов через Windows DPAPI (CryptProtectData) в области текущего пользователя.
/// Реализовано прямым P/Invoke, без дополнительных зависимостей.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HONEST-AppRouter-v1");

    private const int CryptProtectUiForbidden = 0x1;
    private const int CryptProtectLocalMachine = 0x4;

    public bool IsAvailable => OperatingSystem.IsWindows();

    public string? Protect(string plainText)
    {
        if (!IsAvailable)
        {
            return null;
        }

        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        try
        {
            var data = Encoding.UTF8.GetBytes(plainText);
            return Convert.ToBase64String(Transform(data, encrypt: true));
        }
        catch
        {
            return null;
        }
    }

    public string? Unprotect(string? protectedBase64)
    {
        if (!IsAvailable)
        {
            return null;
        }

        if (string.IsNullOrEmpty(protectedBase64))
        {
            return string.Empty;
        }

        try
        {
            var data = Convert.FromBase64String(protectedBase64);
            return Encoding.UTF8.GetString(Transform(data, encrypt: false));
        }
        catch
        {
            return null;
        }
    }

    public string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        // UUID пользователя внутри vless-ссылки.
        var scrubbed = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"(vless://)([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
            "$1<UUID>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        scrubbed = System.Text.RegularExpressions.Regex.Replace(
            scrubbed,
            @"(pbk=)[A-Za-z0-9_\-]+",
            "$1<PUBKEY>");

        scrubbed = System.Text.RegularExpressions.Regex.Replace(
            scrubbed,
            @"(token=)[^&\s]+",
            "$1<TOKEN>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Полные URL подписок оставляем только схему и хост.
        scrubbed = System.Text.RegularExpressions.Regex.Replace(
            scrubbed,
            @"(https?://[^/\s]+/)[^\s""']{8,}",
            "$1<REDACTED>");

        return scrubbed;
    }

    private static byte[] Transform(byte[] data, bool encrypt)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        var entropy = new DataBlob();

        try
        {
            input = DataBlob.FromBytes(data);
            entropy = DataBlob.FromBytes(Entropy);

            var ok = encrypt
                ? CryptProtectData(ref input, "HONEST AppRouter", ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, ref output);

            if (!ok)
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            return output.ToArray();
        }
        finally
        {
            output.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;

        public static DataBlob FromBytes(byte[] bytes)
        {
            var blob = new DataBlob
            {
                Size = bytes.Length,
                Data = Marshal.AllocHGlobal(bytes.Length)
            };
            Marshal.Copy(bytes, 0, blob.Data, bytes.Length);
            return blob;
        }

        public byte[] ToArray()
        {
            if (Size <= 0 || Data == IntPtr.Zero)
            {
                return Array.Empty<byte>();
            }

            var bytes = new byte[Size];
            Marshal.Copy(Data, bytes, 0, Size);
            return bytes;
        }

        public void Free()
        {
            if (Data != IntPtr.Zero)
            {
                // Буфер выделен LocalAlloc внутри DPAPI.
                LocalFree(Data);
                Data = IntPtr.Zero;
            }
        }
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn, string? description, ref DataBlob entropy, IntPtr reserved,
        IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved,
        IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);
}
