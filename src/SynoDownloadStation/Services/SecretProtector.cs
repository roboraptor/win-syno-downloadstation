using System.Runtime.InteropServices;
using System.Text;

namespace SynoDownloadStation.Services;

public static class SecretProtector
{
    private const uint CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SynoDownloadStation.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
        DataBlob dataIn = CreateBlob(plainBytes);
        DataBlob entropy = CreateBlob(Entropy);
        DataBlob dataOut = default;

        try
        {
            if (!CryptProtectData(ref dataIn, "SynoDownloadStation", ref entropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out dataOut))
            {
                throw new InvalidOperationException($"Nepodařilo se zašifrovat heslo (chyba Windows DPAPI: {Marshal.GetLastWin32Error()}).");
            }

            byte[] protectedBytes = CopyAndFreeBlob(ref dataOut);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            FreeManagedBlob(ref dataIn);
            FreeManagedBlob(ref entropy);
            FreeNativeBlob(ref dataOut);
        }
    }

    public static string Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return string.Empty;
        }

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(protectedBase64);
        }
        catch (FormatException)
        {
            return string.Empty;
        }

        if (protectedBytes.Length == 0)
        {
            return string.Empty;
        }

        DataBlob dataIn = CreateBlob(protectedBytes);
        DataBlob entropy = CreateBlob(Entropy);
        DataBlob dataOut = default;

        try
        {
            if (!CryptUnprotectData(ref dataIn, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out dataOut))
            {
                return string.Empty;
            }

            byte[] plainBytes = CopyAndFreeBlob(ref dataOut);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            FreeManagedBlob(ref dataIn);
            FreeManagedBlob(ref entropy);
            FreeNativeBlob(ref dataOut);
        }
    }

    private static DataBlob CreateBlob(byte[] bytes)
    {
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob
        {
            cbData = bytes.Length,
            pbData = ptr
        };
    }

    private static byte[] CopyAndFreeBlob(ref DataBlob blob)
    {
        if (blob.pbData == IntPtr.Zero || blob.cbData <= 0)
        {
            FreeNativeBlob(ref blob);
            return Array.Empty<byte>();
        }

        byte[] result = new byte[blob.cbData];
        Marshal.Copy(blob.pbData, result, 0, blob.cbData);
        FreeNativeBlob(ref blob);
        return result;
    }

    private static void FreeManagedBlob(ref DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }

    private static void FreeNativeBlob(ref DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            LocalFree(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }
}
