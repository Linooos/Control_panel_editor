using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Host;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace HubHostTests;

internal static class Program
{
    private static int _checks;
    private static int _failures;
    private static readonly Regex Hex64 = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Hex32 = new(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);

    private static async Task<int> Main()
    {
        await RunSuite("discovery", RunDiscoveryTests);
        await RunSuite("auth", RunAuthMatrixTests);
        await RunSuite("control", RunControlLifecycleTests);
        await RunSuite("protocol", RunProtocolAndBodyTests);
        await RunSuite("legacy", RunLegacyEnabledTests);
        await RunSuite("concurrency", RunConcurrencyAndLimitTests);
        await RunSuite("logging", RunLoggingTests);
        await RunSuite("application", RunApplicationLifecycleTests);
        await RunSuite("cli", RunCliLifecycleTests);
        await RunSuite("sdk", RunSdkCompatibilityTest);

        Console.WriteLine($"{(_failures == 0 ? "PASS" : "FAIL")}: {_checks} checks, {_failures} failure(s)");
        return _failures == 0 ? 0 : 1;
    }

    private static async Task RunSuite(string name, Func<Task> suite)
    {
        try
        {
            await suite();
        }
        catch (Exception ex)
        {
            _failures++;
            Console.Error.WriteLine("FAIL: suite " + name + " threw " + ex.GetType().Name + ": " + ex.Message);
            Console.Error.WriteLine(ex.StackTrace);
        }
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition)
        {
            _failures++;
            Console.Error.WriteLine("FAIL: " + name);
        }
    }

    private static void Equal<T>(T actual, T expected, string name)
    {
        _checks++;
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            _failures++;
            Console.Error.WriteLine($"FAIL: {name} (expected={expected}, actual={actual})");
        }
    }

    private static void AssertError(HttpResult result, int status, string code, string name, string? path = null)
    {
        Equal(result.Status, status, name + " status");
        Equal(result.ErrorCode, code, name + " code");
        JsonElement? err = result.Error;
        Check(err.HasValue, name + " error object");
        if (err is { } error)
        {
            Check(error.TryGetProperty("message", out JsonElement message) &&
                  message.ValueKind == JsonValueKind.String &&
                  !string.IsNullOrEmpty(message.GetString()), name + " message");
            if (path is not null)
            {
                Equal(error.TryGetProperty("path", out JsonElement p) ? p.GetString() : null, path, name + " path");
            }
        }
    }

    private static void AssertRawError(RawHttpResponse response, int status, string code, string name)
    {
        Equal(response.Status, status, name + " status");
        string? actualCode = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(response.Body);
            if (doc.RootElement.TryGetProperty("error", out JsonElement error) &&
                error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out JsonElement codeElement))
            {
                actualCode = codeElement.GetString();
            }
        }
        catch
        {
            // Reported by the code assertion below.
        }
        Equal(actualCode, code, name + " code");
    }

    private static string NormalizeAllow(string? value) =>
        value is null ? "" : Regex.Replace(value, @"\s*,\s*", ",");

    private static void AssertAllow(HttpResult result, string expected, string name)
    {
        string actual = result.Headers.TryGetValue("Allow", out string? allow) ? allow : "";
        Equal(NormalizeAllow(actual), NormalizeAllow(expected), name);
    }

    private static void AssertNoSecrets(HttpResult result, TestHub hub, string name)
    {
        Check(!result.Text.Contains(hub.Identity.ProviderToken, StringComparison.Ordinal), name + " no provider token");
        Check(!result.Text.Contains(hub.Identity.ReadToken, StringComparison.Ordinal), name + " no read token");
        Check(!result.Text.Contains(hub.Identity.ManageToken, StringComparison.Ordinal), name + " no manage token");
        Check(!result.Text.Contains(hub.Identity.BridgeToken, StringComparison.Ordinal), name + " no bridge token");
    }

    private static string ReadTextShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string BuildPutBody(
        string deploymentId,
        long revision,
        long baseRevision,
        string provider = "fan.provider",
        int order = 100,
        string providerTitle = "Fan Controls",
        string groupId = "power",
        string label = "Power",
        string approvedAt = "2026-12-28T12:00:00Z")
    {
        var payload = new
        {
            deploymentId,
            revision,
            baseRevision,
            approvedAt,
            approvedBy = "local-operator",
            blueprint = new
            {
                provider = new { id = provider, title = providerTitle, order },
                groups = new[]
                {
                    new
                    {
                        id = groupId,
                        title = "Power",
                        template = "v4.action_tile",
                        items = new[]
                        {
                            new
                            {
                                id = "toggle",
                                slot = "action",
                                kind = "v4.button",
                                stateRev = 0,
                                props = new Dictionary<string, object?>
                                {
                                    ["label"] = label,
                                    ["glyph"] = "\ue713",
                                },
                            },
                        },
                    },
                },
            },
        };
        return JsonSerializer.Serialize(payload);
    }

    private static string BuildRollbackBody(long baseRevision, long toRevision) =>
        JsonSerializer.Serialize(new { baseRevision, toRevision });

    private static string BuildRetireBody(long baseRevision) =>
        JsonSerializer.Serialize(new { baseRevision });

    private static async Task DeployAndRegisterAsync(TestHub hub, string deploymentId = "fan-controls", string provider = "fan.provider")
    {
        HttpResult deploy = await hub.JsonPutAsync(
            "/control/v1/deployments/" + deploymentId,
            hub.Identity.ManageToken,
            BuildPutBody(deploymentId, 1, 0, provider: provider));
        Equal(deploy.Status, 201, "setup deploy status");
        HttpResult register = await hub.JsonPostAsync(
            "/v4/providers/" + provider + "/register",
            hub.Identity.ProviderToken,
            "{}");
        Equal(register.Status, 201, "setup register status");
    }

    private static string RawRequest(
        int port,
        string method,
        string target,
        string headers = "",
        string? body = null,
        string? hostHeader = null,
        bool includeHost = true)
    {
        var sb = new StringBuilder();
        sb.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
        if (includeHost)
            sb.Append("Host: ").Append(hostHeader ?? "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append(headers);
        if (body is not null &&
            !headers.Contains("Content-Length", StringComparison.OrdinalIgnoreCase) &&
            !headers.Contains("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append("Content-Length: ").Append(Encoding.UTF8.GetByteCount(body)).Append("\r\n");
        }
        sb.Append("\r\n");
        if (body is not null) sb.Append(body);
        return sb.ToString();
    }

    private static async Task<RawHttpResponse> RawExchangeAsync(TestHub hub, string request)
    {
        using RawConnection connection = await RawConnection.ConnectAsync(hub.Port);
        await connection.SendAsync(request);
        return await connection.ReadResponseAsync();
    }

    private static void AssertCurrentUserOnlyAcl(string path, bool directory, string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP ACL assertion on non-Windows: " + name);
            return;
        }
        SecurityIdentifier sid = WindowsIdentity.GetCurrent().User!;
        FileSystemSecurity security = directory
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        Check(security.AreAccessRulesProtected, name + " inheritance disabled");
        bool hasCurrentUser = false;
        bool hasOther = false;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
        {
            if (rule.IdentityReference.Equals(sid)) hasCurrentUser = true;
            else hasOther = true;
        }
        Check(hasCurrentUser, name + " current user rule present");
        Check(!hasOther, name + " no other-user rules");
    }

    // ------------------------------------------------------------------ discovery
    private static async Task RunDiscoveryTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: false, enableFakeHook: true, bridgeHookConnected: true);
        try
        {
            Check(File.Exists(hub.HubJsonPath), "hub.json exists");
            Check(File.Exists(hub.BridgeJsonPath), "bridge.json exists");
            Check(File.Exists(hub.Options.LockFile), "hub.lock exists");

            using (JsonDocument hubDoc = JsonDocument.Parse(File.ReadAllBytes(hub.HubJsonPath)))
            {
                JsonElement root = hubDoc.RootElement;
                Equal(root.GetProperty("api").GetInt32(), 2, "hub.json api");
                Equal(root.GetProperty("proto").GetInt32(), 2, "hub.json proto");
                Equal(root.GetProperty("hubInstanceId").GetString(), hub.Identity.HubInstanceId, "hub.json hubInstanceId");
                Check(Hex32.IsMatch(root.GetProperty("hubInstanceId").GetString() ?? ""), "hub.json hubInstanceId hex32");
                Equal(root.GetProperty("url").GetString(), "http://127.0.0.1:" + hub.Port, "hub.json url");
                Equal(root.GetProperty("port").GetInt32(), hub.Port, "hub.json port");
                Equal(root.GetProperty("token").GetString(), hub.Identity.ProviderToken, "hub.json token");
                Equal(root.GetProperty("readToken").GetString(), hub.Identity.ReadToken, "hub.json readToken");
                Equal(root.GetProperty("manageToken").GetString(), hub.Identity.ManageToken, "hub.json manageToken");
                Check(root.GetProperty("token").GetString() is { } token && Hex64.IsMatch(token), "hub.json provider token hex64");
                Check(root.GetProperty("readToken").GetString() is { } read && Hex64.IsMatch(read), "hub.json read token hex64");
                Check(root.GetProperty("manageToken").GetString() is { } manage && Hex64.IsMatch(manage), "hub.json manage token hex64");
                Equal(root.GetProperty("pid").GetInt32(), Environment.ProcessId, "hub.json pid");
                Check(root.GetProperty("startedAt").GetDouble() > 0, "hub.json startedAt");
                Equal(root.GetProperty("leaseTtlSec").GetDouble(), 6.0, "hub.json leaseTtlSec");
                Check(root.GetProperty("schemaVersion").ValueKind == JsonValueKind.Null, "hub.json schemaVersion null when legacy unavailable");
                Check(root.GetProperty("catalogVersion").ValueKind == JsonValueKind.Null, "hub.json catalogVersion null");
                Check(root.GetProperty("catalogHash").ValueKind == JsonValueKind.Null, "hub.json catalogHash null");
                Check(!root.GetProperty("catalogAvailable").GetBoolean(), "hub.json catalogAvailable false");
                Equal(root.GetProperty("runtime").GetString(), HubCommandLine.RuntimeName, "hub.json runtime");
                Equal(root.GetProperty("runtimeVersion").GetString(), HubCommandLine.Version, "hub.json runtimeVersion");
            }

            using (JsonDocument bridgeDoc = JsonDocument.Parse(File.ReadAllBytes(hub.BridgeJsonPath)))
            {
                JsonElement root = bridgeDoc.RootElement;
                Equal(root.GetProperty("proto").GetInt32(), 2, "bridge.json proto");
                Equal(root.GetProperty("api").GetInt32(), 2, "bridge.json api");
                Equal(root.GetProperty("hubInstanceId").GetString(), hub.Identity.HubInstanceId, "bridge.json hubInstanceId");
                Equal(root.GetProperty("host").GetString(), "127.0.0.1", "bridge.json host");
                Equal(root.GetProperty("port").GetInt32(), hub.Bridge!.Port, "bridge.json port");
                Equal(root.GetProperty("bridgeToken").GetString(), hub.Identity.BridgeToken, "bridge.json bridgeToken");
                Check(root.GetProperty("bridgeToken").GetString() is { } token && Hex64.IsMatch(token), "bridge.json token hex64");
                Check(root.GetProperty("schemaVersion").ValueKind == JsonValueKind.Null, "bridge.json schemaVersion null");
            }

            AssertCurrentUserOnlyAcl(hub.TempDir, true, "state dir ACL");
            AssertCurrentUserOnlyAcl(hub.HubJsonPath, false, "hub.json ACL");
            AssertCurrentUserOnlyAcl(hub.BridgeJsonPath, false, "bridge.json ACL");
            AssertCurrentUserOnlyAcl(hub.Options.LockFile, false, "hub.lock ACL");
            Check(Directory.GetFiles(hub.TempDir, "hub.json.tmp.*").Length == 0, "no leftover hub.json temp");
            Check(Directory.GetFiles(hub.TempDir, "bridge.json.tmp.*").Length == 0, "no leftover bridge.json temp");

            byte[] before = File.ReadAllBytes(hub.HubJsonPath);
            bool alreadyRunning = false;
            try
            {
                using DiscoveryPublisher second = DiscoveryPublisher.Acquire(hub.Options, hub.Identity);
            }
            catch (HubAlreadyRunningException)
            {
                alreadyRunning = true;
            }
            Check(alreadyRunning, "second instance lock rejected");
            Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(hub.HubJsonPath)), "second instance does not touch hub.json");

            HttpResult status = await hub.GetAsync("/control/v1/status", hub.Identity.ManageToken);
            Equal(status.Status, 200, "status 200");
            AssertNoSecrets(status, hub, "status no secrets");
            JsonElement s = status.Json!.Value;
            Check(s.GetProperty("ok").GetBoolean(), "status ok");
            Equal(s.GetProperty("name").GetString(), HubCommandLine.RuntimeName, "status name");
            Equal(s.GetProperty("runtime").GetString(), "csharp", "status runtime");
            Equal(s.GetProperty("runtimeVersion").GetString(), HubCommandLine.Version, "status runtimeVersion");
            Equal(s.GetProperty("runtimeApiVersion").GetInt32(), 1, "status runtimeApiVersion");
            Equal(s.GetProperty("hubInstanceId").GetString(), hub.Identity.HubInstanceId, "status hubInstanceId");
            Equal(s.GetProperty("pid").GetInt32(), Environment.ProcessId, "status pid");
            Equal(s.GetProperty("stateDir").GetString(), hub.TempDir, "status stateDir");
            Equal(s.GetProperty("port").GetInt32(), hub.Port, "status port");
            Equal(s.GetProperty("leaseTtlSec").GetDouble(), 6.0, "status leaseTtlSec");
            Check(!s.GetProperty("legacyProviderPublish").GetBoolean(), "status legacyProviderPublish");
            Check(s.GetProperty("bridge").GetProperty("enabled").GetBoolean(), "status bridge enabled");
            Equal(s.GetProperty("bridge").GetProperty("port").GetInt32(), hub.Bridge!.Port, "status bridge port");
            Check(s.GetProperty("bridge").GetProperty("hookConnected").GetBoolean(), "status bridge hookConnected");
            Check(s.GetProperty("hook").GetProperty("enabled").GetBoolean(), "status hook enabled");
            Check(s.GetProperty("hook").GetProperty("injected").GetBoolean(), "status hook injected");
            Equal(s.GetProperty("hook").GetProperty("targetPid").GetInt32(), 4321, "status hook targetPid");
            Check(s.GetProperty("hook").GetProperty("lastError").ValueKind == JsonValueKind.Null, "status hook lastError null");
            Equal(s.GetProperty("deployments").GetProperty("active").GetInt32(), 0, "status deployments.active");
            Equal(s.GetProperty("deployments").GetProperty("retired").GetInt32(), 0, "status deployments.retired");
            Equal(s.GetProperty("deployments").GetProperty("revisionsRetained").GetInt32(), 0, "status deployments.revisionsRetained");
            Equal(s.GetProperty("providers").GetArrayLength(), 0, "status providers empty");
            Check(s.GetProperty("catalog").GetProperty("v4Available").GetBoolean(), "status catalog v4Available");
            Equal(s.GetProperty("catalog").GetProperty("v4Version").GetString(), "2026.12.27.1", "status catalog v4Version");
            Check(Hex64.IsMatch(s.GetProperty("catalog").GetProperty("v4Hash").GetString() ?? ""), "status catalog v4Hash");
            Check(!s.GetProperty("catalog").GetProperty("legacyAvailable").GetBoolean(), "status catalog legacyAvailable");

            string log = ReadTextShared(hub.LogPath);
            Check(log.Contains("\"event\":\"http_listening\"", StringComparison.Ordinal), "log has http_listening");
            Check(log.Contains("\"event\":\"http\"", StringComparison.Ordinal), "log has access line");
            AssertLogHasNoSecrets(log, hub, "discovery hub log");

            await hub.DisposeAsync();
            Check(!File.Exists(hub.HubJsonPath), "graceful stop deletes own hub.json");
            Check(!File.Exists(hub.BridgeJsonPath), "graceful stop deletes own bridge.json");
            Check(File.Exists(hub.Options.LockFile), "graceful stop leaves lock file but releases it");
            using (DiscoveryPublisher reused = DiscoveryPublisher.Acquire(hub.Options, hub.Identity))
            {
                Check(reused.HoldsLock, "lock reusable after graceful stop");
            }
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }

        TestHub noBridgeHub = await TestHub.StartAsync(noBridge: true);
        try
        {
            Check(File.Exists(noBridgeHub.HubJsonPath), "no-bridge hub.json exists");
            Check(!File.Exists(noBridgeHub.BridgeJsonPath), "no-bridge writes no bridge.json");
            HttpResult eventAttempt = await noBridgeHub.SendAsync(
                HttpMethod.Post,
                "/v4/bridge/events?provider=fan.provider",
                body: "{}",
                bridgeToken: noBridgeHub.Identity.BridgeToken);
            AssertError(eventAttempt, 403, "bridge_disabled", "no-bridge bridge events 403");

            HttpResult status = await noBridgeHub.GetAsync("/control/v1/status", noBridgeHub.Identity.ManageToken);
            Equal(status.Status, 200, "no-bridge status 200");
            JsonElement s = status.Json!.Value;
            Check(!s.GetProperty("bridge").GetProperty("enabled").GetBoolean(), "no-bridge status bridge.enabled false");
            Equal(s.GetProperty("bridge").GetProperty("port").GetInt32(), 0, "no-bridge status bridge.port 0");
            Check(!s.GetProperty("bridge").GetProperty("hookConnected").GetBoolean(), "no-bridge status hookConnected false");
            Check(!s.GetProperty("hook").GetProperty("enabled").GetBoolean(), "no-hook status hook.enabled false");
            Check(!s.GetProperty("hook").GetProperty("injected").GetBoolean(), "no-hook status hook.injected false");
            Check(s.GetProperty("hook").GetProperty("targetPid").ValueKind == JsonValueKind.Null, "no-hook status targetPid null");
            Check(s.GetProperty("hook").GetProperty("lastError").ValueKind == JsonValueKind.Null, "no-hook status lastError null");
        }
        finally
        {
            await noBridgeHub.DisposeAsync();
            noBridgeHub.CleanupDirectory();
        }

        // Graceful cleanup must not delete a foreign discovery file.
        string foreignDir = Path.Combine(Path.GetTempPath(), "wcb-hub-foreign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(foreignDir);
        try
        {
            var identity = HubRuntimeIdentity.CreateRandom();
            var options = new HubOptions
            {
                StateDir = foreignDir,
                Port = 0,
                LogFile = Path.Combine(foreignDir, "hub.log"),
                Background = true,
                NoHook = true,
            };
            using (DiscoveryPublisher publisher = DiscoveryPublisher.Acquire(options, identity))
            {
                string legacyHash = new string('a', 64);
                publisher.Publish(45000, 45001, new LegacyCatalogInfo(true, 2, "legacy-v2-test", legacyHash));
                using (JsonDocument hubLegacy = JsonDocument.Parse(File.ReadAllBytes(options.HubFile)))
                {
                    JsonElement root = hubLegacy.RootElement;
                    Equal(root.GetProperty("schemaVersion").GetInt32(), 2, "discovery legacy schemaVersion");
                    Equal(root.GetProperty("catalogVersion").GetString(), "legacy-v2-test", "discovery legacy catalogVersion");
                    Equal(root.GetProperty("catalogHash").GetString(), legacyHash, "discovery legacy catalogHash");
                    Check(root.GetProperty("catalogAvailable").GetBoolean(), "discovery legacy catalogAvailable");
                }
                using (JsonDocument bridgeLegacy = JsonDocument.Parse(File.ReadAllBytes(options.BridgeFile)))
                {
                    JsonElement root = bridgeLegacy.RootElement;
                    Equal(root.GetProperty("schemaVersion").GetInt32(), 2, "bridge legacy schemaVersion");
                    Equal(root.GetProperty("catalogVersion").GetString(), "legacy-v2-test", "bridge legacy catalogVersion");
                    Equal(root.GetProperty("catalogHash").GetString(), legacyHash, "bridge legacy catalogHash");
                }
                File.WriteAllText(options.HubFile, "{\"hubInstanceId\":\"foreign-instance\"}");
            }
            Check(File.Exists(options.HubFile), "foreign hub.json preserved on cleanup");
            Check(!File.Exists(options.BridgeFile), "owned bridge.json removed while foreign hub.json preserved");
        }
        finally
        {
            try { Directory.Delete(foreignDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static void AssertLogHasNoSecrets(string log, TestHub hub, string name)
    {
        Check(!log.Contains(hub.Identity.ProviderToken, StringComparison.Ordinal), name + " no provider token");
        Check(!log.Contains(hub.Identity.ReadToken, StringComparison.Ordinal), name + " no read token");
        Check(!log.Contains(hub.Identity.ManageToken, StringComparison.Ordinal), name + " no manage token");
        Check(!log.Contains(hub.Identity.BridgeToken, StringComparison.Ordinal), name + " no bridge token");
    }

    // ------------------------------------------------------------------ auth matrix
    private static async Task RunAuthMatrixTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: false);
        try
        {
            await DeployAndRegisterAsync(hub);
            string read = hub.Identity.ReadToken;
            string provider = hub.Identity.ProviderToken;
            string manage = hub.Identity.ManageToken;
            string bridge = hub.Identity.BridgeToken;

            AssertError(await hub.GetAsync("/v4/catalog"), 401, "unauthorized", "catalog missing auth");
            AssertError(await hub.GetAsync("/v4/catalog", rawAuthorization: "Bearer deadbeef"), 401, "unauthorized", "catalog wrong token");
            AssertError(await hub.GetAsync("/v4/catalog", rawAuthorization: "bearer " + read), 401, "unauthorized", "catalog lowercase bearer rejected");
            AssertError(await hub.GetAsync("/v4/catalog", rawAuthorization: "Basic " + read), 401, "unauthorized", "catalog wrong scheme");
            AssertError(await hub.GetAsync("/v4/catalog", manage), 403, "token_role_forbidden", "catalog manage forbidden");
            AssertError(await hub.GetAsync("/v4/catalog", bridge), 403, "token_role_forbidden", "catalog bridge forbidden");

            HttpResult r = await hub.GetAsync("/v4/catalog", read);
            Equal(r.Status, 200, "catalog read 200");
            Equal(r.Json!.Value.GetProperty("schemaVersion").GetInt32(), 4, "catalog schema");
            Equal(r.Json!.Value.GetProperty("catalogVersion").GetString(), "2026.12.27.1", "catalog version");
            r = await hub.GetAsync("/v4/catalog", provider);
            Equal(r.Status, 200, "catalog provider token compatible 200");
            AssertError(await hub.GetAsync("/v4/catalog?x=1", read), 400, "bad_request", "catalog unknown query");
            r = await hub.SendAsync(HttpMethod.Post, "/v4/catalog", body: "{}");
            AssertError(r, 405, "method_not_allowed", "catalog non-GET before auth");
            AssertAllow(r, "GET", "catalog 405 Allow");

            AssertError(await hub.GetAsync("/v4/snapshot"), 401, "unauthorized", "snapshot missing auth");
            r = await hub.GetAsync("/v4/snapshot", read);
            Equal(r.Status, 200, "snapshot read 200");
            Check(r.Json!.Value.GetProperty("providers").GetArrayLength() == 1, "snapshot has deployed provider");
            Equal((await hub.GetAsync("/v4/snapshot", provider)).Status, 200, "snapshot provider token 200");
            AssertError(await hub.GetAsync("/v4/snapshot", manage), 403, "token_role_forbidden", "snapshot manage forbidden");
            AssertError(await hub.GetAsync("/v4/snapshot", bridge), 403, "token_role_forbidden", "snapshot bridge forbidden");
            AssertError(await hub.GetAsync("/v4/snapshot?bad=1", read), 400, "bad_request", "snapshot unknown query");
            AssertError(await hub.GetAsync("/v4/snapshot?provider=BAD", read), 422, "invalid_provider_id", "snapshot invalid provider id");
            AssertError(await hub.GetAsync("/v4/snapshot?provider=ghost.provider", read), 404, "unknown_provider", "snapshot undeployed provider");
            AssertError(await hub.GetAsync("/v4/snapshot?provider=fan.provider&provider=fan.provider", read), 400, "bad_request", "snapshot duplicate provider");
            AssertError(await hub.SendAsync(HttpMethod.Post, "/v4/snapshot", body: "{}"), 405, "method_not_allowed", "snapshot non-GET before auth");

            // Provider publish is permanently forbidden, before method/body/provider lookup.
            string beforeSnapshot = (await hub.GetAsync("/v4/snapshot", read)).Text;
            foreach (HttpMethod method in new[] { HttpMethod.Post, HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete })
            {
                HttpResult publish = await hub.SendAsync(
                    method,
                    "/v4/providers/fan.provider/publish",
                    bearer: provider,
                    body: method == HttpMethod.Post ? "{}" : null);
                AssertError(publish, 403, "provider_publish_forbidden", "provider publish " + method.Method);
            }
            AssertError(
                await hub.GetAsync("/v4/providers/fan.provider/publish/", provider),
                403, "provider_publish_forbidden", "provider publish trailing slash");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/v4/providers/not-registered/publish", bearer: provider, body: "not json"),
                403, "provider_publish_forbidden", "provider publish unknown provider/invalid body");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/publish", read), 403, "token_role_forbidden", "publish read token");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/publish", manage), 403, "token_role_forbidden", "publish manage token");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/publish"), 401, "unauthorized", "publish missing auth");
            Equal((await hub.GetAsync("/v4/snapshot", read)).Text, beforeSnapshot, "publish does not alter snapshot");

            // Register/online/patch/events role boundaries.
            foreach (string other in new[] { "other.provider", "third.provider" })
            {
                AssertError(await hub.JsonPostAsync("/v4/providers/" + other + "/register", read, "{}"), 403, "token_role_forbidden", "register read token " + other);
                AssertError(await hub.JsonPostAsync("/v4/providers/" + other + "/register", manage, "{}"), 403, "token_role_forbidden", "register manage token " + other);
                AssertError(await hub.JsonPostAsync("/v4/providers/" + other + "/register", bridge, "{}"), 403, "token_role_forbidden", "register bridge token " + other);
                AssertError(await hub.JsonPostAsync("/v4/providers/" + other + "/register", null, "{}"), 401, "unauthorized", "register missing auth " + other);
                AssertError(await hub.JsonPostAsync("/v4/providers/" + other + "/register", "deadbeef", "{}"), 401, "unauthorized", "register wrong token " + other);
            }
            r = await hub.JsonPostAsync("/v4/providers/other.provider/register", provider, "{}");
            Equal(r.Status, 201, "register other provider 201");
            AssertNoSecrets(r, hub, "register response");
            AssertError(await hub.JsonPostAsync("/v4/providers/other.provider/register", provider, "{\"title\":\"X\"}"), 422, "provider_metadata_forbidden", "register metadata forbidden");
            r = await hub.GetAsync("/v4/providers/other.provider/register", provider);
            AssertError(r, 405, "method_not_allowed", "register GET 405");
            AssertAllow(r, "POST", "register 405 Allow");
            AssertError(await hub.JsonPostAsync("/v4/providers/BAD/register", provider, "{}"), 422, "invalid_provider_id", "register invalid provider id");
            AssertError(await hub.JsonPostAsync("/v4/providers/third.provider/online", read, "{\"online\":true}"), 403, "token_role_forbidden", "online read token");
            AssertError(await hub.JsonPostAsync("/v4/providers/third.provider/online", manage, "{\"online\":true}"), 403, "token_role_forbidden", "online manage token");
            AssertError(await hub.JsonPostAsync("/v4/providers/third.provider/online", provider, "{\"online\":true}"), 404, "unknown_provider", "online unknown provider");

            const string patchBody = "{\"id\":\"toggle\",\"slot\":\"action\",\"kind\":\"v4.button\",\"stateRev\":1,\"props\":{\"label\":\"Power\",\"glyph\":\"\\ue713\",\"enabled\":true}}";
            AssertError(await hub.JsonPostAsync("/v4/providers/fan.provider/patch/power", read, patchBody), 403, "token_role_forbidden", "patch read token forbidden");
            AssertError(await hub.JsonPostAsync("/v4/providers/fan.provider/patch/power", manage, patchBody), 403, "token_role_forbidden", "patch manage token forbidden");
            AssertError(await hub.JsonPostAsync("/v4/providers/fan.provider/patch/power", null, patchBody), 401, "unauthorized", "patch missing auth");
            r = await hub.SendAsync(HttpMethod.Get, "/v4/providers/fan.provider/patch/power", bearer: provider);
            AssertError(r, 405, "method_not_allowed", "patch GET 405");
            AssertAllow(r, "POST", "patch GET Allow");
            r = await hub.JsonPostAsync("/v4/providers/fan.provider/patch/power", provider, patchBody);
            Equal(r.Status, 200, "patch valid provider 200");
            Check(r.Json!.Value.GetProperty("ok").GetBoolean(), "patch ok");
            Check(r.Json!.Value.GetProperty("applied").GetBoolean(), "patch applied");
            Equal(r.Json!.Value.GetProperty("result").GetString(), "accepted", "patch result accepted");
            r = await hub.GetAsync("/v4/snapshot", read);
            JsonElement patchedItem = r.Json!.Value.GetProperty("providers")[0].GetProperty("groups")[0].GetProperty("items")[0];
            Equal(patchedItem.GetProperty("stateRev").GetInt64(), 1, "patch snapshot stateRev");
            Check(patchedItem.GetProperty("props").GetProperty("enabled").GetBoolean(), "patch snapshot enabled true");

            r = await hub.GetAsync("/v4/providers/fan.provider/events", provider);
            Equal(r.Status, 200, "provider events poll 200");
            Check(r.Json!.Value.TryGetProperty("events", out JsonElement events) && events.ValueKind == JsonValueKind.Array, "provider events array");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/events", read), 403, "token_role_forbidden", "events read token");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/events", manage), 403, "token_role_forbidden", "events manage token");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/events", bridge), 403, "token_role_forbidden", "events bridge token");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/events"), 401, "unauthorized", "events missing auth");
            r = await hub.JsonPostAsync("/v4/providers/fan.provider/events", provider, "{}");
            AssertError(r, 403, "provider_event_ingress_forbidden", "provider POST events forbidden");
            AssertError(await hub.JsonPostAsync("/v4/providers/fan.provider/events", read, "{}"), 403, "token_role_forbidden", "read POST events forbidden");
            AssertError(await hub.JsonPostAsync("/v4/providers/fan.provider/events", null, "{}"), 401, "unauthorized", "missing POST events unauthorized");
            r = await hub.SendAsync(HttpMethod.Put, "/v4/providers/fan.provider/events", bearer: provider, body: "{}");
            AssertError(r, 405, "method_not_allowed", "provider events PUT 405");
            AssertAllow(r, "GET, POST", "provider events 405 Allow");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/events?after=abc", provider), 422, "invalid_after", "events invalid after");
            AssertError(await hub.GetAsync("/v4/providers/fan.provider/events?foo=1", provider), 400, "bad_request", "events unknown query");
            AssertError(
                await hub.GetAsync(
                    "/v4/providers/fan.provider/events",
                    provider,
                    extraHeaders: new Dictionary<string, string> { ["X-WCB-Epoch"] = "-1" }),
                422, "invalid_epoch", "events invalid epoch format");
            r = await hub.GetAsync(
                "/v4/providers/fan.provider/events",
                provider,
                extraHeaders: new Dictionary<string, string> { ["X-WCB-Epoch"] = "0" });
            AssertError(r, 409, "superseded", "events stale epoch superseded");
            Check(r.Error!.Value.GetProperty("leaseEpoch").GetInt64() == 1, "superseded leaseEpoch 1");

            // Hook bridge ingress: bridge token only.
            const string click = "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"power\",\"itemId\":\"toggle\",\"opId\":\"op-1\"}";
            AssertError(await hub.JsonPostAsync("/v4/bridge/events?provider=fan.provider", null, click), 401, "unauthorized", "bridge missing auth");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/v4/bridge/events?provider=fan.provider", body: click, bridgeToken: new string('0', 64)),
                401, "unauthorized", "bridge wrong token");
            AssertError(await hub.JsonPostAsync("/v4/bridge/events?provider=fan.provider", read, click), 403, "token_role_forbidden", "bridge read bearer rejected");
            AssertError(await hub.JsonPostAsync("/v4/bridge/events?provider=fan.provider", manage, click), 403, "token_role_forbidden", "bridge manage bearer rejected");
            AssertError(await hub.JsonPostAsync("/v4/bridge/events?provider=fan.provider", provider, click), 403, "provider_event_ingress_forbidden", "bridge provider bearer rejected");
            AssertError(await hub.JsonPostAsync("/v4/bridge/events?provider=fan.provider", bridge, click), 403, "token_role_forbidden", "bridge bearer instead of header rejected");
            r = await hub.SendAsync(HttpMethod.Post, "/v4/bridge/events?provider=fan.provider", body: click, bridgeToken: bridge);
            Equal(r.Status, 200, "bridge valid click accepted 200");
            Check(r.Json!.Value.GetProperty("ok").GetBoolean(), "bridge click ok");
            Check(r.Json!.Value.GetProperty("accepted").GetBoolean(), "bridge click accepted");
            Equal(r.Json!.Value.GetProperty("provider").GetString(), "fan.provider", "bridge click provider");
            Equal(r.Json!.Value.GetProperty("type").GetString(), "click", "bridge click type");
            Equal(r.Json!.Value.GetProperty("opId").GetString(), "op-1", "bridge click opId");
            AssertError(await hub.SendAsync(HttpMethod.Post, "/v4/bridge/events?provider=fan.provider", body: click, bridgeToken: bridge), 409, "replay", "bridge replay 409");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/v4/bridge/events?provider=fan.provider", body: "not json", bridgeToken: bridge),
                422, "invalid_json", "bridge invalid json");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/v4/bridge/events?provider=BAD", body: click, bridgeToken: bridge),
                422, "invalid_provider_id", "bridge invalid provider id");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/v4/bridge/events", body: click, bridgeToken: bridge),
                400, "bad_request", "bridge missing provider query");
            r = await hub.SendAsync(HttpMethod.Get, "/v4/bridge/events?provider=fan.provider");
            AssertError(r, 405, "method_not_allowed", "bridge non-POST before auth");
            AssertAllow(r, "POST", "bridge 405 Allow");

            // Management API auth: manage token only.
            AssertError(await hub.GetAsync("/control/v1/status"), 401, "unauthorized", "status missing auth");
            AssertError(await hub.GetAsync("/control/v1/status", read), 403, "token_role_forbidden", "status read token");
            AssertError(await hub.GetAsync("/control/v1/status", provider), 403, "token_role_forbidden", "status provider token");
            AssertError(await hub.GetAsync("/control/v1/status", bridge), 403, "token_role_forbidden", "status bridge token");
            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/status", bearer: manage, body: "{}");
            AssertError(r, 405, "method_not_allowed", "status POST 405");
            AssertAllow(r, "GET", "status 405 Allow");
            AssertError(await hub.GetAsync("/control/v1/deployments", read), 403, "token_role_forbidden", "deployments list read token");
            AssertError(await hub.GetAsync("/control/v1/deployments", provider), 403, "token_role_forbidden", "deployments list provider token");
            AssertError(await hub.GetAsync("/control/v1/nope"), 404, "not_found", "unknown control route 404 before auth");
            AssertError(await hub.GetAsync("/v4/nope"), 404, "not_found", "unknown v4 route 404 before auth");
            AssertError(await hub.GetAsync("/v4/providers/other.provider/nope"), 404, "not_found", "unknown provider route 404");
            AssertError(await hub.GetAsync("/nope"), 404, "not_found", "unknown root route 404");

            // Legacy v2 read/bridge/auth and default-off provider gate.
            r = await hub.GetAsync("/v2/health");
            Equal(r.Status, 200, "v2 health 200 no auth");
            Check(r.Json!.Value.GetProperty("ok").GetBoolean(), "v2 health ok");
            Equal(r.Json!.Value.GetProperty("api").GetInt32(), 2, "v2 health api");
            Check(!r.Json!.Value.GetProperty("catalogAvailable").GetBoolean(), "v2 health catalog unavailable");
            AssertError(await hub.GetAsync("/v2/catalog"), 401, "unauthorized", "v2 catalog missing auth");
            AssertError(await hub.GetAsync("/v2/catalog", read), 503, "catalog_unavailable", "v2 catalog unavailable");
            AssertError(await hub.GetAsync("/v2/catalog", provider), 503, "catalog_unavailable", "v2 catalog provider unavailable");
            AssertError(await hub.GetAsync("/v2/catalog", manage), 403, "token_role_forbidden", "v2 catalog manage forbidden");
            AssertError(await hub.GetAsync("/v2/catalog", bridge), 403, "token_role_forbidden", "v2 catalog bridge forbidden");
            r = await hub.SendAsync(HttpMethod.Post, "/v2/catalog", body: "{}");
            AssertError(r, 405, "catalog_read_only", "v2 catalog non-GET before auth");
            AssertAllow(r, "GET", "v2 catalog 405 Allow");
            r = await hub.GetAsync("/v2/app/snapshot", read);
            Equal(r.Status, 200, "v2 app snapshot read 200");
            Equal(r.Json!.Value.GetProperty("schemaVersion").GetInt32(), 1, "v2 app snapshot schema");
            AssertError(await hub.GetAsync("/v2/app/snapshot", provider), 403, "token_role_forbidden", "v2 app snapshot provider forbidden");
            AssertError(await hub.GetAsync("/v2/app/snapshot", manage), 403, "token_role_forbidden", "v2 app snapshot manage forbidden");
            AssertError(await hub.GetAsync("/v2/app/snapshot", bridge), 403, "token_role_forbidden", "v2 app snapshot bridge forbidden");
            AssertError(await hub.GetAsync("/v2/app/snapshot"), 401, "unauthorized", "v2 app snapshot missing auth");
            r = await hub.SendAsync(HttpMethod.Post, "/v2/app/snapshot", bearer: read, body: "{}");
            AssertError(r, 405, "method_not_allowed", "v2 app snapshot POST 405");
            AssertAllow(r, "GET", "v2 app snapshot 405 Allow");
            r = await hub.SendAsync(HttpMethod.Post, "/v2/app/snapshot", body: "{}");
            AssertError(r, 405, "method_not_allowed", "v2 app snapshot POST before auth 405");
            AssertAllow(r, "GET", "v2 app snapshot POST before auth Allow");
            r = await hub.SendAsync(HttpMethod.Put, "/v2/app/snapshot", bearer: provider, body: "{}");
            AssertError(r, 405, "method_not_allowed", "v2 app snapshot PUT before auth 405");
            r = await hub.GetAsync("/v2/snapshot", provider);
            Equal(r.Status, 200, "v2 debug snapshot provider 200");
            AssertError(await hub.GetAsync("/v2/snapshot", read), 403, "token_role_forbidden", "v2 snapshot read forbidden");
            AssertError(await hub.GetAsync("/v2/snapshot", manage), 403, "token_role_forbidden", "v2 snapshot manage forbidden");
            AssertError(await hub.GetAsync("/v2/snapshot"), 401, "unauthorized", "v2 snapshot missing auth");
            r = await hub.SendAsync(HttpMethod.Post, "/v2/snapshot", bearer: provider, body: "{}");
            AssertError(r, 405, "method_not_allowed", "v2 snapshot POST 405");

            foreach (string action in new[] { "publish", "state", "heartbeat", "events", "retire" })
            {
                HttpMethod method = action == "events" ? HttpMethod.Get : HttpMethod.Post;
                HttpResult gate = await hub.SendAsync(
                    method, "/v2/providers/fan.provider/" + action, bearer: provider,
                    body: method == HttpMethod.Post ? "{}" : null);
                AssertError(gate, 403, "legacy_provider_publish_forbidden", "legacy default gate " + action);
            }
            AssertError(await hub.GetAsync("/v2/providers/fan.provider/retire", provider), 403, "legacy_provider_publish_forbidden", "legacy gate any method GET retire");
            AssertError(await hub.JsonPutAsync("/v2/providers/fan.provider/publish", provider, "{}"), 403, "legacy_provider_publish_forbidden", "legacy gate any method PUT publish");
            AssertError(await hub.JsonPostAsync("/v2/providers/fan.provider/publish", read, "{}"), 403, "token_role_forbidden", "legacy read token forbidden");
            AssertError(await hub.JsonPostAsync("/v2/providers/fan.provider/publish", manage, "{}"), 403, "token_role_forbidden", "legacy manage token forbidden");
            AssertError(await hub.JsonPostAsync("/v2/providers/fan.provider/publish", null, "{}"), 401, "unauthorized", "legacy missing auth");

            // No response leaks role tokens, including errors/status.
            AssertNoSecrets(r, hub, "last auth response");
            AssertLogHasNoSecrets(ReadTextShared(hub.LogPath), hub, "auth matrix log");
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }
    }

    // ------------------------------------------------------------------ control lifecycle
    private static async Task RunControlLifecycleTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: true);
        try
        {
            string manage = hub.Identity.ManageToken;
            string read = hub.Identity.ReadToken;
            string provider = hub.Identity.ProviderToken;

            HttpResult r = await hub.GetAsync("/control/v1/deployments", manage);
            Equal(r.Status, 200, "list empty 200");
            Equal(r.Json!.Value.GetProperty("deployments").GetArrayLength(), 0, "list empty array");
            AssertError(await hub.GetAsync("/control/v1/deployments/fan-controls", manage), 404, "unknown_deployment", "get unknown deployment");

            AssertError(
                await hub.JsonPutAsync("/control/v1/deployments/fan-controls", read, BuildPutBody("fan-controls", 1, 0)),
                403, "token_role_forbidden", "PUT deploy read token forbidden");
            AssertError(
                await hub.JsonPutAsync("/control/v1/deployments/fan-controls", provider, BuildPutBody("fan-controls", 1, 0)),
                403, "token_role_forbidden", "PUT deploy provider token forbidden");

            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, BuildPutBody("fan-controls", 1, 0));
            Equal(r.Status, 201, "first deploy 201");
            AssertNoSecrets(r, hub, "deploy response");
            JsonElement deployment = r.Json!.Value.GetProperty("deployment");
            Equal(r.Json!.Value.GetProperty("ok").GetBoolean(), true, "deploy ok");
            Equal(deployment.GetProperty("deploymentId").GetString(), "fan-controls", "deploy record id");
            Equal(deployment.GetProperty("revision").GetInt64(), 1, "deploy record revision");
            Equal(deployment.GetProperty("status").GetString(), "active", "deploy record status");
            Equal(deployment.GetProperty("approvedAt").GetString(), "2026-12-28T12:00:00Z", "deploy approvedAt");
            Equal(deployment.GetProperty("approvedBy").GetString(), "local-operator", "deploy approvedBy");
            Check(Hex64.IsMatch(deployment.GetProperty("digest").GetString() ?? ""), "deploy digest hex64");
            Check(deployment.GetProperty("activatedAt").GetDouble() > 0, "deploy activatedAt");
            Check(!deployment.TryGetProperty("rollbackOf", out _), "deploy record no rollbackOf");
            JsonElement blueprint = deployment.GetProperty("blueprint");
            Equal(blueprint.GetProperty("provider").GetProperty("id").GetString(), "fan.provider", "deploy blueprint provider id");
            Equal(blueprint.GetProperty("provider").GetProperty("title").GetString(), "Fan Controls", "deploy blueprint provider title");
            Equal(blueprint.GetProperty("provider").GetProperty("order").GetInt32(), 100, "deploy blueprint provider order");
            JsonElement group = blueprint.GetProperty("groups")[0];
            Equal(group.GetProperty("id").GetString(), "power", "deploy group id");
            Equal(group.GetProperty("template").GetString(), "v4.action_tile", "deploy group template");
            JsonElement item = group.GetProperty("items")[0];
            Equal(item.GetProperty("id").GetString(), "toggle", "deploy item id");
            Equal(item.GetProperty("kind").GetString(), "v4.button", "deploy item kind");
            Equal(item.GetProperty("props").GetProperty("label").GetString(), "Power", "deploy item label");
            Check(!item.GetProperty("props").TryGetProperty("visible", out _), "deploy item omits absent nullable props");

            r = await hub.GetAsync("/v4/snapshot", read);
            Equal(r.Status, 200, "snapshot after deploy 200");
            JsonElement providerSnap = r.Json!.Value.GetProperty("providers")[0];
            Equal(providerSnap.GetProperty("id").GetString(), "fan.provider", "snapshot deployment provider");
            Check(!providerSnap.GetProperty("online").GetBoolean(), "snapshot provider offline before register");
            Equal(providerSnap.GetProperty("title").GetString(), "Fan Controls", "snapshot title from deployment");

            r = await hub.GetAsync("/control/v1/status", manage);
            Equal(r.Status, 200, "status before register 200");
            JsonElement unregistered = r.Json!.Value.GetProperty("providers")[0];
            Equal(unregistered.GetProperty("id").GetString(), "fan.provider", "status unregistered provider id");
            Check(!unregistered.GetProperty("registered").GetBoolean(), "status unregistered registered=false");
            Check(!unregistered.GetProperty("online").GetBoolean(), "status unregistered online=false");
            Check(unregistered.GetProperty("leaseEpoch").ValueKind == JsonValueKind.Null, "status unregistered leaseEpoch null");
            Check(unregistered.GetProperty("leaseExpiresAt").ValueKind == JsonValueKind.Null, "status unregistered leaseExpiresAt null");

            r = await hub.JsonPostAsync("/v4/providers/fan.provider/register", provider, "{}");
            Equal(r.Status, 201, "control lifecycle register provider 201");
            r = await hub.GetAsync("/v4/snapshot", read);
            Check(r.Json!.Value.GetProperty("providers")[0].GetProperty("online").GetBoolean(), "snapshot provider online after register");

            r = await hub.GetAsync("/control/v1/deployments", manage);
            Equal(r.Json!.Value.GetProperty("deployments").GetArrayLength(), 1, "list active one");
            r = await hub.GetAsync("/control/v1/deployments/fan-controls", manage);
            Equal(r.Status, 200, "get current deployment 200");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("revision").GetInt64(), 1, "get current revision 1");
            r = await hub.GetAsync("/control/v1/deployments/fan-controls?revision=1", manage);
            Equal(r.Status, 200, "get revision1 200");
            AssertError(await hub.GetAsync("/control/v1/deployments/fan-controls?revision=2", manage), 404, "unknown_revision", "get missing revision");
            AssertError(await hub.GetAsync("/control/v1/deployments/fan-controls?foo=1", manage), 400, "bad_request", "get unknown query");
            AssertError(await hub.GetAsync("/control/v1/deployments/fan-controls?revision=abc", manage), 422, "invalid_revision", "get nonnumeric revision");
            AssertError(await hub.GetAsync("/control/v1/deployments/fan-controls?revision=0", manage), 422, "invalid_revision", "get zero revision");
            AssertError(await hub.GetAsync("/control/v1/deployments/fan-controls?revision=1&revision=1", manage), 422, "invalid_revision", "get duplicate revision");
            AssertError(await hub.GetAsync("/control/v1/deployments/-bad", manage), 422, "invalid_id", "get invalid deployment id");

            // Upgrade with changed provider metadata and static label.
            r = await hub.JsonPutAsync(
                "/control/v1/deployments/fan-controls", manage,
                BuildPutBody("fan-controls", 2, 1, order: 50, providerTitle: "Fan Controls v2", label: "Power 2"));
            Equal(r.Status, 200, "upgrade deploy 200");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("revision").GetInt64(), 2, "upgrade revision 2");
            r = await hub.GetAsync("/v4/snapshot", read);
            providerSnap = r.Json!.Value.GetProperty("providers")[0];
            Equal(providerSnap.GetProperty("title").GetString(), "Fan Controls v2", "snapshot title upgraded");
            Equal(providerSnap.GetProperty("order").GetInt32(), 50, "snapshot order upgraded");
            Equal(providerSnap.GetProperty("groups")[0].GetProperty("items")[0].GetProperty("props").GetProperty("label").GetString(), "Power 2", "snapshot label upgraded");
            r = await hub.GetAsync("/control/v1/deployments/fan-controls?revision=1", manage);
            Equal(r.Status, 200, "get old revision after upgrade");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("revision").GetInt64(), 1, "old revision number");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("blueprint").GetProperty("provider").GetProperty("title").GetString(), "Fan Controls", "old revision immutable title");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("status").GetString(), "active", "old revision reflects active slot");

            // CAS failures leave state untouched.
            string seqBefore = (await hub.GetAsync("/v4/snapshot", read)).Text;
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, BuildPutBody("fan-controls", 2, 1));
            AssertError(r, 409, "revision_conflict", "duplicate upgrade CAS 409");
            Equal(r.Error!.Value.GetProperty("currentRevision").GetInt32(), 2, "CAS conflict currentRevision 2");
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, BuildPutBody("fan-controls", 3, 1));
            AssertError(r, 422, "invalid_revision", "non-consecutive revision rejected");
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, BuildPutBody("fan-controls", 1, 0));
            AssertError(r, 409, "revision_conflict", "old revision replay CAS 409");
            Equal(r.Error!.Value.GetProperty("currentRevision").GetInt32(), 2, "replay currentRevision 2");
            r = await hub.JsonPutAsync("/control/v1/deployments/ghost", manage, BuildPutBody("ghost", 2, 1));
            AssertError(r, 409, "revision_conflict", "new slot base1 conflict");
            Equal(r.Error!.Value.GetProperty("currentRevision").GetInt32(), 0, "new slot conflict currentRevision 0");
            AssertError(
                await hub.JsonPutAsync("/control/v1/deployments/other", manage, BuildPutBody("other", 1, 0, provider: "fan.provider")),
                409, "provider_deployment_conflict", "second active deployment provider conflict");
            Equal((await hub.GetAsync("/v4/snapshot", read)).Text, seqBefore, "failed CAS/conflict leaves snapshot unchanged");

            // Closed-set / strict JSON / validator failures.
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, BuildPutBody("wrong-id", 3, 2));
            AssertError(r, 422, "deployment_id_mismatch", "deployment id mismatch", "$.deploymentId");
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, "{\"deploymentId\":\"fan-controls\",\"revision\":3,\"baseRevision\":2,\"approvedAt\":\"2026-12-28T12:00:00Z\",\"blueprint\":{},\"unknown\":1}");
            AssertError(r, 422, "unknown_field", "deploy unknown field");
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage,
                BuildPutBody("fan-controls", 3, 2, approvedAt: "2026-12-28T12:00:00+08:00"));
            AssertError(r, 422, "invalid_timestamp", "deploy non-UTC timestamp", "$.approvedAt");
            AssertError(
                await hub.JsonPutAsync("/control/v1/deployments/-bad", manage, BuildPutBody("-bad", 1, 0)),
                422, "invalid_id", "PUT invalid deployment id");
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage,
                "{\"deploymentId\":\"fan-controls\",\"revision\":3,\"baseRevision\":2,\"approvedAt\":\"2026-12-28T12:00:00Z\",\"blueprint\":{\"provider\":{\"id\":\"fan.provider\",\"title\":\"T\",\"order\":1},\"groups\":[]}}");
            AssertError(r, 422, "too_many_groups", "deploy empty groups", "$.blueprint.groups");

            // Rollback rev2 -> rev1 creates rev3 active.
            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/rollback", bearer: read, body: BuildRollbackBody(2, 1));
            AssertError(r, 403, "token_role_forbidden", "rollback read forbidden");
            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/rollback", bearer: manage, body: BuildRollbackBody(2, 1));
            Equal(r.Status, 200, "rollback 200");
            JsonElement rolled = r.Json!.Value.GetProperty("deployment");
            Equal(rolled.GetProperty("revision").GetInt64(), 3, "rollback revision 3");
            Equal(rolled.GetProperty("status").GetString(), "active", "rollback active");
            Equal(rolled.GetProperty("rollbackOf").GetInt64(), 1, "rollbackOf 1");
            Equal(rolled.GetProperty("blueprint").GetProperty("provider").GetProperty("title").GetString(), "Fan Controls", "rollback blueprint title");
            Equal(rolled.GetProperty("blueprint").GetProperty("provider").GetProperty("order").GetInt32(), 100, "rollback blueprint order");
            Equal(rolled.GetProperty("blueprint").GetProperty("groups")[0].GetProperty("items")[0].GetProperty("props").GetProperty("label").GetString(), "Power", "rollback blueprint label");
            r = await hub.GetAsync("/v4/snapshot", read);
            providerSnap = r.Json!.Value.GetProperty("providers")[0];
            Equal(providerSnap.GetProperty("title").GetString(), "Fan Controls", "snapshot rollback title");
            Equal(providerSnap.GetProperty("order").GetInt32(), 100, "snapshot rollback order");
            r = await hub.GetAsync("/control/v1/deployments/fan-controls?revision=2", manage);
            Equal(r.Status, 200, "get rev2 after rollback");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("status").GetString(), "active", "history reflects active slot");

            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/rollback", bearer: manage, body: BuildRollbackBody(2, 1));
            AssertError(r, 409, "revision_conflict", "stale rollback 409");
            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/rollback", bearer: manage, body: BuildRollbackBody(3, 99));
            AssertError(r, 404, "unknown_revision", "rollback unknown revision");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/rollback", bearer: manage, body: BuildRollbackBody(3, 3)),
                422, "invalid_revision", "rollback same revision invalid");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/unknown/rollback", bearer: manage, body: BuildRollbackBody(3, 1)),
                404, "unknown_deployment", "rollback unknown deployment");

            // Retire rev3; historical revisions report retired, slot remains and cannot be mutated.
            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/retire", bearer: manage, body: BuildRetireBody(2));
            AssertError(r, 409, "revision_conflict", "retire stale base");
            Equal(r.Error!.Value.GetProperty("currentRevision").GetInt32(), 3, "retire conflict currentRevision 3");
            r = await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/retire", bearer: manage, body: BuildRetireBody(3));
            Equal(r.Status, 200, "retire 200");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("status").GetString(), "retired", "retire status retired");
            r = await hub.GetAsync("/v4/snapshot", read);
            Equal(r.Status, 200, "snapshot after retire 200");
            Equal(r.Json!.Value.GetProperty("providers").GetArrayLength(), 0, "snapshot empty after retire");
            r = await hub.GetAsync("/control/v1/deployments", manage);
            Equal(r.Json!.Value.GetProperty("deployments").GetArrayLength(), 0, "active list empty after retire");
            r = await hub.GetAsync("/control/v1/deployments/fan-controls", manage);
            Equal(r.Status, 200, "get retired current 200");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("status").GetString(), "retired", "get retired status");
            r = await hub.GetAsync("/control/v1/deployments/fan-controls?revision=1", manage);
            Equal(r.Status, 200, "get retired history 200");
            Equal(r.Json!.Value.GetProperty("deployment").GetProperty("status").GetString(), "retired", "retired history reflects retired slot");
            AssertError(
                await hub.JsonPutAsync("/control/v1/deployments/fan-controls", manage, BuildPutBody("fan-controls", 4, 3)),
                409, "deployment_retired", "PUT retired forbidden");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/rollback", bearer: manage, body: BuildRollbackBody(3, 1)),
                409, "deployment_retired", "rollback retired forbidden");
            AssertError(
                await hub.SendAsync(HttpMethod.Post, "/control/v1/deployments/fan-controls/retire", bearer: manage, body: BuildRetireBody(3)),
                409, "deployment_retired", "retire retired forbidden");

            // Provider binding was released by retire, so the same provider can be redeployed under a new id.
            r = await hub.JsonPutAsync("/control/v1/deployments/fan-controls-2", manage, BuildPutBody("fan-controls-2", 1, 0));
            Equal(r.Status, 201, "redeploy released provider 201");
            r = await hub.GetAsync("/v4/snapshot", read);
            Equal(r.Json!.Value.GetProperty("providers").GetArrayLength(), 1, "snapshot provider after redeploy");
            Check(r.Json!.Value.GetProperty("providers")[0].GetProperty("online").GetBoolean(), "redeployed provider online");

            r = await hub.GetAsync("/control/v1/status", manage);
            Equal(r.Status, 200, "status after lifecycle 200");
            JsonElement counts = r.Json!.Value.GetProperty("deployments");
            Equal(counts.GetProperty("active").GetInt32(), 1, "status active count");
            Equal(counts.GetProperty("retired").GetInt32(), 1, "status retired count");
            Equal(counts.GetProperty("revisionsRetained").GetInt32(), 4, "status revisions retained");
            JsonElement providers = r.Json!.Value.GetProperty("providers");
            Equal(providers.GetArrayLength(), 1, "status providers includes registered/deployed");
            Equal(providers[0].GetProperty("id").GetString(), "fan.provider", "status provider id");
            Check(providers[0].GetProperty("online").GetBoolean(), "status provider online");
            Check(providers[0].GetProperty("registered").GetBoolean(), "status provider registered");
            Equal(providers[0].GetProperty("leaseEpoch").GetInt64(), 1, "status provider leaseEpoch");
            Check(providers[0].GetProperty("leaseExpiresAt").ValueKind == JsonValueKind.Number, "status provider leaseExpiresAt");
            AssertNoSecrets(r, hub, "status lifecycle no secrets");
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }
    }

    // ------------------------------------------------------------------ HTTP protocol/body
    private static async Task RunProtocolAndBodyTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: true);
        try
        {
            await DeployAndRegisterAsync(hub);
            string manage = hub.Identity.ManageToken;
            string provider = hub.Identity.ProviderToken;
            string read = hub.Identity.ReadToken;
            int port = hub.Port;

            RawHttpResponse raw = await RawExchangeAsync(hub,
                RawRequest(port, "GET", "/v2/health", "", hostHeader: "evil.example:" + port));
            AssertRawError(raw, 403, "invalid_host", "bad Host rejected");
            raw = await RawExchangeAsync(hub, RawRequest(port, "GET", "/v2/health", "", includeHost: false));
            AssertRawError(raw, 403, "invalid_host", "missing Host rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "GET", "/v2/health", "", hostHeader: "127.0.0.1:" + (port + 1)));
            AssertRawError(raw, 403, "invalid_host", "wrong Host port rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "GET", "/v2/health", "Origin: http://evil.example\r\n"));
            AssertRawError(raw, 403, "origin_forbidden", "Origin header rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "GET", "http://127.0.0.1:" + port + "/v2/health", ""));
            AssertRawError(raw, 400, "bad_request", "absolute-form proxy target rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "GET", "/v2/health", "Proxy-Connection: keep-alive\r\n"));
            AssertRawError(raw, 400, "bad_request", "proxy header rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "GET", "/v2/health", "X-Forwarded-For: 127.0.0.1\r\n"));
            AssertRawError(raw, 400, "bad_request", "x-forwarded header rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "POST", "/v2/health", "Transfer-Encoding: chunked\r\n", body: "0\r\n\r\n"));
            AssertRawError(raw, 400, "bad_request", "Transfer-Encoding rejected");
            raw = await RawExchangeAsync(hub,
                RawRequest(port, "CONNECT", "127.0.0.1:443", ""));
            AssertRawError(raw, 400, "bad_request", "CONNECT rejected");
            raw = await RawExchangeAsync(hub, "GARBAGE\r\n\r\n");
            AssertRawError(raw, 400, "bad_request", "malformed request line rejected");
            raw = await RawExchangeAsync(hub, "GET /v2/health HTTP/2.0\r\nHost: 127.0.0.1:" + port + "\r\n\r\n");
            AssertRawError(raw, 400, "bad_request", "HTTP/2.0 rejected");

            HttpResult r = await hub.SendAsync(HttpMethod.Get, "/v4/catalog", bearer: read, origin: "http://evil.example");
            AssertError(r, 403, "origin_forbidden", "Origin via HttpClient rejected");
            Check(!r.Headers.Keys.Any(k => k.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)), "no CORS headers");
            r = await hub.SendAsync(HttpMethod.Options, "/v4/catalog", bearer: read, origin: "http://evil.example");
            AssertError(r, 403, "origin_forbidden", "OPTIONS with Origin rejected");
            r = await hub.SendAsync(HttpMethod.Options, "/v4/catalog", bearer: read);
            AssertError(r, 405, "method_not_allowed", "OPTIONS without Origin 405");

            // Content-Length and Content-Type gates.
            const string putPath = "/control/v1/deployments/fan-controls";
            string validBody = BuildPutBody("fan-controls", 2, 1);
            string authHeaders = "Authorization: Bearer " + manage + "\r\nContent-Type: application/json\r\n";
            raw = await RawExchangeAsync(hub, RawRequest(port, "PUT", putPath, authHeaders));
            AssertRawError(raw, 411, "length_required", "missing Content-Length 411");
            raw = await RawExchangeAsync(hub, RawRequest(port, "PUT", putPath, authHeaders + "Content-Length: -1\r\n"));
            AssertRawError(raw, 400, "bad_request", "negative Content-Length 400");
            raw = await RawExchangeAsync(hub, RawRequest(port, "PUT", putPath, authHeaders + "Content-Length: abc\r\n"));
            AssertRawError(raw, 400, "bad_request", "non-numeric Content-Length 400");
            raw = await RawExchangeAsync(hub, RawRequest(port, "PUT", putPath, authHeaders + "Content-Length: " + (RuntimeHttpHost.MaxBodyBytes + 1) + "\r\n"));
            AssertRawError(raw, 413, "payload_too_large", "oversized Content-Length 413");
            raw = await RawExchangeAsync(hub, RawRequest(port, "PUT", putPath, authHeaders + "Content-Length: 0\r\n"));
            AssertRawError(raw, 422, "invalid_json", "empty JSON body invalid_json");
            string oversizedBody = "{\"x\":\"" + new string('a', RuntimeHttpHost.MaxBodyBytes) + "\"}";
            r = await hub.JsonPutAsync(putPath, manage, oversizedBody);
            AssertError(r, 413, "payload_too_large", "oversized actual body 413");

            r = await hub.JsonPutAsync(putPath, manage, validBody, contentType: "text/plain");
            AssertError(r, 415, "unsupported_media_type", "legacy/wrong Content-Type 415");
            r = await hub.SendAsync(HttpMethod.Put, putPath, bearer: manage, body: validBody, contentType: "__omit__");
            AssertError(r, 415, "unsupported_media_type", "missing Content-Type 415");
            r = await hub.JsonPutAsync(putPath, manage, validBody, contentType: "application/json; charset=utf-8");
            Equal(r.Status, 200, "application/json with charset accepted");

            // Strict JSON errors on v4/control bodies.
            r = await hub.JsonPutAsync(putPath, manage, "{\"deploymentId\":");
            AssertError(r, 422, "invalid_json", "malformed JSON 422");
            r = await hub.JsonPutAsync(putPath, manage, "{\"deploymentId\":\"fan-controls\",\"deploymentId\":\"fan-controls\"}");
            AssertError(r, 422, "duplicate_key", "duplicate key 422");
            r = await hub.JsonPutAsync(putPath, manage, "{\"deploymentId\":NaN}");
            AssertError(r, 422, "non_finite_number", "NaN 422");
            string deep = new string('[', 20) + new string(']', 20);
            r = await hub.JsonPutAsync(putPath, manage, deep);
            AssertError(r, 422, "too_deep", "too deep 422");

            // Register allows an omitted body; non-empty register bodies still need JSON.
            raw = await RawExchangeAsync(hub, RawRequest(
                port, "POST", "/v4/providers/empty.provider/register",
                "Authorization: Bearer " + provider + "\r\n"));
            Equal(raw.Status, 201, "register optional body without Content-Length 201");
            r = await hub.JsonPostAsync("/v4/providers/empty.provider/register", provider, "{}", contentType: "text/plain");
            AssertError(r, 415, "unsupported_media_type", "non-empty register bad content-type 415");

            // Keep-alive: two requests on one connection, second asks to close.
            using (RawConnection connection = await RawConnection.ConnectAsync(port))
            {
                await connection.SendAsync(RawRequest(port, "GET", "/v2/health", "Connection: keep-alive\r\n"));
                RawHttpResponse first = await connection.ReadResponseAsync();
                Equal(first.Status, 200, "keep-alive first response 200");
                Check(first.Headers.TryGetValue("Connection", out string? firstConnection) &&
                      firstConnection.Equals("keep-alive", StringComparison.OrdinalIgnoreCase), "keep-alive first Connection header");
                await connection.SendAsync(RawRequest(
                    port, "GET", "/v4/catalog",
                    "Authorization: Bearer " + read + "\r\nConnection: close\r\n"));
                RawHttpResponse second = await connection.ReadResponseAsync();
                Equal(second.Status, 200, "keep-alive second response 200");
                Check(second.Headers.TryGetValue("Connection", out string? secondConnection) &&
                      secondConnection.Equals("close", StringComparison.OrdinalIgnoreCase), "keep-alive second Connection close");
                Check(await connection.WaitForEofAsync(1000), "server closes after Connection: close");
            }

            Check(hub.Host.Port == port, "port remains stable");
            AssertLogHasNoSecrets(ReadTextShared(hub.LogPath), hub, "protocol log");
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }
    }

    // ------------------------------------------------------------------ legacy enabled passthrough
    private static async Task RunLegacyEnabledTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: true, legacyProviderPublish: true);
        try
        {
            await DeployAndRegisterAsync(hub);
            string provider = hub.Identity.ProviderToken;

            HttpResult r = await hub.GetAsync("/control/v1/status", hub.Identity.ManageToken);
            Check(r.Json!.Value.GetProperty("legacyProviderPublish").GetBoolean(), "status legacyProviderPublish true");

            // With the explicit switch on, legacy routes reach the legacy runtime (legacy error shape/code).
            r = await hub.SendAsync(
                HttpMethod.Post,
                "/v2/providers/fan.provider/publish",
                bearer: provider,
                body: "not json",
                contentType: "application/json",
                extraHeaders: new Dictionary<string, string> { ["X-WCB-Instance"] = "test-instance" });
            AssertError(r, 400, "invalid_json", "legacy enabled invalid JSON reaches legacy");
            Check(!r.Headers.ContainsKey("Allow"), "legacy error has no Allow");
            r = await hub.SendAsync(HttpMethod.Get, "/v2/providers/fan.provider/publish", bearer: provider);
            AssertError(r, 405, "method_not_allowed", "legacy enabled GET publish 405");
            AssertAllow(r, "POST", "legacy GET publish Allow");
            r = await hub.GetAsync("/v2/providers/fan.provider/events?foo=1", provider);
            AssertError(r, 400, "bad_request", "legacy events passes query validation");
            r = await hub.GetAsync("/v2/providers/fan.provider/events?wait=0", provider);
            Check(r.Status != 403, "legacy events not forbidden when enabled");
            Check(r.ErrorCode != "legacy_provider_publish_forbidden", "legacy events no gate code when enabled");

            // The legacy switch never weakens the permanent v4 provider publish ban.
            r = await hub.JsonPostAsync("/v4/providers/fan.provider/publish", provider, "{}");
            AssertError(r, 403, "provider_publish_forbidden", "v4 publish still forbidden with legacy flag");

            // v4 snapshot and legacy snapshot remain isolated.
            r = await hub.GetAsync("/v4/snapshot", hub.Identity.ReadToken);
            Equal(r.Status, 200, "v4 snapshot isolated under legacy flag");
            Check(!r.Text.Contains("\"rows\"", StringComparison.Ordinal), "v4 snapshot has no legacy rows");
            r = await hub.GetAsync("/v2/app/snapshot", hub.Identity.ReadToken);
            Equal(r.Status, 200, "legacy app snapshot under flag");
            Check(r.Json!.Value.GetProperty("rows").GetArrayLength() == 0, "legacy snapshot has no v4 data");
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }
    }

    // ------------------------------------------------------------------ concurrency and connection cap
    private static async Task RunConcurrencyAndLimitTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: true);
        try
        {
            string read = hub.Identity.ReadToken;
            Task<HttpResult>[] tasks = Enumerable.Range(0, 24)
                .Select(async i =>
                {
                    for (int n = 0; n < 8; n++)
                    {
                        HttpResult result = (i + n) % 2 == 0
                            ? await hub.GetAsync("/v4/catalog", read)
                            : await hub.GetAsync("/v2/health");
                        if (result.Status != 200 || result.Json is null)
                            return result;
                    }
                    return await hub.GetAsync("/v2/health");
                })
                .ToArray();
            HttpResult[] results = await Task.WhenAll(tasks);
            Check(results.All(result => result.Status == 200 && result.Json is not null), "24x8 concurrent requests all 200");
            Check(results.All(result => result.Json is not null), "concurrent responses valid JSON");

            // Fill all 64 connection slots with idle connections.
            var idle = new List<TcpClient>();
            try
            {
                for (int i = 0; i < RuntimeHttpHost.MaxConnections; i++)
                {
                    var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, hub.Port);
                    client.NoDelay = true;
                    idle.Add(client);
                }
                await Task.Delay(250);

                using RawConnection over = await RawConnection.ConnectAsync(hub.Port);
                await over.SendAsync(RawRequest(hub.Port, "GET", "/v2/health", ""));
                RawHttpResponse rejected = await over.ReadResponseAsync();
                AssertRawError(rejected, 503, "service_unavailable", "65th connection rejected 503");
                Check(rejected.Headers.TryGetValue("Content-Length", out _), "503 has Content-Length");

                foreach (TcpClient client in idle) client.Close();
                idle.Clear();
                await Task.Delay(250);
                HttpResult after = await hub.GetAsync("/v2/health");
                Equal(after.Status, 200, "connection accepted again after slots free");
            }
            finally
            {
                foreach (TcpClient client in idle)
                {
                    try { client.Dispose(); } catch { /* ignore */ }
                }
            }
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }
    }

    // ------------------------------------------------------------------ logging
    private static async Task RunLoggingTests()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: true);
        try
        {
            string provider = hub.Identity.ProviderToken;
            string read = hub.Identity.ReadToken;
            const string bodyMarker = "SENSITIVE_BODY_MARKER_DO_NOT_LOG";
            const string queryMarker = "SENSITIVE_QUERY_MARKER_DO_NOT_LOG";

            HttpResult r = await hub.GetAsync("/v4/catalog?token=" + queryMarker, read);
            Equal(r.Status, 400, "query marker request rejected but logged");
            r = await hub.JsonPostAsync("/v4/providers/fan.provider/register", provider, "{\"marker\":\"" + bodyMarker + "\"}");
            Equal(r.Status, 422, "body marker request rejected by runtime");
            r = await hub.GetAsync("/v4/catalog?token=" + provider, read);
            Equal(r.Status, 400, "raw token in query is stripped from log");

            string log = ReadTextShared(hub.LogPath);
            AssertLogHasNoSecrets(log, hub, "logging hub log");
            Check(!log.Contains(bodyMarker, StringComparison.Ordinal), "log does not contain request body");
            Check(!log.Contains(queryMarker, StringComparison.Ordinal), "log does not contain query string");
            Check(!log.Contains("Authorization:", StringComparison.OrdinalIgnoreCase), "log does not contain authorization header");
            Check(!log.Contains("X-WCB-Bridge-Token", StringComparison.OrdinalIgnoreCase), "log does not contain bridge header");
            Check(log.Contains("\"path\":\"/v4/catalog\"", StringComparison.Ordinal), "log path strips query");

            // Sanitizer redacts known token values and state-dir absolute paths.
            string dirty = "boom token=" + provider + " state=" + hub.TempDir;
            string clean = hub.Logger.Sanitize(dirty);
            Check(!clean.Contains(provider, StringComparison.Ordinal), "Sanitize removes token");
            Check(!clean.Contains(hub.TempDir, StringComparison.Ordinal), "Sanitize removes state dir");
            Check(clean.Contains("[redacted]", StringComparison.Ordinal), "Sanitize marks redaction");
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }

        string rotationDir = Path.Combine(Path.GetTempPath(), "wcb-hub-log-rotate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rotationDir);
        try
        {
            string logPath = Path.Combine(rotationDir, "hub.log");
            string secret = new string('a', 64);
            using (var logger = new HubLogger(logPath, consoleEnabled: false, secrets: new[] { secret }, stateDir: rotationDir, maxFileBytes: 240))
            {
                for (int i = 0; i < 16; i++)
                {
                    logger.Info("rotate_test", new Dictionary<string, object?>
                    {
                        ["i"] = i,
                        ["detail"] = "padding-" + new string('x', 60) + "-" + secret,
                    });
                }
            }
            Check(File.Exists(logPath), "rotated current log exists");
            Check(File.Exists(logPath + ".1"), "rotated .1 exists");
            string current = ReadTextShared(logPath);
            string previous = ReadTextShared(logPath + ".1");
            Check(!current.Contains(secret, StringComparison.Ordinal), "current log no secret");
            Check(!previous.Contains(secret, StringComparison.Ordinal), "rotated log no secret");
            Check(current.Length > 0 && previous.Length > 0, "rotated logs non-empty");
        }
        finally
        {
            try { Directory.Delete(rotationDir, recursive: true); } catch { /* ignore */ }
        }
    }

    // ------------------------------------------------------------------ real Python wcb.v4 / wcb.v2 SDK smoke
    private static async Task RunSdkCompatibilityTest()
    {
        TestHub hub = await TestHub.StartAsync(noBridge: true);
        try
        {
            // Deploy only; let Python's real SDK register the provider.
            HttpResult deploy = await hub.JsonPutAsync(
                "/control/v1/deployments/fan-controls",
                hub.Identity.ManageToken,
                BuildPutBody("fan-controls", 1, 0));
            Equal(deploy.Status, 201, "sdk smoke deploy 201");

            string? repoRoot = FindRepoRoot();
            Check(repoRoot is not null, "find repo root for SDK smoke");
            if (repoRoot is null) return;

            string scriptPath = Path.Combine(hub.TempDir, "sdk_smoke.py");
            await File.WriteAllTextAsync(scriptPath, SdkSmokeScript);
            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("PYTHON_EXE") ?? "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = repoRoot,
            };
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add(hub.HubJsonPath);
            startInfo.ArgumentList.Add(repoRoot);

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                Console.WriteLine("SKIP: Python SDK smoke not started: " + ex.GetType().Name);
                return;
            }
            if (process is null)
            {
                Console.WriteLine("SKIP: Python SDK smoke process not started");
                return;
            }
            using (process)
            {
                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    Check(false, "Python SDK smoke timed out");
                }
                string stdout = await stdoutTask;
                string stderr = await stderrTask;
                Check(process.HasExited && process.ExitCode == 0, "Python wcb.v4/v2 SDK smoke exit 0");
                Check(stdout.Contains("PY-SDK-SMOKE-PASS", StringComparison.Ordinal), "Python SDK smoke pass marker");
                if (process.ExitCode != 0 || stderr.Length > 0)
                {
                    Console.WriteLine("python sdk smoke stdout: " + stdout);
                    Console.WriteLine("python sdk smoke stderr: " + stderr);
                }
            }
        }
        finally
        {
            await hub.DisposeAsync();
            hub.CleanupDirectory();
        }
    }

    // ------------------------------------------------------------------ full HubApplication composition
    private static async Task RunApplicationLifecycleTests()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wcb-hub-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var options = new HubOptions
        {
            StateDir = dir,
            CatalogFile = Path.Combine(dir, "missing-legacy-catalog.json"),
            Port = 0,
            LeaseTtlSec = 5.0,
            NoBridge = false,
            NoHook = true,
            Background = true,
            LogFile = Path.Combine(dir, "hub.log"),
        };
        HubApplication? app = null;
        try
        {
            app = await HubApplication.StartAsync(options);
            Check(app.IsRunning, "application running");
            Check(app.Port is >= 1 and <= 65535, "application random loopback port");
            Check(app.BridgePort is >= 1 and <= 65535, "application real bridge port");
            Check(app.Bridge is not null && app.Bridge.IsRunning, "application real legacy bridge running");
            Check(app.ReadyLine.StartsWith("WCB-HUB2-READY ", StringComparison.Ordinal), "ready line prefix");
            Check(app.ReadyLine.Contains("port=" + app.Port, StringComparison.Ordinal), "ready line port");
            Check(app.ReadyLine.Contains("catalog=unavailable", StringComparison.Ordinal), "ready line catalog");
            Check(app.ReadyLine.Contains(dir, StringComparison.Ordinal), "ready line state dir");
            Check(!app.ReadyLine.Contains(app.Identity.ProviderToken, StringComparison.Ordinal), "ready line no provider token");
            Check(!app.ReadyLine.Contains(app.Identity.ReadToken, StringComparison.Ordinal), "ready line no read token");
            Check(!app.ReadyLine.Contains(app.Identity.ManageToken, StringComparison.Ordinal), "ready line no manage token");
            Check(!app.ReadyLine.Contains(app.Identity.BridgeToken, StringComparison.Ordinal), "ready line no bridge token");

            using (JsonDocument hubDoc = JsonDocument.Parse(File.ReadAllBytes(options.HubFile)))
            {
                JsonElement root = hubDoc.RootElement;
                Equal(root.GetProperty("port").GetInt32(), app.Port, "application hub.json port");
                Equal(root.GetProperty("url").GetString(), "http://127.0.0.1:" + app.Port, "application hub.json url");
                Equal(root.GetProperty("leaseTtlSec").GetDouble(), 5.0, "application hub.json leaseTtl");
                Equal(root.GetProperty("manageToken").GetString(), app.Identity.ManageToken, "application hub.json manageToken");
                Equal(root.GetProperty("runtime").GetString(), HubCommandLine.RuntimeName, "application hub.json runtime");
            }
            using (JsonDocument bridgeDoc = JsonDocument.Parse(File.ReadAllBytes(options.BridgeFile)))
            {
                JsonElement root = bridgeDoc.RootElement;
                Equal(root.GetProperty("port").GetInt32(), app.BridgePort!.Value, "application bridge.json port");
                Equal(root.GetProperty("bridgeToken").GetString(), app.Identity.BridgeToken, "application bridge.json token");
                Equal(root.GetProperty("host").GetString(), "127.0.0.1", "application bridge.json host");
            }
            AssertCurrentUserOnlyAcl(dir, true, "application state dir ACL");
            AssertCurrentUserOnlyAcl(options.HubFile, false, "application hub.json ACL");
            AssertCurrentUserOnlyAcl(options.BridgeFile, false, "application bridge.json ACL");

            using (var tcp = new TcpClient())
            {
                using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await tcp.ConnectAsync(IPAddress.Loopback, app.BridgePort!.Value, connectCts.Token);
                Check(tcp.Connected, "application bridge accepts loopback TCP");
            }

            using (var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            using (var client = new HttpClient(handler)
            {
                BaseAddress = new Uri("http://127.0.0.1:" + app.Port),
                Timeout = TimeSpan.FromSeconds(5),
            })
            {
                using var statusRequest = new HttpRequestMessage(HttpMethod.Get, "/control/v1/status");
                statusRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + app.Identity.ManageToken);
                using HttpResponseMessage statusResponse = await client.SendAsync(statusRequest);
                Equal((int)statusResponse.StatusCode, 200, "application status 200");
                byte[] statusRaw = await statusResponse.Content.ReadAsByteArrayAsync();
                using JsonDocument statusDoc = JsonDocument.Parse(statusRaw);
                JsonElement status = statusDoc.RootElement;
                Equal(status.GetProperty("port").GetInt32(), app.Port, "application status port");
                Check(status.GetProperty("bridge").GetProperty("enabled").GetBoolean(), "application status bridge enabled");
                Equal(status.GetProperty("bridge").GetProperty("port").GetInt32(), app.BridgePort!.Value, "application status bridge port");
                Check(!status.GetProperty("hook").GetProperty("enabled").GetBoolean(), "application status hook disabled via --no-hook");
                Equal(status.GetProperty("hubInstanceId").GetString(), app.Identity.HubInstanceId, "application status hubInstanceId");
                Check(status.GetProperty("deployments").GetProperty("active").GetInt32() == 0, "application status empty deployments");
                string statusText = Encoding.UTF8.GetString(statusRaw);
                Check(!statusText.Contains(app.Identity.ProviderToken, StringComparison.Ordinal), "application status no provider token");
                Check(!statusText.Contains(app.Identity.BridgeToken, StringComparison.Ordinal), "application status no bridge token");
            }

            byte[] before = File.ReadAllBytes(options.HubFile);
            bool rejected = false;
            try
            {
                await using HubApplication second = await HubApplication.StartAsync(options);
            }
            catch (HubAlreadyRunningException)
            {
                rejected = true;
            }
            Check(rejected, "application second instance rejected");
            Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(options.HubFile)), "application second instance keeps hub.json");

            string logBefore = ReadTextShared(options.EffectiveLogFile!);
            Check(logBefore.Contains("\"event\":\"hub_started\"", StringComparison.Ordinal), "application log hub_started");
            Check(!logBefore.Contains(app.Identity.ProviderToken, StringComparison.Ordinal), "application log no provider token");
            Check(!logBefore.Contains(app.Identity.ReadToken, StringComparison.Ordinal), "application log no read token");
            Check(!logBefore.Contains(app.Identity.ManageToken, StringComparison.Ordinal), "application log no manage token");
            Check(!logBefore.Contains(app.Identity.BridgeToken, StringComparison.Ordinal), "application log no bridge token");

            await app.DisposeAsync();
            Check(!app.IsRunning, "application stopped");
            Check(!File.Exists(options.HubFile), "application stop removes hub.json");
            Check(!File.Exists(options.BridgeFile), "application stop removes bridge.json");
            string logAfter = ReadTextShared(options.EffectiveLogFile!);
            Check(logAfter.Contains("\"event\":\"hub_stopped\"", StringComparison.Ordinal), "application log hub_stopped");
            using (DiscoveryPublisher again = DiscoveryPublisher.Acquire(options, app.Identity))
            {
                Check(again.HoldsLock, "application stop releases lock");
            }
        }
        finally
        {
            if (app is not null) await app.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }

        // Startup failure closes the listener, removes no foreign discovery, and releases the lock.
        string failDir = Path.Combine(Path.GetTempPath(), "wcb-hub-app-fail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(failDir);
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        int blockedPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            var failOptions = new HubOptions
            {
                StateDir = failDir,
                CatalogFile = Path.Combine(failDir, "missing.json"),
                Port = blockedPort,
                NoBridge = true,
                NoHook = true,
                Background = true,
                LogFile = Path.Combine(failDir, "hub.log"),
            };
            bool threw = false;
            try
            {
                await using HubApplication failed = await HubApplication.StartAsync(failOptions);
            }
            catch (IOException)
            {
                threw = true;
            }
            Check(threw, "application bind conflict startup fails");
            Check(!File.Exists(failOptions.HubFile), "application bind conflict writes no hub.json");
            Check(!File.Exists(failOptions.BridgeFile), "application bind conflict writes no bridge.json");
            var failIdentity = HubRuntimeIdentity.CreateRandom();
            using (DiscoveryPublisher released = DiscoveryPublisher.Acquire(failOptions, failIdentity))
            {
                Check(released.HoldsLock, "application bind conflict releases lock");
            }
        }
        finally
        {
            try { blocker.Stop(); } catch { /* ignore */ }
            try { Directory.Delete(failDir, recursive: true); } catch { /* ignore */ }
        }
    }

    // ------------------------------------------------------------------ real executable CLI smoke
    private static async Task RunCliLifecycleTests()
    {
        string? repoRoot = FindRepoRoot();
        Check(repoRoot is not null, "CLI smoke finds repo root");
        if (repoRoot is null) return;
        string exe = Path.Combine(repoRoot, "src", "hub-native", "WinControlBar.Hub", "bin", "Release", "net10.0-windows", "WinControlBar.Hub.exe");
        Check(File.Exists(exe), "CLI smoke Hub exe exists");
        if (!File.Exists(exe)) return;
        Equal(ReadPeSubsystem(exe), 2, "Hub exe is x64 Windows GUI subsystem PE");

        ProcessResult version = await RunProcessToExitAsync(exe, new[] { "--version" });
        Equal(version.ExitCode, 0, "--version exit 0");
        Equal(version.StdOut.Trim(), HubCommandLine.VersionLine, "--version output");
        ProcessResult help = await RunProcessToExitAsync(exe, new[] { "--help" });
        Equal(help.ExitCode, 0, "--help exit 0");
        Check(help.StdOut.Contains("--state-dir", StringComparison.Ordinal), "--help shows options");
        Check(help.StdOut.Contains("--version", StringComparison.Ordinal), "--help shows version flag");
        ProcessResult autostartStatus = await RunProcessToExitAsync(exe, new[] { "autostart", "status" });
        Equal(autostartStatus.ExitCode, 0, "autostart status exit 0 (read-only query)");
        Check(autostartStatus.StdOut.Contains("installed=", StringComparison.Ordinal) &&
              autostartStatus.StdOut.Contains("lastError=", StringComparison.Ordinal),
            "autostart status stdout visible through redirected pipe");

        string usageDir = Path.Combine(Path.GetTempPath(), "wcb-hub-cli-usage-" + Guid.NewGuid().ToString("N"));
        try
        {
            ProcessResult badPort = await RunProcessToExitAsync(exe, new[] { "--state-dir", usageDir, "--port", "99999" });
            Equal(badPort.ExitCode, 2, "bad port exit 2");
            Check(!Directory.Exists(usageDir), "CLI error does not create state dir");
            ProcessResult unknown = await RunProcessToExitAsync(exe, new[] { "--state-dir", usageDir, "--unknown-option" });
            Equal(unknown.ExitCode, 2, "unknown option exit 2");
            Check(!Directory.Exists(usageDir), "unknown option does not create state dir");

            string badCatalog = Path.Combine(Path.GetTempPath(), "wcb-bad-v4-catalog-" + Guid.NewGuid().ToString("N") + ".json");
            await File.WriteAllTextAsync(badCatalog, "{}");
            try
            {
                ProcessResult invalidCatalog = await RunProcessToExitAsync(
                    exe, new[] { "--state-dir", usageDir, "--v4-catalog-file", badCatalog, "--no-bridge", "--no-hook" });
                Equal(invalidCatalog.ExitCode, 2, "invalid v4 catalog exit 2");
                Check(invalidCatalog.StdErr.Contains("invalid --v4-catalog-file", StringComparison.Ordinal), "invalid v4 catalog message");
                Check(!Directory.Exists(usageDir), "invalid v4 catalog does not create state dir");
            }
            finally
            {
                try { File.Delete(badCatalog); } catch { /* ignore */ }
            }
        }
        finally
        {
            try { if (Directory.Exists(usageDir)) Directory.Delete(usageDir, recursive: true); } catch { /* ignore */ }
        }

        // Foreground-style process: ready line, hub.json, auth smoke, second-instance rejection.
        string stateDir = Path.Combine(Path.GetTempPath(), "wcb-hub-cli-run-" + Guid.NewGuid().ToString("N"));
        string missingHookDll = Path.Combine(Path.GetTempPath(), "wcb-missing-hook-" + Guid.NewGuid().ToString("N") + ".dll");
        Process? process = null;
        try
        {
            process = StartProcess(exe, new[]
            {
                "--state-dir", stateDir,
                "--hook-dll", missingHookDll,
                "--no-bridge",
                "--lease-ttl", "7.0",
            });
            Task<string?> stdoutLineTask = process.StandardOutput.ReadLineAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            Task completed = await Task.WhenAny(stdoutLineTask, Task.Delay(TimeSpan.FromSeconds(15)));
            Check(completed == stdoutLineTask, "CLI hub printed ready line in time");
            string? readyLine = completed == stdoutLineTask ? await stdoutLineTask : null;
            Check(readyLine is not null && readyLine.StartsWith("WCB-HUB2-READY ", StringComparison.Ordinal), "CLI ready line prefix");
            Check(readyLine is not null && readyLine.Contains("port=", StringComparison.Ordinal), "CLI ready line port");
            Check(readyLine is not null && readyLine.Contains("catalog=unavailable", StringComparison.Ordinal), "CLI ready line catalog");
            if (readyLine is null)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                Check(false, "CLI ready line missing; stderr=" + await stderrTask);
                return;
            }

            string hubFile = Path.Combine(stateDir, "hub.json");
            Check(File.Exists(hubFile), "CLI hub writes hub.json");
            Check(!File.Exists(Path.Combine(stateDir, "bridge.json")), "CLI --no-bridge writes no bridge.json");
            JsonElement hubDoc;
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(hubFile)))
                hubDoc = doc.RootElement.Clone();
            int port = hubDoc.GetProperty("port").GetInt32();
            Equal(hubDoc.GetProperty("leaseTtlSec").GetDouble(), 7.0, "CLI hub.json leaseTtl");
            Check(readyLine.Contains("port=" + port, StringComparison.Ordinal), "CLI ready line matches hub.json port");
            Check(!readyLine.Contains(hubDoc.GetProperty("token").GetString() ?? "", StringComparison.Ordinal), "CLI ready line has no token");

            using (var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            using (var client = new HttpClient(handler)
            {
                BaseAddress = new Uri("http://127.0.0.1:" + port),
                Timeout = TimeSpan.FromSeconds(5),
            })
            {
                using HttpResponseMessage health = await client.GetAsync("/v2/health");
                Equal((int)health.StatusCode, 200, "CLI hub health 200");
                using var statusReq = new HttpRequestMessage(HttpMethod.Get, "/control/v1/status");
                statusReq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + hubDoc.GetProperty("manageToken").GetString());
                using HttpResponseMessage statusResp = await client.SendAsync(statusReq);
                Equal((int)statusResp.StatusCode, 200, "CLI hub status 200");
                using JsonDocument statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsByteArrayAsync());
                JsonElement status = statusDoc.RootElement;
                Equal(status.GetProperty("leaseTtlSec").GetDouble(), 7.0, "CLI status leaseTtl");
                Check(!status.GetProperty("bridge").GetProperty("enabled").GetBoolean(), "CLI status no bridge");
                Check(status.GetProperty("hook").GetProperty("enabled").GetBoolean(), "CLI status hook supervisor enabled by default");
                Check(!status.GetProperty("hook").GetProperty("injected").GetBoolean(), "CLI status hook not falsely injected");
                Check(status.GetProperty("hook").GetProperty("targetPid").ValueKind == JsonValueKind.Null, "CLI status hook targetPid null");
                Equal(status.GetProperty("hook").GetProperty("lastError").GetString(), "hook_dll_missing", "CLI status hook missing DLL reported");
                Check(!status.GetProperty("catalog").GetProperty("legacyAvailable").GetBoolean(), "CLI status missing legacy catalog");
            }

            byte[] hubBefore = File.ReadAllBytes(hubFile);
            ProcessResult second = await RunProcessToExitAsync(exe, new[]
            {
                "--state-dir", stateDir,
                "--no-hook",
                "--no-bridge",
                "--no-log-file",
            });
            Equal(second.ExitCode, 2, "CLI second instance exit 2");
            Check(second.StdErr.Contains("already_running", StringComparison.Ordinal), "CLI second instance stderr already_running");
            Check(second.StdOut.Trim().Length == 0, "CLI second instance no stdout");
            Check(hubBefore.AsSpan().SequenceEqual(File.ReadAllBytes(hubFile)), "CLI second instance keeps discovery");
        }
        finally
        {
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                try { await process.WaitForExitAsync(); } catch { /* ignore */ }
                try { process.Dispose(); } catch { /* ignore */ }
            }
            try { if (Directory.Exists(stateDir)) Directory.Delete(stateDir, recursive: true); } catch { /* ignore */ }
        }

        // --background must not print the ready line to stdout while still publishing discovery.
        string backgroundDir = Path.Combine(Path.GetTempPath(), "wcb-hub-cli-bg-" + Guid.NewGuid().ToString("N"));
        Process? backgroundProcess = null;
        try
        {
            backgroundProcess = StartProcess(exe, new[]
            {
                "--state-dir", backgroundDir,
                "--background",
                "--no-hook",
                "--no-bridge",
                "--no-log-file",
            });
            string backgroundHubFile = Path.Combine(backgroundDir, "hub.json");
            var wait = Stopwatch.StartNew();
            while (!File.Exists(backgroundHubFile) && wait.Elapsed < TimeSpan.FromSeconds(12) && !backgroundProcess.HasExited)
                await Task.Delay(50);
            Check(File.Exists(backgroundHubFile), "CLI --background publishes hub.json");
            Check(!backgroundProcess.HasExited, "CLI --background stays running");
            Task<string?> bgLine = backgroundProcess.StandardOutput.ReadLineAsync();
            Task bgDone = await Task.WhenAny(bgLine, Task.Delay(350));
            Check(bgDone != bgLine, "CLI --background writes no stdout ready line");
            Check(!File.Exists(Path.Combine(backgroundDir, "hub.log")), "CLI --background --no-log-file writes no log");
            if (File.Exists(backgroundHubFile))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(backgroundHubFile));
                int bgPort = doc.RootElement.GetProperty("port").GetInt32();
                using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
                using var client = new HttpClient(handler)
                {
                    BaseAddress = new Uri("http://127.0.0.1:" + bgPort),
                    Timeout = TimeSpan.FromSeconds(5),
                };
                using HttpResponseMessage health = await client.GetAsync("/v2/health");
                Equal((int)health.StatusCode, 200, "CLI --background health 200");
            }
        }
        finally
        {
            if (backgroundProcess is not null)
            {
                try { if (!backgroundProcess.HasExited) backgroundProcess.Kill(entireProcessTree: true); } catch { /* ignore */ }
                try { await backgroundProcess.WaitForExitAsync(); } catch { /* ignore */ }
                backgroundProcess.Dispose();
            }
            try { if (Directory.Exists(backgroundDir)) Directory.Delete(backgroundDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

    private static int ReadPeSubsystem(string exePath)
    {
        using FileStream stream = File.OpenRead(exePath);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt16() != 0x5A4D) return -1;
        stream.Position = 0x3C;
        int peOffset = reader.ReadInt32();
        if (peOffset <= 0 || peOffset > stream.Length - 0x60) return -1;
        stream.Position = peOffset;
        if (reader.ReadUInt32() != 0x00004550) return -1;
        ushort machine = reader.ReadUInt16();
        if (machine != 0x8664) return -1;
        // PE32+ optional header: Subsystem is the 16-bit field at offset 68.
        stream.Position = peOffset + 24 + 68;
        return reader.ReadUInt16();
    }

    private static Process StartProcess(string exe, IEnumerable<string> args)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args) startInfo.ArgumentList.Add(arg);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("failed to start Hub process");
    }

    private static async Task<ProcessResult> RunProcessToExitAsync(string exe, IEnumerable<string> args, int timeoutMs = 15000)
    {
        using Process process = StartProcess(exe, args);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new ProcessResult(process.ExitCode, await stdoutTask, await stderrTask);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            return new ProcessResult(-1, await stdoutTask, await stderrTask);
        }
    }

    private static string? FindRepoRoot()
    {
        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "src", "sdk", "wcb", "v4", "client.py")))
                    return dir.FullName;
            }
        }
        return null;
    }

    private const string SdkSmokeScript = """
import os
import sys
import json

hub_json = sys.argv[1]
repo_root = sys.argv[2]
sys.path.insert(0, os.path.join(repo_root, "src", "sdk"))

import wcb.v4 as v4
from wcb.v2 import Hub as V2Hub
from wcb.v2.errors import HubError

with open(hub_json, "r", encoding="utf-8") as f:
    discover_doc = json.load(f)

hub = v4.Hub.discover(hub_json, verify=True)
assert hub.hub_instance_id == discover_doc["hubInstanceId"]
catalog = hub.catalog()
assert catalog["schemaVersion"] == 4
assert catalog["catalogVersion"] == "2026.12.27.1"
assert len(catalog["primitives"]) == 8
assert len(catalog["templates"]) == 5

snapshot = hub.snapshot()
providers = {p["id"]: p for p in snapshot["providers"]}
assert "fan.provider" in providers
assert providers["fan.provider"]["online"] is False
assert providers["fan.provider"]["groups"][0]["id"] == "power"

provider = hub.provider("fan.provider")
registered = provider.register()
assert registered["ok"] is True
assert registered["online"] is True
assert registered["created"] is True
assert "title" not in registered and "order" not in registered

online = provider.online(True)
assert online["online"] is True
provider_view = provider.snapshot()
assert provider_view["providers"][0]["online"] is True
assert len(provider_view["providers"][0]["groups"]) == 1

events = provider.poll_events()
assert isinstance(events, list)

try:
    provider.publish_group({"id": "hack", "title": "Hack", "template": "v4.action_tile", "items": []})
except v4.ProviderError as exc:
    assert exc.status == 403 and exc.code == "provider_publish_forbidden", (exc.status, exc.code)
else:
    raise AssertionError("provider.publish_group unexpectedly succeeded")

metadata_provider = hub.provider("metadata.provider", title="NotAllowed", order=1)
try:
    metadata_provider.register()
except v4.ProviderError as exc:
    assert exc.status == 422 and exc.code == "provider_metadata_forbidden", (exc.status, exc.code)
else:
    raise AssertionError("metadata register unexpectedly succeeded")

legacy_hub = V2Hub.discover(hub_json)
health = legacy_hub.health()
assert health["ok"] is True and health["api"] == 2
legacy_provider = legacy_hub.provider("legacy.demo")
try:
    legacy_provider.publish(rows=[], tiles=[], wait_for_lease=0.1)
except HubError as exc:
    assert exc.status == 403 and exc.code == "legacy_provider_publish_forbidden", (exc.status, exc.code)
else:
    raise AssertionError("legacy publish unexpectedly succeeded")

print("PY-SDK-SMOKE-PASS")
""";
}
