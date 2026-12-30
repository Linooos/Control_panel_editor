using System.Globalization;
using WinControlBar.Hub.Core.Bridge;
using WinControlBar.Hub.Core.Legacy;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace WinControlBar.Hub.Core.Host;

/// <summary>
/// Composes and owns the complete native Hub runtime for one process lifetime:
/// single-instance lock, discovery, HTTP host, v4 runtime, legacy runtime,
/// proto2 bridge, optional Hook supervisor, background ticker and graceful
/// teardown. HTTP and Hook injection are never configured from HTTP routes.
/// </summary>
public sealed class HubApplication : IAsyncDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private readonly HubOptions _options;
    private readonly HubRuntimeIdentity _identity;
    private readonly V4Catalog _catalog;
    private readonly DiscoveryPublisher _publisher;
    private readonly HubLogger _logger;
    private readonly LegacyRuntime _legacy;
    private readonly LegacyBridgeServer? _bridge;
    private readonly V4Runtime _v4;
    private readonly HookSupervisor? _hook;
    private readonly ProviderSupervisor? _providerSupervisor;
    private readonly RuntimeHttpHost _host;
    private readonly CancellationTokenSource _tickerCts;
    private readonly Task _tickerTask;
    private int _disposed;

    private HubApplication(
        HubOptions options,
        HubRuntimeIdentity identity,
        V4Catalog catalog,
        DiscoveryPublisher publisher,
        HubLogger logger,
        LegacyRuntime legacy,
        LegacyBridgeServer? bridge,
        V4Runtime v4,
        HookSupervisor? hook,
        ProviderSupervisor? providerSupervisor,
        RuntimeHttpHost host,
        CancellationTokenSource tickerCts,
        Task tickerTask)
    {
        _options = options;
        _identity = identity;
        _catalog = catalog;
        _publisher = publisher;
        _logger = logger;
        _legacy = legacy;
        _bridge = bridge;
        _v4 = v4;
        _hook = hook;
        _providerSupervisor = providerSupervisor;
        _host = host;
        _tickerCts = tickerCts;
        _tickerTask = tickerTask;
    }

    public HubOptions Options => _options;
    public HubRuntimeIdentity Identity => _identity;
    public V4Catalog Catalog => _catalog;
    public HubLogger Logger => _logger;
    public RuntimeHttpHost HttpHost => _host;
    public LegacyRuntime Legacy => _legacy;
    public LegacyBridgeServer? Bridge => _bridge;
    public HookSupervisor? Hook => _hook;
    public ProviderSupervisor? ProviderRuntime => _providerSupervisor;
    public int Port => _host.Port;
    public int? BridgePort => _bridge?.Port;
    public bool IsRunning => _host.IsRunning;

    /// <summary>Compatibility line printed by the executable on stdout after discovery is published.</summary>
    public string ReadyLine =>
        "WCB-HUB2-READY " + _options.StateDir +
        " port=" + _host.Port.ToString(CultureInfo.InvariantCulture) +
        " catalog=" + (_legacy.CatalogAvailable ? "available" : "unavailable");

    public static async Task<HubApplication> StartAsync(
        HubOptions options,
        V4Catalog? catalog = null,
        HubRuntimeIdentity? identity = null,
        bool consoleLogger = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        catalog ??= V4Catalog.Default;
        identity ??= HubRuntimeIdentity.CreateRandom();
        cancellationToken.ThrowIfCancellationRequested();

        DiscoveryPublisher publisher = DiscoveryPublisher.Acquire(options, identity);
        HubLogger? logger = null;
        LegacyRuntime? legacy = null;
        LegacyBridgeServer? bridge = null;
        V4Runtime? v4 = null;
        HookSupervisor? hook = null;
        ProviderSupervisor? providerSupervisor = null;
        RuntimeHttpHost? host = null;
        CancellationTokenSource? tickerCts = null;
        Task? tickerTask = null;

        try
        {
            logger = new HubLogger(
                options.EffectiveLogFile,
                consoleEnabled: consoleLogger,
                secrets: new[]
                {
                    identity.ProviderToken,
                    identity.ReadToken,
                    identity.ManageToken,
                    identity.BridgeToken,
                },
                stateDir: options.StateDir);
            logger.Info("hub_starting", new Dictionary<string, object?>
            {
                ["requestedPort"] = options.Port,
                ["leaseTtlSec"] = options.LeaseTtlSec,
                ["noBridge"] = options.NoBridge,
                ["legacyProviderPublish"] = options.LegacyProviderPublish,
                ["noHook"] = options.NoHook,
                ["background"] = options.Background,
                ["runtimeVersion"] = HubCommandLine.Version,
            });

            var store = new DeploymentStore(options.StateDir);
            var manager = new DeploymentManager(store, catalog);

            LegacyRuntime localLegacy = new(new LegacyRuntimeOptions
            {
                HubInstanceId = identity.HubInstanceId,
                LeaseTtlSec = options.LeaseTtlSec,
                ProviderPublishEnabled = options.LegacyProviderPublish,
                CatalogFile = options.CatalogFile,
                HookConnected = () => bridge?.HookConnected ?? false,
                Log = line => logger.Info("legacy_runtime", new Dictionary<string, object?> { ["detail"] = line }),
            });
            legacy = localLegacy;

            if (!options.NoBridge)
            {
                var localBridge = new LegacyBridgeServer(new LegacyBridgeOptions
                {
                    HubInstanceId = identity.HubInstanceId,
                    BridgeToken = identity.BridgeToken,
                    CatalogAvailable = localLegacy.CatalogAvailable,
                    SchemaVersion = localLegacy.SchemaVersion,
                    CatalogVersion = localLegacy.CatalogVersion,
                    CatalogHash = localLegacy.CatalogHash,
                    Port = 0,
                    SnapshotProvider = localLegacy.GetSnapshotFrame,
                    EventSink = localLegacy.OnHookEvent,
                    Log = entry => logger.Info("legacy_bridge", new Dictionary<string, object?>
                    {
                        ["bridgeEvent"] = entry.Event,
                        ["code"] = entry.Code,
                        ["seq"] = entry.Seq,
                        ["suppressed"] = entry.Suppressed,
                    }),
                });
                bridge = localBridge;
                localLegacy.SnapshotSink = (frame, seq) =>
                {
                    _ = localBridge.SubmitLegacySnapshotAsync(frame, seq);
                };
                localLegacy.HookConnectedProvider = () => localBridge.HookConnected;
            }

            V4Runtime localV4 = new(
                manager,
                catalog,
                options.LeaseTtlSec,
                onInternalError: (where, ex) => logger.Exception(
                    "v4_internal_error",
                    ex,
                    new Dictionary<string, object?> { ["where"] = where }));
            v4 = localV4;

            if (!options.NoHook)
            {
                HookSupervisorOptions hookOptions = HookSupervisorOptions.FromHubOptions(options);
                hook = new HookSupervisor(
                    hookOptions,
                    bridgeConnected: () => bridge?.HookConnected ?? false,
                    log: line => logger.Info("hook_supervisor", new Dictionary<string, object?> { ["detail"] = line }));
            }

            var providerRuntimeStore = new ProviderRuntimeStore(options.StateDir);
            var localProviderSupervisor = new ProviderSupervisor(
                providerRuntimeStore,
                localV4,
                () => manager.ListActive()
                    .Select(record => record.Blueprint.Provider.Id)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                options.HubFile,
                log: line => logger.Info("provider_supervisor", new Dictionary<string, object?> { ["detail"] = line }));
            providerSupervisor = localProviderSupervisor;

            RuntimeHttpHost localHost = new(
                options,
                identity,
                localV4,
                localLegacy,
                manager,
                store,
                logger,
                bridgeServer: bridge,
                hookSupervisor: hook,
                providerStatuses: () => localV4.GetProviderStatuses()
                    .Select(p => new HubProviderStatus(p.Id, p.Online, p.Registered, p.LeaseEpoch, p.LeaseExpiresAt))
                    .ToArray(),
                deploymentCounts: () => new HubDeploymentCounts(
                    manager.ActiveDeploymentCount,
                    manager.RetiredDeploymentCount,
                    manager.RetainedRevisionCount),
                providerRuntime: localProviderSupervisor);
            host = localHost;

            await localHost.StartAsync(cancellationToken).ConfigureAwait(false);
            if (bridge is not null) await bridge.StartAsync(cancellationToken).ConfigureAwait(false);
            if (hook is not null) await hook.StartAsync(cancellationToken).ConfigureAwait(false);

            var legacyCatalog = new LegacyCatalogInfo(
                localLegacy.CatalogAvailable,
                localLegacy.SchemaVersion,
                localLegacy.CatalogVersion,
                localLegacy.CatalogHash);
            publisher.Publish(localHost.Port, bridge?.Port, legacyCatalog);

            try
            {
                localProviderSupervisor.Start();
            }
            catch (Exception ex)
            {
                logger.Exception("provider_supervisor_start_failed", ex);
            }

            var localTickerCts = new CancellationTokenSource();
            Task localTickerTask = Task.Run(
                () => TickLoopAsync(localV4, localLegacy, localProviderSupervisor, logger, localTickerCts.Token),
                CancellationToken.None);
            tickerCts = localTickerCts;
            tickerTask = localTickerTask;

            var app = new HubApplication(
                options,
                identity,
                catalog,
                publisher,
                logger,
                localLegacy,
                bridge,
                localV4,
                hook,
                localProviderSupervisor,
                localHost,
                localTickerCts,
                localTickerTask);

            logger.Info("hub_started", new Dictionary<string, object?>
            {
                ["port"] = localHost.Port,
                ["bridgePort"] = bridge?.Port ?? 0,
                ["bridgeEnabled"] = bridge is not null,
                ["hookEnabled"] = !options.NoHook,
                ["hubInstanceId"] = identity.HubInstanceId,
                ["leaseTtlSec"] = options.LeaseTtlSec,
                ["legacyCatalogAvailable"] = localLegacy.CatalogAvailable,
            });
            return app;
        }
        catch (Exception ex)
        {
            logger?.Exception("hub_start_failed", ex);
            if (tickerCts is not null) tickerCts.Cancel();
            if (tickerTask is not null)
            {
                try { await Task.WhenAny(tickerTask, Task.Delay(500)).ConfigureAwait(false); } catch { /* ignore */ }
            }
            if (tickerCts is not null) tickerCts.Dispose();
            if (hook is not null)
            {
                try { await hook.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }
            if (providerSupervisor is not null)
            {
                try { providerSupervisor.Dispose(); } catch { /* ignore */ }
            }
            if (host is not null)
            {
                try { await host.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }
            if (bridge is not null)
            {
                try { await bridge.StopAsync().ConfigureAwait(false); } catch { /* ignore */ }
                try { await bridge.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }
            if (legacy is not null)
            {
                try { legacy.Stop(); } catch { /* ignore */ }
            }
            if (v4 is not null)
            {
                try { v4.Dispose(); } catch { /* ignore */ }
            }
            try { publisher.Dispose(); } catch { /* ignore */ }
            logger?.Dispose();
            throw;
        }
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _logger.Info("hub_stopping"); } catch { /* ignore */ }

        try { _tickerCts.Cancel(); } catch { /* ignore */ }
        try { await Task.WhenAny(_tickerTask, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false); } catch { /* ignore */ }

        if (_providerSupervisor is not null)
        {
            try { _providerSupervisor.Dispose(); } catch (Exception ex) { _logger.Exception("provider_supervisor_stop_failed", ex); }
        }

        try { _legacy.Stop(); } catch (Exception ex) { _logger.Exception("legacy_stop_failed", ex); }
        try { await _host.DisposeAsync().ConfigureAwait(false); } catch (Exception ex) { _logger.Exception("http_stop_failed", ex); }

        if (_bridge is not null)
        {
            try { await _bridge.StopAsync().ConfigureAwait(false); } catch (Exception ex) { _logger.Exception("bridge_stop_failed", ex); }
            try { await _bridge.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }

        if (_hook is not null)
        {
            try { await _hook.StopAsync().ConfigureAwait(false); } catch (Exception ex) { _logger.Exception("hook_stop_failed", ex); }
            try { await _hook.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }

        // Delete only our own discovery files, then release the process lock.
        try { _publisher.Dispose(); } catch (Exception ex) { _logger.Exception("discovery_cleanup_failed", ex); }
        try { _logger.Info("hub_stopped"); } catch { /* ignore */ }
        try { _tickerCts.Dispose(); } catch { /* ignore */ }
        try { _v4.Dispose(); } catch { /* ignore */ }
        _logger.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private static async Task TickLoopAsync(
        V4Runtime v4,
        LegacyRuntime legacy,
        ProviderSupervisor providerSupervisor,
        HubLogger logger,
        CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TickInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                try { v4.Tick(now); } catch (Exception ex) { logger.Exception("v4_tick_failed", ex); }
                try { legacy.Tick(now); } catch (Exception ex) { logger.Exception("legacy_tick_failed", ex); }
                try { providerSupervisor.Tick(now); } catch (Exception ex) { logger.Exception("provider_supervisor_tick_failed", ex); }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
