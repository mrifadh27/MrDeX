using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace MrDeX.Core.Security;

/// <summary>Protects small secrets so that only the same Windows user on the same machine can read them back.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);

    byte[] Unprotect(byte[] protectedData);
}

/// <summary>Windows Data Protection API, current-user scope, with application-specific entropy. No UI is ever shown.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    private const int UiForbidden = 0x1;
    private static readonly byte[] Entropy = "MrDeX.identity.v1"u8.ToArray();

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn, string? description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    public byte[] Protect(byte[] plain) => Transform(plain, protect: true);

    public byte[] Unprotect(byte[] protectedData) => Transform(protectedData, protect: false);

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inBlob = default(DataBlob);
        var entropyBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        try
        {
            inBlob = ToBlob(input);
            entropyBlob = ToBlob(Entropy);
            var ok = protect
                ? CryptProtectData(ref inBlob, "MrDeX", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob);
            if (!ok)
            {
                throw new CryptographicException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }

            var result = new byte[outBlob.Length];
            Marshal.Copy(outBlob.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            Free(inBlob, wipe: true);
            Free(entropyBlob, wipe: false);
            if (outBlob.Data != IntPtr.Zero)
            {
                if (!protect)
                {
                    // Decrypted secret material: clear it before handing the memory back.
                    var zero = new byte[outBlob.Length];
                    Marshal.Copy(zero, 0, outBlob.Data, zero.Length);
                }

                LocalFree(outBlob.Data);
            }
        }
    }

    private static DataBlob ToBlob(byte[] data)
    {
        var blob = new DataBlob { Length = data.Length, Data = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        Marshal.Copy(data, 0, blob.Data, data.Length);
        return blob;
    }

    private static void Free(DataBlob blob, bool wipe)
    {
        if (blob.Data == IntPtr.Zero)
        {
            return;
        }

        if (wipe)
        {
            var zero = new byte[blob.Length];
            Marshal.Copy(zero, 0, blob.Data, zero.Length);
        }

        Marshal.FreeHGlobal(blob.Data);
    }
}
