using System.Security.Cryptography;

namespace WinControlBar.App.Services;

/// <summary>
/// Pure approval-time helpers for managed Provider executables. Hashing only
/// reads the selected file; it never launches, copies or modifies it.
/// </summary>
public static class ProviderRuntimePolicy
{
    public static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("path is required", nameof(path));
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
