using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Contracts;

/// <summary>Raw HTTP response returned by a runtime module to the loopback host.</summary>
public sealed record HubHttpResponse(
    int StatusCode,
    byte[] Body,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>
/// v4 runtime module: provider leases/registry, active deployment state,
/// authoritative item trackers, event queues and the read-only v4 projections.
/// Implementations must follow docs/spec/hub-runtime-csharp-v1.md. Provider
/// publishing is not part of this interface.
/// </summary>
public interface IV4Runtime
{
    string CatalogVersion { get; }
    string CatalogHash { get; }
    long SnapshotSeq { get; }

    HubHttpResponse GetCatalog();
    HubHttpResponse GetSnapshot(string? providerId);

    HubHttpResponse RegisterProvider(string providerId, byte[]? rawBody, long? expectedEpoch);
    HubHttpResponse SetProviderOnline(string providerId, byte[] rawBody, long? expectedEpoch);
    HubHttpResponse PollProviderEvents(string providerId, string? afterRaw, long? expectedEpoch);
    HubHttpResponse PatchItem(string providerId, string groupId, byte[] rawBody, long? expectedEpoch);

    /// <summary>Hook ingress: validates against active deployments and enqueues.</summary>
    HubHttpResponse IngressBridgeEvent(string providerId, byte[] rawBody);

    /// <summary>Expires leases and pending toggle/commit slots; never retries events.</summary>
    void Tick(DateTimeOffset now);
}

/// <summary>
/// Frozen legacy v2 runtime used only for read/bridge compatibility and, when
/// explicitly enabled, legacy provider publishing. Never reads or mutates v4
/// runtime state.
/// </summary>
public interface ILegacyRuntime
{
    bool ProviderPublishEnabled { get; }
    HubHttpResponse GetHealth();
    HubHttpResponse GetCatalog();
    HubHttpResponse GetAppSnapshot();
    HubHttpResponse GetDebugSnapshot();

    /// <summary>
    /// Handles a <c>/v2/providers/{id}/{action}</c> request. The host performs
    /// auth and the default-off provider-publish gate before calling this.
    /// </summary>
    HubHttpResponse HandleProviderRequest(
        string method,
        string providerId,
        string action,
        string? query,
        IReadOnlyDictionary<string, string> headers,
        byte[]? rawBody);

    void Tick(DateTimeOffset now);
}

/// <summary>
/// Loopback HTTP host. Owns authentication/routing/discovery/limits and
/// dispatches to <see cref="IV4Runtime"/>, <see cref="ILegacyRuntime"/>,
/// <see cref="IDeploymentManager"/> and <see cref="IDeploymentStore"/>.
/// </summary>
public interface IRuntimeHttpHost : IAsyncDisposable
{
    string Host { get; }
    int Port { get; }
    bool IsRunning { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Bridge transport. The TCP proto2 listener is legacy-compatible; the v4
/// Hook uses loopback HTTP polling and only its event ingress goes through
/// <see cref="IV4Runtime.IngressBridgeEvent"/>.
/// </summary>
public interface IBridgeServer : IAsyncDisposable
{
    int Port { get; }
    bool IsRunning { get; }
    bool HookConnected { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>Queue latest-wins legacy snapshot for the authenticated proto2 Hook.</summary>
    ValueTask SubmitLegacySnapshotAsync(
        ReadOnlyMemory<byte> snapshotFrameUtf8,
        long sequence,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Durable storage for immutable approved deployments and their slot status.
/// Implementations must be atomic, fail-closed on corrupt data and current-user
/// ACL protected. Runtime item state/pending/queues are not persisted.
/// </summary>
public interface IDeploymentStore
{
    DeploymentStoreState Load();
    void Save(DeploymentStoreState state);
}

/// <summary>
/// App-only deployment control operations. All mutation methods enforce CAS,
/// provider-binding uniqueness and active resource limits before persistence.
/// </summary>
public interface IDeploymentManager
{
    IReadOnlyList<DeploymentRecord> ListActive();
    DeploymentRecord? Get(string deploymentId, long? revision = null);
    DeploymentRecord Deploy(DeploymentPutRequest request);
    DeploymentRecord Rollback(string deploymentId, RollbackRequest request);
    DeploymentRecord Retire(string deploymentId, RetireRequest request);
}

public sealed record HookSupervisorStatus(
    bool Enabled,
    bool Injected,
    int? TargetPid,
    bool BridgeConnected,
    string? LastError);

/// <summary>
/// Future Hub-owned Hook injector/watchdog. Port of the existing ShellHost
/// attachment responsibility; it is never controllable through HTTP routes.
/// </summary>
public interface IHookSupervisor : IAsyncDisposable
{
    HookSupervisorStatus Status { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
