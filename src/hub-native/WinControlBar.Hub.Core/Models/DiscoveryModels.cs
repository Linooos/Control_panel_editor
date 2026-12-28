using System.Text.Json.Serialization;

namespace WinControlBar.Hub.Core.Models;

public static class DiscoveryContract
{
    public const int Api = 2;
    public const int Proto = 2;
    public const int MaxDiscoveryBytes = 64 * 1024;
    public const string LoopbackHost = "127.0.0.1";
}

/// <summary>
/// Discovery document written atomically to <c>hub.json</c>. Existing fields
/// consumed by wcb.v4 discovery, the v4 Hook poller and the App are preserved;
/// <c>manageToken</c>, <c>runtime</c> and <c>runtimeVersion</c> are additive.
/// Token values are 64 lowercase hex characters (256 bits).
/// </summary>
public sealed class HubDiscoveryDocument
{
    [JsonPropertyName("api")] public int Api { get; init; } = DiscoveryContract.Api;
    [JsonPropertyName("proto")] public int Proto { get; init; } = DiscoveryContract.Proto;
    [JsonPropertyName("hubInstanceId")] public string HubInstanceId { get; init; } = "";
    [JsonPropertyName("url")] public string Url { get; init; } = "";
    [JsonPropertyName("port")] public int Port { get; init; }
    [JsonPropertyName("token")] public string Token { get; init; } = "";
    [JsonPropertyName("readToken")] public string ReadToken { get; init; } = "";
    [JsonPropertyName("manageToken")] public string ManageToken { get; init; } = "";
    [JsonPropertyName("pid")] public int Pid { get; init; }
    [JsonPropertyName("startedAt")] public double StartedAt { get; init; }
    [JsonPropertyName("leaseTtlSec")] public double LeaseTtlSec { get; init; } = HubCommandLine.DefaultLeaseTtlSec;
    [JsonPropertyName("schemaVersion")] public int? SchemaVersion { get; init; }
    [JsonPropertyName("catalogVersion")] public string? CatalogVersion { get; init; }
    [JsonPropertyName("catalogHash")] public string? CatalogHash { get; init; }
    [JsonPropertyName("catalogAvailable")] public bool CatalogAvailable { get; init; }
    [JsonPropertyName("runtime")] public string Runtime { get; init; } = HubCommandLine.RuntimeName;
    [JsonPropertyName("runtimeVersion")] public string RuntimeVersion { get; init; } = HubCommandLine.Version;
}

/// <summary>
/// Discovery document written atomically to <c>bridge.json</c>. The same file
/// is consumed by the legacy proto2 bridge client and the v4 Hook poller.
/// </summary>
public sealed class BridgeDiscoveryDocument
{
    [JsonPropertyName("proto")] public int Proto { get; init; } = DiscoveryContract.Proto;
    [JsonPropertyName("api")] public int Api { get; init; } = DiscoveryContract.Api;
    [JsonPropertyName("hubInstanceId")] public string HubInstanceId { get; init; } = "";
    [JsonPropertyName("host")] public string Host { get; init; } = DiscoveryContract.LoopbackHost;
    [JsonPropertyName("port")] public int Port { get; init; }
    [JsonPropertyName("bridgeToken")] public string BridgeToken { get; init; } = "";
    [JsonPropertyName("schemaVersion")] public int? SchemaVersion { get; init; }
    [JsonPropertyName("catalogVersion")] public string? CatalogVersion { get; init; }
    [JsonPropertyName("catalogHash")] public string? CatalogHash { get; init; }
}
