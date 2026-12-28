using System.Globalization;
using System.Security.Cryptography;

namespace WinControlBar.Hub.Core.Host;

/// <summary>
/// Per-process credentials and identity for one native Hub instance. Tokens are
/// random 256-bit lowercase hexadecimal strings; the hub instance id is 128 bits.
/// Values are never printed by <see cref="ToString"/> and must not be logged.
/// </summary>
public sealed class HubRuntimeIdentity
{
    public const int TokenHexLength = 64;
    public const int HubInstanceIdHexLength = 32;

    public HubRuntimeIdentity(
        string hubInstanceId,
        string providerToken,
        string readToken,
        string manageToken,
        string bridgeToken,
        int? pid = null,
        double? startedAtSeconds = null)
    {
        HubInstanceId = RequireLowerHex(hubInstanceId, HubInstanceIdHexLength, nameof(hubInstanceId));
        ProviderToken = RequireLowerHex(providerToken, TokenHexLength, nameof(providerToken));
        ReadToken = RequireLowerHex(readToken, TokenHexLength, nameof(readToken));
        ManageToken = RequireLowerHex(manageToken, TokenHexLength, nameof(manageToken));
        BridgeToken = RequireLowerHex(bridgeToken, TokenHexLength, nameof(bridgeToken));

        if (!AreDistinct(ProviderToken, ReadToken, ManageToken, BridgeToken))
            throw new ArgumentException("all Hub role tokens must be distinct");

        Pid = pid ?? Environment.ProcessId;
        if (Pid <= 0)
            throw new ArgumentOutOfRangeException(nameof(pid));

        double started = startedAtSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (!double.IsFinite(started) || started < 0)
            throw new ArgumentOutOfRangeException(nameof(startedAtSeconds));
        StartedAtSeconds = started;
    }

    public string HubInstanceId { get; }
    public string ProviderToken { get; }
    public string ReadToken { get; }
    public string ManageToken { get; }
    public string BridgeToken { get; }
    public int Pid { get; }
    public double StartedAtSeconds { get; }

    public static HubRuntimeIdentity CreateRandom()
    {
        string provider = NewHexToken();
        string read;
        string manage;
        string bridge;
        do
        {
            read = NewHexToken();
            manage = NewHexToken();
            bridge = NewHexToken();
        }
        while (!AreDistinct(provider, read, manage, bridge));

        return new HubRuntimeIdentity(
            NewHex(HubInstanceIdHexLength / 2),
            provider,
            read,
            manage,
            bridge);
    }

    public override string ToString() => "HubRuntimeIdentity(" + HubInstanceId + ")";

    private static string NewHexToken() => NewHex(TokenHexLength / 2);

    private static string NewHex(int bytes)
    {
        Span<byte> buffer = stackalloc byte[bytes];
        RandomNumberGenerator.Fill(buffer);
        return Convert.ToHexString(buffer).ToLowerInvariant();
    }

    private static bool AreDistinct(params string[] values) =>
        values.Distinct(StringComparer.Ordinal).Count() == values.Length;

    private static string RequireLowerHex(string? value, int length, string name)
    {
        if (value is null || value.Length != length)
            throw new ArgumentException(name + " must be " + length + " lowercase hex characters", name);
        foreach (char ch in value)
        {
            bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
            if (!hex)
                throw new ArgumentException(name + " must be lowercase hexadecimal", name);
        }
        return value;
    }
}
