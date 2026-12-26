using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinControlBar.App.Mcp;

/// <summary>
/// Current-user DPAPI envelope for the MCP bearer token. The service is never
/// enabled from this file; losing/unprotecting the blob fails closed.
/// </summary>
public sealed class McpSecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WinControlBar.Mcp.v3.Secret");
    private sealed class Envelope
    {
        [JsonPropertyName("v")] public string V { get; set; } = "1";
        [JsonPropertyName("alg")] public string Alg { get; set; } = "dpapi-currentuser";
        [JsonPropertyName("blob")] public string Blob { get; set; } = "";
    }

    public string FilePath { get; }

    public McpSecretStore(string path) { FilePath = path; }

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Returns false with a non-sensitive error code; never falls back to plaintext.</summary>
    public bool TryLoad(out string token, out string errorCode)
    {
        token = "";
        errorCode = "";
        try
        {
            if (!File.Exists(FilePath)) { errorCode = "secret_missing"; return false; }
            var env = JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(FilePath));
            if (env == null || env.V != "1" || env.Alg != "dpapi-currentuser" || string.IsNullOrEmpty(env.Blob))
            { errorCode = "secret_invalid_envelope"; return false; }
            byte[] encrypted;
            try { encrypted = Convert.FromBase64String(env.Blob); }
            catch (FormatException) { errorCode = "secret_invalid_base64"; return false; }
            byte[] plain = Dpapi.Unprotect(encrypted, Entropy);
            try
            {
                var s = Encoding.UTF8.GetString(plain);
                if (s.Length != 64 || s.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)))
                { errorCode = "secret_invalid_token"; return false; }
                token = s;
                return true;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (CryptographicException) { errorCode = "secret_unprotect_failed"; return false; }
        catch (JsonException) { errorCode = "secret_invalid_json"; return false; }
        catch (IOException) { errorCode = "secret_io_failed"; return false; }
        catch (UnauthorizedAccessException) { errorCode = "secret_unreadable"; return false; }
    }

    public bool TryRotate(out string token, out string errorCode)
    {
        token = NewToken();
        errorCode = "";
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var protectedBytes = Dpapi.Protect(Encoding.UTF8.GetBytes(token), Entropy);
            var json = JsonSerializer.SerializeToUtf8Bytes(new Envelope { Blob = Convert.ToBase64String(protectedBytes) });
            tmp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(json);
                fs.Flush(true);
            }
            File.Move(tmp, FilePath, overwrite: true);
            tmp = null;
            return true;
        }
        catch (CryptographicException) { errorCode = "secret_protect_failed"; }
        catch (IOException) { errorCode = "secret_write_failed"; }
        catch (UnauthorizedAccessException) { errorCode = "secret_write_denied"; }
        finally { if (tmp != null) { try { File.Delete(tmp); } catch { } } }
        if (errorCode != "") token = "";
        return errorCode == "";
    }
}

internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public IntPtr pbData; }
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, IntPtr szDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] Transform(byte[] input, byte[] entropy, bool protect)
    {
        IntPtr inPtr = Marshal.AllocHGlobal(input.Length);
        IntPtr entPtr = Marshal.AllocHGlobal(entropy.Length);
        DataBlob outBlob = default;
        try
        {
            Marshal.Copy(input, 0, inPtr, input.Length);
            Marshal.Copy(entropy, 0, entPtr, entropy.Length);
            var inBlob = new DataBlob { cbData = input.Length, pbData = inPtr };
            var entBlob = new DataBlob { cbData = entropy.Length, pbData = entPtr };
            bool ok = protect
                ? CryptProtectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(entPtr);
        }
    }
    public static byte[] Protect(byte[] plain, byte[] entropy) => Transform(plain, entropy, true);
    public static byte[] Unprotect(byte[] encrypted, byte[] entropy) => Transform(encrypted, entropy, false);
}
