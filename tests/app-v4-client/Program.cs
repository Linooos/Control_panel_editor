using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Services;

internal static class Program
{
    private const string ReadToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string WriteToken = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    private static int _passed;
    private static int _failed;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length == 2 && args[0] == "--live")
        {
            try
            {
                await RunLiveAsync(args[1]);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("LIVE FAIL: " + ex);
                return 1;
            }
        }

        await Run("ok.snapshot_items_pending_truncated", TestOkSnapshot);
        await Run("ok.catalog", TestOkCatalog);
        await Run("discovery.missing", TestDiscoveryMissing);
        await Run("discovery.invalid_json", TestDiscoveryInvalidJson);
        await Run("discovery.fields_size_and_tolerance", TestDiscoveryFieldsAndSize);
        await Run("http.401_unauthorized", TestUnauthorized);
        await Run("http.503_unavailable_500_and_connect_refused", TestUnavailable);
        await Run("http.timeout_and_cancel", TestTimeoutAndCancel);
        await Run("http.redirect_not_followed", TestRedirectNotFollowed);
        await Run("http.oversize_snapshot_and_catalog", TestOversize);
        await Run("http.exact_limits_accepted", TestExactLimits);
        await Run("schema.snapshot_top_level_closed_set", TestSnapshotTopLevelSchema);
        await Run("schema.snapshot_provider_closed_set", TestSnapshotProviderSchema);
        await Run("schema.snapshot_group_item_props_closed_set", TestSnapshotGroupItemProps);
        await Run("schema.catalog_incompatible", TestCatalogIncompatible);
        await Run("pending.validation", TestPendingValidation);
        await Run("pending.cannot_bypass_props_validation", TestPendingCannotBypassProps);
        await Run("security.tokens_not_logged_or_exposed", TestTokenConfidentiality);

        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed, {_passed + _failed} total");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task Run(string name, Func<Task> body)
    {
        try
        {
            await body();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + ex);
        }
    }

    // ------------------------------------------------------------------ tests
    private static async Task TestOkSnapshot()
    {
        await WithServer(
            (request, _) => Task.FromResult(FakeResponse.Json(200, ValidSnapshot().ToJsonString())),
            async (server, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult result = await client.FetchAsync();

                Check(result.State == V4HubViewState.Ok, "state Ok, got " + result.State + " " + result.ErrorCode);
                Check(result.IsOk, "IsOk");
                Check(result.ErrorCode == null, "no error code");
                V4SnapshotView snapshot = result.Snapshot!;
                Check(snapshot.SchemaVersion == 4, "schemaVersion");
                Check(snapshot.Seq == 17, "seq");
                Check(snapshot.Truncated, "truncated true preserved");
                Check(snapshot.Providers.Count == 1, "provider count");

                V4ProviderView provider = snapshot.Providers[0];
                Check(provider.Id == "fan" && provider.Title == "风扇", "provider id/title");
                Check(provider.Order == 5 && provider.Online, "provider order/online");
                Check(provider.Groups.Count == 2, "group count");

                V4GroupView fan = provider.Groups[0];
                Check(fan.Id == "fan" && fan.Title == "Fan" && fan.Template == "v4.slider_row", "group fields");
                Check(fan.Items.Count == 3, "fan item count");

                V4ItemView duty = fan.Items[0];
                Check(duty.Id == "duty" && duty.Slot == "main" && duty.Kind == "v4.slider", "slider identity");
                Check(duty.StateRev == 7 && duty.AckOpId == null, "slider state rev/ack");
                Check(duty.Props.Visible == true && duty.Props.Enabled == true && duty.Props.Busy == false, "slider flags");
                Check(duty.Props.Min == 0 && duty.Props.Max == 100 && duty.Props.Step == 5 && duty.Props.Value == 40, "slider numbers");
                Check(duty.Props.Unit == "%" && duty.Props.ShowValue == true && duty.Props.AutomationName == "Fan duty", "slider extras");
                Check(duty.Pending != null, "slider pending present");
                Check(duty.Pending!.OpId == "op:commit-1" && duty.Pending.Type == "commit", "commit pending header");
                Check(duty.Pending.DesiredValue == 45 && duty.Pending.DesiredToggle == null, "commit pending desired");
                Check(duty.Pending.Deadline == 1000.5, "commit pending deadline");

                V4ItemView boost = fan.Items[1];
                Check(boost.Id == "boost" && boost.Slot == "trail" && boost.Kind == "v4.slider_trailing_button", "trailing identity");
                Check(boost.Props.Mode == "toggle" && boost.Props.Checked == false && boost.Props.Glyph == "\ue777", "trailing props");
                Check(boost.Props.Enabled == true && boost.Props.Busy == null, "trailing enabled/no busy");
                Check(boost.Pending != null && boost.Pending.OpId == "op:toggle-1" && boost.Pending.Type == "toggle", "toggle pending header");
                Check(boost.Pending!.DesiredToggle == true && boost.Pending.DesiredValue == null, "toggle pending desired");
                Check(boost.Pending.Deadline == 1001.5, "toggle pending deadline");

                V4ItemView gap = fan.Items[2];
                Check(gap.Id == "gap" && gap.Slot == "spacer" && gap.Kind == "v4.spacer", "spacer identity");
                Check(gap.Props.Width == 0 && gap.Props.Grow == true, "spacer props");
                Check(gap.Props.EffectiveWidth == 0 && gap.Props.EffectiveGrow, "spacer effective defaults");
                Check(gap.Pending == null, "spacer has no pending");

                V4GroupView presets = provider.Groups[1];
                Check(presets.Id == "presets" && presets.Template == "v4.action_tile", "presets group");
                V4ItemView reset = presets.Items[0];
                Check(reset.Id == "reset" && reset.AckOpId == "op:ack-9" && reset.Pending == null, "button ack/no pending");
                Check(reset.Props.Label == "Reset" && reset.Props.Variant == "subtle" && reset.Props.Status == "ok", "button props");

                CapturedRequest[] requests = server.Requests;
                Check(requests.Length == 1, "exactly one HTTP request, got " + requests.Length);
                Check(requests[0].Method == "GET" && requests[0].Path == "/v4/snapshot", "GET /v4/snapshot");
                Check(requests[0].Headers.TryGetValue("Authorization", out string? auth), "authorization header present");
                Check(auth == "Bearer " + ReadToken, "authorization uses readToken");
                Check(!requests.Any(r => r.Headers.Values.Any(v => v.Contains(WriteToken))), "write token never sent");
            });
    }

    private static async Task TestOkCatalog()
    {
        await WithServer(
            (request, _) => Task.FromResult(request.Path == "/v4/catalog"
                ? FakeResponse.Json(200, ValidCatalog().ToJsonString())
                : FakeResponse.Json(404, "{}")),
            async (server, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4CatalogFetchResult result = await client.FetchCatalogAsync();
                Check(result.State == V4HubViewState.Ok, "catalog state Ok, got " + result.State + " " + result.ErrorCode);
                Check(result.IsOk && result.Catalog != null, "catalog present");
                var catalog = result.Catalog!;
                Check(catalog.SchemaVersion == 4, "catalog schemaVersion");
                Check(catalog.CatalogVersion == "2026.12.27.1", "catalogVersion");
                Check(catalog.Primitives.Count == 8, "primitive count");
                Check(catalog.Primitives["v4.slider"].Kernel == "slider", "slider kernel");
                Check(catalog.Primitives["v4.spacer"].Kernel == "spacer", "spacer kernel");
                Check(catalog.Templates.Count == 5, "template count");
                Check(catalog.Templates["v4.slider_row"].Slots.Count == 5, "slider_row slots");
                Check(catalog.Templates["v4.action_tile"].Slots[0].Primitives.Contains("v4.state_button"), "action_tile slot primitives");

                CapturedRequest[] requests = server.Requests;
                Check(requests.Length == 1 && requests[0].Method == "GET" && requests[0].Path == "/v4/catalog", "GET /v4/catalog");
                Check(requests[0].Headers.TryGetValue("Authorization", out string? auth) && auth == "Bearer " + ReadToken,
                    "catalog readToken auth");
                Check(!requests.Any(r => r.Headers.Values.Any(v => v.Contains(WriteToken))), "write token never sent");
            });
    }

    private static async Task TestDiscoveryMissing()
    {
        string dir = NewTempDir("missing");
        try
        {
            string missing = Path.Combine(dir, "does-not-exist.json");
            using var client = new V4HubClient(missing);
            V4HubPollResult snapshot = await client.FetchAsync();
            Check(snapshot.State == V4HubViewState.NoDiscovery, "snapshot NoDiscovery, got " + snapshot.State);
            Check(snapshot.Snapshot == null && snapshot.ErrorCode == "no_hub_discovery", "snapshot error shape");
            V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
            Check(catalog.State == V4HubViewState.NoDiscovery && catalog.Catalog == null &&
                  catalog.ErrorCode == "no_hub_discovery", "catalog NoDiscovery");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task TestDiscoveryInvalidJson()
    {
        string dir = NewTempDir("badjson");
        try
        {
            string hubPath = WriteDiscovery(dir, "{not valid json");
            using var client = new V4HubClient(hubPath);
            V4HubPollResult result = await client.FetchAsync();
            Check(result.State == V4HubViewState.InvalidDiscovery, "state InvalidDiscovery, got " + result.State);
            Check(result.Snapshot == null && result.ErrorCode == "discovery_invalid_json", "error " + result.ErrorCode);

            string truncated = Path.Combine(dir, "truncated.json");
            File.WriteAllText(truncated, "{\"api\":2,\"port\":1234,\"readToken\":\"");
            using var client2 = new V4HubClient(truncated);
            V4HubPollResult result2 = await client2.FetchAsync();
            Check(result2.State == V4HubViewState.InvalidDiscovery && result2.ErrorCode == "discovery_invalid_json",
                "truncated discovery invalid json");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task TestDiscoveryFieldsAndSize()
    {
        string dir = NewTempDir("fields");
        try
        {
            async Task ExpectInvalidDiscovery(string label, string? json, byte[]? raw, string expectedCode)
            {
                string path = Path.Combine(dir, label + ".json");
                if (raw != null) File.WriteAllBytes(path, raw);
                else File.WriteAllText(path, json!);
                using var client = new V4HubClient(path);
                V4HubPollResult result = await client.FetchAsync();
                Check(result.State == V4HubViewState.InvalidDiscovery,
                    label + ": expected InvalidDiscovery, got " + result.State + " " + result.ErrorCode);
                Check(result.Snapshot == null, label + ": snapshot must be null");
                Check(result.ErrorCode == expectedCode,
                    label + ": expected " + expectedCode + ", got " + result.ErrorCode);
            }

            // Only the write token exists: the client must not fall back to it.
            await ExpectInvalidDiscovery("write_token_only",
                "{\"api\":2,\"port\":1234,\"token\":\"" + WriteToken + "\"}", null, "discovery_fields_invalid");
            await ExpectInvalidDiscovery("bad_api",
                "{\"api\":1,\"port\":1234,\"readToken\":\"" + ReadToken + "\"}", null, "discovery_fields_invalid");
            await ExpectInvalidDiscovery("api_float",
                "{\"api\":2.0,\"port\":1234,\"readToken\":\"" + ReadToken + "\"}", null, "discovery_fields_invalid");
            await ExpectInvalidDiscovery("bad_port",
                "{\"api\":2,\"port\":70000,\"readToken\":\"" + ReadToken + "\"}", null, "discovery_fields_invalid");
            await ExpectInvalidDiscovery("short_read_token",
                "{\"api\":2,\"port\":1234,\"readToken\":\"abcd\"}", null, "discovery_fields_invalid");
            await ExpectInvalidDiscovery("non_object", "[]", null, "discovery_fields_invalid");
            await ExpectInvalidDiscovery("duplicate_read_token",
                "{\"api\":2,\"port\":1234,\"readToken\":\"" + ReadToken + "\",\"readToken\":\"" + ReadToken + "\"}",
                null, "discovery_fields_invalid");
            byte[] oversized = new byte[V4HubClient.MaxDiscoveryBytes + 1];
            Array.Fill(oversized, (byte)' ');
            await ExpectInvalidDiscovery("oversized", null, oversized, "discovery_too_large");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task TestUnauthorized()
    {
        await WithServer(
            (request, _) => Task.FromResult(FakeResponse.Json(401,
                "{\"error\":{\"code\":\"unauthorized\",\"message\":\"missing or invalid read token\"}}")),
            async (server, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult snapshot = await client.FetchAsync();
                Check(snapshot.State == V4HubViewState.Unauthorized, "snapshot 401 Unauthorized, got " + snapshot.State);
                Check(snapshot.Snapshot == null && snapshot.ErrorCode == "read_token_rejected", "snapshot 401 error");
                V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
                Check(catalog.State == V4HubViewState.Unauthorized, "catalog 401 Unauthorized, got " + catalog.State);
                Check(catalog.Catalog == null && catalog.ErrorCode == "read_token_rejected", "catalog 401 error");
                Check(server.Requests.Length == 2 && server.Requests.All(r => r.Method == "GET"), "only GET requests");
                Check(server.Requests.All(r => r.Headers.TryGetValue("Authorization", out string? a) && a == "Bearer " + ReadToken),
                    "readToken sent on both requests");
            });
    }

    private static async Task TestUnavailable()
    {
        await WithServer(
            (request, _) => Task.FromResult(FakeResponse.Json(
                request.Path == "/v4/snapshot" ? 503 : 500,
                "{\"error\":{\"code\":\"unavailable\"}}")),
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult snapshot = await client.FetchAsync();
                Check(snapshot.State == V4HubViewState.Unavailable && snapshot.Snapshot == null &&
                      snapshot.ErrorCode == "snapshot_unavailable_503", "snapshot 503");
                V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
                Check(catalog.State == V4HubViewState.Unavailable && catalog.Catalog == null &&
                      catalog.ErrorCode == "hub_http_500", "catalog 500");
            });

        // A closed loopback port must map to Unavailable, not an exception.
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }
        string dir = NewTempDir("refused");
        try
        {
            string hubPath = WriteGoodDiscovery(dir, closedPort);
            using var client = new V4HubClient(hubPath, TimeSpan.FromMilliseconds(600));
            V4HubPollResult result = await client.FetchAsync();
            Check(result.State == V4HubViewState.Unavailable, "refused Unavailable, got " + result.State);
            Check(result.ErrorCode is "connect_failed" or "timeout",
                "refused connect_failed/timeout, got " + result.ErrorCode);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task TestTimeoutAndCancel()
    {
        await WithServer(
            async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return FakeResponse.Json(200, ValidSnapshot().ToJsonString());
            },
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath, TimeSpan.FromMilliseconds(150));
                var stopwatch = Stopwatch.StartNew();
                V4HubPollResult result = await client.FetchAsync();
                stopwatch.Stop();
                Check(result.State == V4HubViewState.Unavailable && result.ErrorCode == "timeout",
                    "timeout mapping, got " + result.State + " " + result.ErrorCode);
                Check(stopwatch.Elapsed < TimeSpan.FromSeconds(2), "timeout honored quickly");
            });

        string dir = NewTempDir("cancel");
        try
        {
            string hubPath = WriteGoodDiscovery(dir, 1);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            using var client = new V4HubClient(hubPath);
            V4HubPollResult result = await client.FetchAsync(cts.Token);
            Check(result.State == V4HubViewState.Unavailable && result.ErrorCode == "canceled",
                "canceled mapping, got " + result.State + " " + result.ErrorCode);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task TestRedirectNotFollowed()
    {
        await WithServer(
            (request, _) => Task.FromResult(request.Path == "/v4/snapshot"
                ? new FakeResponse(302, Array.Empty<byte>(), Location: "/v4/redirected")
                : FakeResponse.Json(200, ValidSnapshot().ToJsonString())),
            async (server, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult result = await client.FetchAsync();
                Check(result.State == V4HubViewState.Unavailable && result.ErrorCode == "hub_http_302",
                    "redirect not followed, got " + result.State + " " + result.ErrorCode);
                Check(server.Requests.Length == 1 && server.Requests[0].Path == "/v4/snapshot",
                    "only original request observed");
            });
    }

    private static async Task TestOversize()
    {
        await WithServer(
            (request, _) =>
            {
                int limit = request.Path == "/v4/snapshot" ? V4HubClient.MaxSnapshotBytes : V4HubClient.MaxCatalogBytes;
                byte[] body = new byte[limit + 1];
                Array.Fill(body, (byte)' ');
                return Task.FromResult(new FakeResponse(200, body));
            },
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult snapshot = await client.FetchAsync();
                Check(snapshot.State == V4HubViewState.Incompatible && snapshot.Snapshot == null &&
                      snapshot.ErrorCode == "snapshot_too_large", "snapshot oversize, got " + snapshot.State + " " + snapshot.ErrorCode);
                V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
                Check(catalog.State == V4HubViewState.Incompatible && catalog.Catalog == null &&
                      catalog.ErrorCode == "catalog_too_large", "catalog oversize, got " + catalog.State + " " + catalog.ErrorCode);
            });

        // Content-Length larger than the limit is rejected before reading the body.
        await WithServer(
            (request, _) => Task.FromResult(new FakeResponse(
                200,
                Encoding.UTF8.GetBytes("{}"),
                DeclaredContentLength: (request.Path == "/v4/snapshot"
                    ? V4HubClient.MaxSnapshotBytes
                    : V4HubClient.MaxCatalogBytes) + 1L)),
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult snapshot = await client.FetchAsync();
                Check(snapshot.State == V4HubViewState.Incompatible && snapshot.ErrorCode == "snapshot_too_large",
                    "declared snapshot oversize");
                V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
                Check(catalog.State == V4HubViewState.Incompatible && catalog.ErrorCode == "catalog_too_large",
                    "declared catalog oversize");
            });
    }

    private static async Task TestExactLimits()
    {
        byte[] snapshotBody = PadTo(Encoding.UTF8.GetBytes(ValidSnapshot().ToJsonString()), V4HubClient.MaxSnapshotBytes);
        byte[] catalogBody = PadTo(Encoding.UTF8.GetBytes(ValidCatalog().ToJsonString()), V4HubClient.MaxCatalogBytes);
        await WithServer(
            (request, _) => Task.FromResult(new FakeResponse(
                200, request.Path == "/v4/snapshot" ? snapshotBody : catalogBody)),
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult snapshot = await client.FetchAsync();
                Check(snapshot.State == V4HubViewState.Ok && snapshot.Snapshot!.Providers.Count == 1,
                    "snapshot at exact limit accepted, got " + snapshot.State + " " + snapshot.ErrorCode);
                V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
                Check(catalog.State == V4HubViewState.Ok && catalog.Catalog!.SchemaVersion == 4,
                    "catalog at exact limit accepted, got " + catalog.State + " " + catalog.ErrorCode);
            });
    }

    private static async Task TestSnapshotTopLevelSchema()
    {
        await ExpectSnapshotIncompatible("version_3", SnapshotWith(s => s["schemaVersion"] = 3), "snapshot_schema_incompatible");
        await ExpectSnapshotRawIncompatible("version_float",
            ValidSnapshot().ToJsonString().Replace("\"schemaVersion\":4", "\"schemaVersion\":4.0", StringComparison.Ordinal),
            "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("extra_top_field", SnapshotWith(s => s["xaml"] = "<x/>"), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("missing_providers", SnapshotWith(s => s.Remove("providers")), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("missing_truncated", SnapshotWith(s => s.Remove("truncated")), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("negative_seq", SnapshotWith(s => s["seq"] = -1), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("bool_truncated", SnapshotWith(s => s["truncated"] = 1), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("providers_not_array", SnapshotWith(s => s["providers"] = new JsonObject()), "snapshot_schema_incompatible");
        await ExpectSnapshotRawIncompatible("empty_root_array", "[]", "snapshot_schema_incompatible");

        var tooManyProviders = ValidSnapshot();
        var providers = (JsonArray)tooManyProviders["providers"]!;
        JsonObject template = ((JsonObject)providers[0]!).DeepClone().AsObject();
        providers.Clear();
        for (int i = 0; i < 33; i++)
        {
            JsonObject copy = template.DeepClone().AsObject();
            copy["id"] = "p" + i.ToString(CultureInfo.InvariantCulture);
            providers.Add(copy);
        }
        await ExpectSnapshotIncompatible("too_many_providers", tooManyProviders, "snapshot_schema_incompatible");

        await ExpectSnapshotRawIncompatible("duplicate_key",
            "{\"schemaVersion\":4,\"seq\":0,\"providers\":[],\"truncated\":false,\"seq\":0}", "snapshot_invalid_json");
        await ExpectSnapshotRawIncompatible("trailing_comma",
            "{\"schemaVersion\":4,\"seq\":0,\"providers\":[],\"truncated\":false,}", "snapshot_invalid_json");
        await ExpectSnapshotRawIncompatible("bom", "\ufeff{\"schemaVersion\":4,\"seq\":0,\"providers\":[],\"truncated\":false}",
            "snapshot_invalid_json");
        string loneSurrogate = ValidSnapshot().ToJsonString().Replace(
            "\"automationName\":\"Fan duty\"", "\"automationName\":\"\\ud800\"", StringComparison.Ordinal);
        Check(loneSurrogate.Contains("\\ud800", StringComparison.Ordinal), "lone surrogate fixture");
        await ExpectSnapshotRawIncompatible("lone_surrogate_escape", loneSurrogate, "snapshot_invalid_json");

        await WithServer(
            (_, _) => Task.FromResult(new FakeResponse(200, new byte[] { (byte)'{', 0xff, (byte)'}' })),
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult result = await client.FetchAsync();
                Check(result.State == V4HubViewState.Incompatible && result.ErrorCode == "snapshot_invalid_json",
                    "invalid utf8, got " + result.State + " " + result.ErrorCode);
            });
    }

    private static async Task TestSnapshotProviderSchema()
    {
        await ExpectSnapshotIncompatible("provider_extra_field",
            SnapshotWith(s => ProviderAt(s)["url"] = "http://127.0.0.1:1"), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_missing_groups",
            SnapshotWith(s => ProviderAt(s).Remove("groups")), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_missing_online",
            SnapshotWith(s => ProviderAt(s).Remove("online")), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_bad_id",
            SnapshotWith(s => ProviderAt(s)["id"] = "Bad"), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_empty_title",
            SnapshotWith(s => ProviderAt(s)["title"] = ""), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_title_newline",
            SnapshotWith(s => ProviderAt(s)["title"] = "a\nb"), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_title_bidi",
            SnapshotWith(s => ProviderAt(s)["title"] = "a\u202eb"), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_order_out_of_range",
            SnapshotWith(s => ProviderAt(s)["order"] = 1001), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_online_not_bool",
            SnapshotWith(s => ProviderAt(s)["online"] = "yes"), "snapshot_schema_incompatible");
        await ExpectSnapshotIncompatible("provider_groups_not_array",
            SnapshotWith(s => ProviderAt(s)["groups"] = new JsonObject()), "snapshot_schema_incompatible");

        await ExpectSnapshotIncompatible("provider_duplicate_id", SnapshotWith(s =>
        {
            var providers = (JsonArray)s["providers"]!;
            JsonObject clone = ((JsonObject)providers[0]!).DeepClone().AsObject();
            clone["groups"] = new JsonArray();
            providers.Add(clone);
        }), "snapshot_schema_incompatible");

        await ExpectSnapshotIncompatible("too_many_groups_per_provider", SnapshotWith(s =>
        {
            var groups = (JsonArray)ProviderAt(s)["groups"]!;
            JsonObject baseGroup = ((JsonObject)groups[0]!).DeepClone().AsObject();
            groups.Clear();
            for (int i = 0; i < 17; i++)
            {
                JsonObject copy = baseGroup.DeepClone().AsObject();
                copy["id"] = "g" + i.ToString(CultureInfo.InvariantCulture);
                groups.Add(copy);
            }
        }), "snapshot_schema_incompatible");
    }

    private static async Task TestSnapshotGroupItemProps()
    {
        await ExpectSnapshotIncompatible("group_unknown_field",
            SnapshotWith(s => GroupAt(s)["xaml"] = "<x/>"), "snapshot_invalid_group_unknown_field");
        await ExpectSnapshotIncompatible("group_missing_title",
            SnapshotWith(s => GroupAt(s).Remove("title")), "snapshot_invalid_group_missing_field");
        await ExpectSnapshotIncompatible("group_duplicate_id", SnapshotWith(s =>
        {
            var groups = (JsonArray)ProviderAt(s)["groups"]!;
            JsonObject clone = ((JsonObject)groups[0]!).DeepClone().AsObject();
            groups.Add(clone);
        }), "snapshot_invalid_group_duplicate_id");
        await ExpectSnapshotIncompatible("item_unknown_field",
            SnapshotWith(s => ItemAt(s)["url"] = "http://x"), "snapshot_invalid_group_unknown_field");
        await ExpectSnapshotIncompatible("item_missing_kind",
            SnapshotWith(s => ItemAt(s).Remove("kind")), "snapshot_invalid_group_missing_field");
        await ExpectSnapshotIncompatible("item_bad_state_rev",
            SnapshotWith(s => ItemAt(s)["stateRev"] = -1), "snapshot_invalid_group_invalid_number");
        await ExpectSnapshotRawIncompatible("item_state_rev_float",
            SnapshotWithRawReplace("\"stateRev\":7", "\"stateRev\":7.0"), "snapshot_invalid_group_invalid_number");
        await ExpectSnapshotIncompatible("props_unknown_field",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["props"]!)["style"] = "x"), "snapshot_invalid_group_unknown_field");
        await ExpectSnapshotIncompatible("props_missing_slider_field",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["props"]!).Remove("step")), "snapshot_invalid_group_missing_field");
        await ExpectSnapshotIncompatible("props_bad_slider_value",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["props"]!)["value"] = 42), "snapshot_invalid_group_not_quantized");
        await ExpectSnapshotIncompatible("props_bad_glyph",
            SnapshotWith(s => ((JsonObject)ItemAt(s, 0, 1)["props"]!)["glyph"] = "C:\\font.ttf"),
            "snapshot_invalid_group_invalid_glyph");
        await ExpectSnapshotIncompatible("template_unknown",
            SnapshotWith(s => GroupAt(s)["template"] = "v4.unknown"), "snapshot_invalid_group_unknown_template");
        await ExpectSnapshotIncompatible("item_wrong_kind_for_slot", SnapshotWith(s =>
        {
            JsonObject item = ItemAt(s);
            item["kind"] = "v4.state_button";
            item["props"] = new JsonObject
            {
                ["label"] = "X",
                ["checked"] = false,
                ["busy"] = false,
                ["enabled"] = true,
            };
        }), "snapshot_invalid_group_invalid_kind");
        await ExpectSnapshotIncompatible("truncated_missing_required_item",
            SnapshotWith(s => ((JsonArray)GroupAt(s, 0)["items"]!).RemoveAt(0)), "snapshot_invalid_group_missing_slot");
    }

    private static async Task TestCatalogIncompatible()
    {
        await ExpectCatalogIncompatible("version_3", CatalogWith(c => c["schemaVersion"] = 3),
            "catalog_schema_incompatible");
        await ExpectCatalogIncompatible("extra_field", CatalogWith(c => c["xaml"] = "<x/>"), "catalog_invalid");
        await ExpectCatalogRawIncompatible("invalid_json", "{not-json", "catalog_invalid");
        await ExpectCatalogIncompatible("unknown_primitive", CatalogWith(c =>
            ((JsonObject)c["primitives"]!)["v4.evil"] = new JsonObject { ["kernel"] = "evil" }), "catalog_invalid");
        await ExpectCatalogIncompatible("unknown_template", CatalogWith(c =>
            ((JsonObject)c["templates"]!)["v4.evil"] = new JsonObject { ["slots"] = new JsonArray() }), "catalog_invalid");
    }

    private static async Task TestPendingValidation()
    {
        async Task PendingFail(string label, JsonObject snapshot, string expected = "snapshot_invalid_pending")
            => await ExpectSnapshotIncompatible(label, snapshot, expected);

        await PendingFail("pending_null",
            SnapshotWith(s => ItemAt(s)["pending"] = null));
        await PendingFail("pending_array",
            SnapshotWith(s => ItemAt(s)["pending"] = new JsonArray()));
        await PendingFail("pending_unknown_field",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["script"] = "x"));
        await PendingFail("pending_missing_desired",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!).Remove("desired")));
        await PendingFail("pending_missing_deadline",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!).Remove("deadline")));
        await PendingFail("pending_bad_opid",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["opId"] = "bad id"));
        await PendingFail("pending_bad_type",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["type"] = "click"));
        await PendingFail("pending_type_not_string",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["type"] = 1));
        await PendingFail("pending_deadline_string",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["deadline"] = "10"));
        await PendingFail("pending_commit_desired_out_of_range",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["desired"] = 105));
        await PendingFail("pending_commit_desired_not_quantized",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["desired"] = 42));
        await PendingFail("pending_commit_desired_string",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["pending"]!)["desired"] = "45"));
        await PendingFail("pending_toggle_desired_number",
            SnapshotWith(s => ((JsonObject)ItemAt(s, 0, 1)["pending"]!)["desired"] = 1));
        await PendingFail("pending_toggle_on_button", SnapshotWithSingleGroup(ButtonPendingGroup()));
        await PendingFail("pending_toggle_on_trailing_click", SnapshotWithSingleGroup(TrailingClickPendingGroup()));
        await PendingFail("pending_commit_on_state_button", SnapshotWithSingleGroup(StateCommitPendingGroup()));
        await PendingFail("pending_commit_on_button", SnapshotWithSingleGroup(ButtonCommitPendingGroup()));
        await ExpectSnapshotRawIncompatible("pending_commit_deadline_overflow",
            SnapshotWith(s => { }).ToJsonString().Replace("\"deadline\":1000.5", "\"deadline\":1e400", StringComparison.Ordinal),
            "snapshot_invalid_pending");
    }

    private static async Task TestPendingCannotBypassProps()
    {
        await ExpectSnapshotIncompatible("pending_with_bad_props",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["props"]!)["style"] = "x"),
            "snapshot_invalid_group_unknown_field");
        await ExpectSnapshotIncompatible("pending_with_bad_props_value",
            SnapshotWith(s => ((JsonObject)ItemAt(s)["props"]!)["value"] = 42),
            "snapshot_invalid_group_not_quantized");
        await ExpectSnapshotIncompatible("pending_with_unknown_item_field",
            SnapshotWith(s => ItemAt(s)["url"] = "http://x"),
            "snapshot_invalid_group_unknown_field");
    }

    private static async Task TestTokenConfidentiality()
    {
        await WithServer(
            (request, _) => Task.FromResult(request.Path == "/v4/snapshot"
                ? FakeResponse.Json(200, ValidSnapshot().ToJsonString())
                : FakeResponse.Json(401, "{\"error\":{\"code\":\"unauthorized\"}}")),
            async (server, hubPath) =>
            {
                var original = Console.Out;
                var captured = new StringWriter();
                V4HubPollResult ok;
                V4CatalogFetchResult unauthorized;
                string serialized;
                string resultText;
                try
                {
                    Console.SetOut(captured);
                    using var client = new V4HubClient(hubPath);
                    ok = await client.FetchAsync();
                    serialized = JsonSerializer.Serialize(ok);
                    resultText = ok.ToString() ?? "";
                    foreach (PropertyInfo property in typeof(V4HubClient).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        object? value = property.GetValue(client);
                        Check(!(value is string text && (text.Contains(ReadToken) || text.Contains(WriteToken))),
                            "public client property leaks token");
                    }
                    unauthorized = await client.FetchCatalogAsync();
                }
                finally
                {
                    Console.SetOut(original);
                }

                Check(ok.State == V4HubViewState.Ok, "token test ok state");
                Check(unauthorized.State == V4HubViewState.Unauthorized, "token test unauthorized state");
                string log = captured.ToString();
                Check(!log.Contains(ReadToken), "readToken must not be logged to console");
                Check(!log.Contains(WriteToken), "writeToken must not be logged to console");
                Check(!serialized.Contains(ReadToken) && !serialized.Contains(WriteToken), "serialized result must not contain tokens");
                Check(!resultText.Contains(ReadToken) && !resultText.Contains(WriteToken), "result text must not contain tokens");
                Check(!serialized.Contains(hubPath), "serialized result must not contain discovery path");
                Check(!(unauthorized.ToString() ?? "").Contains(hubPath), "error result must not contain discovery path");
                Check(!(unauthorized.ErrorCode ?? "").Contains(hubPath), "error code must not contain discovery path");
                Check(server.Requests.Length == 2, "two requests made");
                Check(server.Requests.All(r => r.Headers.Values.All(v => !v.Contains(WriteToken))), "write token never sent");
                Check(server.Requests.All(r => r.Headers.TryGetValue("Authorization", out string? a) && a == "Bearer " + ReadToken),
                    "only readToken sent");
            });
    }

    // ------------------------------------------------------------------ live Hub
    private static async Task RunLiveAsync(string hubPath)
    {
        using var client = new V4HubClient(hubPath);
        V4CatalogFetchResult catalog = await client.FetchCatalogAsync();
        Check(catalog.State == V4HubViewState.Ok && catalog.Catalog != null,
            "live catalog failed: " + catalog.State + " " + catalog.ErrorCode);
        Check(catalog.Catalog!.SchemaVersion == 4, "live catalog schema");
        V4HubPollResult result = await client.FetchAsync();
        Check(result.State == V4HubViewState.Ok && result.Snapshot != null,
            "live snapshot failed: " + result.State + " " + result.ErrorCode);
        V4SnapshotView snapshot = result.Snapshot!;
        Check(snapshot.SchemaVersion == 4, "live snapshot schema");
        V4ProviderView provider = snapshot.Providers.Single(p => p.Id == "live");
        Check(provider.Title == "Live Provider" && provider.Order == 7 && provider.Online, "live provider fields");
        V4GroupView group = provider.Groups.Single(g => g.Id == "fan");
        V4ItemView wifi = group.Items.Single(i => i.Id == "wifi");
        Check(wifi.Pending != null && wifi.Pending.Type == "toggle" && wifi.Pending.OpId == "live:1" &&
              wifi.Pending.DesiredToggle == true, "live toggle pending");
        Check(wifi.Props.Checked == false && wifi.Props.Label == "WiFi", "live state button props");
        V4ItemView duty = group.Items.Single(i => i.Id == "duty");
        Check(duty.Pending != null && duty.Pending.Type == "commit" && duty.Pending.OpId == "live:2" &&
              duty.Pending.DesiredValue == 55, "live commit pending");
        Check(duty.Props.Value == 40 && duty.Props.Min == 0 && duty.Props.Max == 100 &&
              duty.Props.Step == 5 && duty.Props.Unit == "%", "live slider props");
        Console.WriteLine(
            $"LIVE PASS: catalog={catalog.Catalog.CatalogVersion} templates={catalog.Catalog.Templates.Count} " +
            $"providers={snapshot.Providers.Count} seq={snapshot.Seq} truncated={snapshot.Truncated}");
    }

    // ------------------------------------------------------------------ snapshot/catalog scenarios
    private static async Task ExpectSnapshotIncompatible(string label, JsonObject snapshot, string expectedCode)
    {
        await ExpectSnapshotRawIncompatible(label, snapshot.ToJsonString(), expectedCode);
    }

    private static async Task ExpectSnapshotRawIncompatible(string label, string raw, string expectedCode)
    {
        await WithServer(
            (_, _) => Task.FromResult(FakeResponse.Json(200, raw)),
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4HubPollResult result = await client.FetchAsync();
                Check(result.State == V4HubViewState.Incompatible,
                    label + ": expected Incompatible, got " + result.State + " " + result.ErrorCode);
                Check(result.Snapshot == null, label + ": snapshot must be null");
                Check(result.ErrorCode == expectedCode,
                    label + ": expected " + expectedCode + ", got " + result.ErrorCode);
            });
    }

    private static async Task ExpectCatalogIncompatible(string label, JsonObject catalog, string expectedCode)
    {
        await ExpectCatalogRawIncompatible(label, catalog.ToJsonString(), expectedCode);
    }

    private static async Task ExpectCatalogRawIncompatible(string label, string raw, string expectedCode)
    {
        await WithServer(
            (_, _) => Task.FromResult(FakeResponse.Json(200, raw)),
            async (_, hubPath) =>
            {
                using var client = new V4HubClient(hubPath);
                V4CatalogFetchResult result = await client.FetchCatalogAsync();
                Check(result.State == V4HubViewState.Incompatible,
                    label + ": expected Incompatible, got " + result.State + " " + result.ErrorCode);
                Check(result.Catalog == null, label + ": catalog must be null");
                Check(result.ErrorCode == expectedCode,
                    label + ": expected " + expectedCode + ", got " + result.ErrorCode);
            });
    }

    // ------------------------------------------------------------------ fixture builders
    private static JsonObject ValidSnapshot()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 4,
            ["seq"] = 17,
            ["providers"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "fan",
                    ["title"] = "风扇",
                    ["order"] = 5,
                    ["online"] = true,
                    ["groups"] = new JsonArray(FanGroup(), PresetsGroup()),
                }),
            ["truncated"] = true,
        };
    }

    private static JsonObject SnapshotWith(Action<JsonObject> mutate)
    {
        JsonObject snapshot = ValidSnapshot();
        mutate(snapshot);
        return snapshot;
    }

    private static string SnapshotWithRawReplace(string oldText, string newText)
    {
        string raw = ValidSnapshot().ToJsonString();
        Check(raw.Contains(oldText, StringComparison.Ordinal), "fixture must contain " + oldText);
        return raw.Replace(oldText, newText, StringComparison.Ordinal);
    }

    private static JsonObject FanGroup()
    {
        var slider = SliderItem("duty", "main", stateRev: 7);
        slider["pending"] = CommitPending("op:commit-1", 45, 1000.5);

        var trailing = new JsonObject
        {
            ["id"] = "boost",
            ["slot"] = "trail",
            ["kind"] = "v4.slider_trailing_button",
            ["stateRev"] = 3,
            ["props"] = new JsonObject
            {
                ["mode"] = "toggle",
                ["checked"] = false,
                ["glyph"] = "\ue777",
                ["enabled"] = true,
            },
        };
        trailing["pending"] = TogglePending("op:toggle-1", true, 1001.5);

        var spacer = new JsonObject
        {
            ["id"] = "gap",
            ["slot"] = "spacer",
            ["kind"] = "v4.spacer",
            ["stateRev"] = 1,
            ["props"] = new JsonObject
            {
                ["width"] = 0,
                ["grow"] = true,
            },
        };

        return new JsonObject
        {
            ["id"] = "fan",
            ["title"] = "Fan",
            ["template"] = "v4.slider_row",
            ["items"] = new JsonArray(slider, trailing, spacer),
        };
    }

    private static JsonObject PresetsGroup()
    {
        var button = new JsonObject
        {
            ["id"] = "reset",
            ["slot"] = "action",
            ["kind"] = "v4.button",
            ["stateRev"] = 2,
            ["ackOpId"] = "op:ack-9",
            ["props"] = new JsonObject
            {
                ["label"] = "Reset",
                ["glyph"] = "\ue777",
                ["variant"] = "subtle",
                ["status"] = "ok",
                ["enabled"] = true,
            },
        };
        return new JsonObject
        {
            ["id"] = "presets",
            ["title"] = "Presets",
            ["template"] = "v4.action_tile",
            ["items"] = new JsonArray(button),
        };
    }

    private static JsonObject SliderItem(string id = "duty", string slot = "main", long stateRev = 1)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = "v4.slider",
            ["stateRev"] = stateRev,
            ["props"] = new JsonObject
            {
                ["visible"] = true,
                ["enabled"] = true,
                ["busy"] = false,
                ["min"] = 0,
                ["max"] = 100,
                ["step"] = 5,
                ["value"] = 40,
                ["unit"] = "%",
                ["showValue"] = true,
                ["automationName"] = "Fan duty",
            },
        };
    }

    private static JsonObject TogglePending(string opId, bool desired, double deadline) => new()
    {
        ["opId"] = opId,
        ["type"] = "toggle",
        ["desired"] = desired,
        ["deadline"] = deadline,
    };

    private static JsonObject CommitPending(string opId, double desired, double deadline) => new()
    {
        ["opId"] = opId,
        ["type"] = "commit",
        ["desired"] = desired,
        ["deadline"] = deadline,
    };

    private static JsonObject SnapshotWithSingleGroup(JsonObject group)
    {
        return new JsonObject
        {
            ["schemaVersion"] = 4,
            ["seq"] = 1,
            ["providers"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "p1",
                    ["title"] = "Provider",
                    ["order"] = 0,
                    ["online"] = true,
                    ["groups"] = new JsonArray(group),
                }),
            ["truncated"] = false,
        };
    }

    private static JsonObject ButtonPendingGroup()
    {
        var button = new JsonObject
        {
            ["id"] = "go",
            ["slot"] = "action",
            ["kind"] = "v4.button",
            ["stateRev"] = 1,
            ["props"] = new JsonObject { ["label"] = "Go" },
        };
        button["pending"] = TogglePending("op:1", true, 10.0);
        return new JsonObject
        {
            ["id"] = "actions",
            ["title"] = "Actions",
            ["template"] = "v4.action_tile",
            ["items"] = new JsonArray(button),
        };
    }

    private static JsonObject ButtonCommitPendingGroup()
    {
        var button = new JsonObject
        {
            ["id"] = "go",
            ["slot"] = "action",
            ["kind"] = "v4.button",
            ["stateRev"] = 1,
            ["props"] = new JsonObject { ["label"] = "Go" },
        };
        button["pending"] = CommitPending("op:1", 45, 10.0);
        return new JsonObject
        {
            ["id"] = "actions",
            ["title"] = "Actions",
            ["template"] = "v4.action_tile",
            ["items"] = new JsonArray(button),
        };
    }

    private static JsonObject TrailingClickPendingGroup()
    {
        var trailing = new JsonObject
        {
            ["id"] = "go",
            ["slot"] = "trail",
            ["kind"] = "v4.slider_trailing_button",
            ["stateRev"] = 1,
            ["props"] = new JsonObject { ["mode"] = "click", ["glyph"] = "\ue777" },
        };
        trailing["pending"] = TogglePending("op:1", true, 10.0);
        return new JsonObject
        {
            ["id"] = "fan",
            ["title"] = "Fan",
            ["template"] = "v4.slider_row",
            ["items"] = new JsonArray(SliderItem(), trailing),
        };
    }

    private static JsonObject StateCommitPendingGroup()
    {
        var slider = SliderItem();
        var state = new JsonObject
        {
            ["id"] = "wifi",
            ["slot"] = "state",
            ["kind"] = "v4.state_button",
            ["stateRev"] = 1,
            ["props"] = new JsonObject
            {
                ["label"] = "WiFi",
                ["checked"] = false,
                ["enabled"] = true,
                ["busy"] = false,
            },
        };
        state["pending"] = CommitPending("op:1", 45, 10.0);
        return new JsonObject
        {
            ["id"] = "fan",
            ["title"] = "Fan",
            ["template"] = "v4.slider_with_state",
            ["items"] = new JsonArray(slider, state),
        };
    }

    private static JsonObject ValidCatalog()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 4,
            ["catalogVersion"] = "2026.12.27.1",
            ["primitives"] = new JsonObject
            {
                ["v4.button"] = Kernel("button"),
                ["v4.state_button"] = Kernel("state_button"),
                ["v4.split_state_button"] = Kernel("split_state_button"),
                ["v4.icon"] = Kernel("icon"),
                ["v4.text"] = Kernel("text"),
                ["v4.slider"] = Kernel("slider"),
                ["v4.slider_trailing_button"] = Kernel("slider_trailing_button"),
                ["v4.spacer"] = Kernel("spacer"),
            },
            ["templates"] = new JsonObject
            {
                ["v4.slider_row"] = TemplateNode(
                    ("main", true, new[] { "v4.slider" }),
                    ("lead", false, new[] { "v4.icon" }),
                    ("trail", false, new[] { "v4.slider_trailing_button" }),
                    ("value", false, new[] { "v4.text" }),
                    ("spacer", false, new[] { "v4.spacer" })),
                ["v4.slider_with_state"] = TemplateNode(
                    ("main", true, new[] { "v4.slider" }),
                    ("state", true, new[] { "v4.state_button" }),
                    ("lead", false, new[] { "v4.icon" }),
                    ("value", false, new[] { "v4.text" }),
                    ("spacer", false, new[] { "v4.spacer" })),
                ["v4.action_tile"] = TemplateNode(
                    ("action", true, new[] { "v4.button", "v4.state_button" }),
                    ("badge", false, new[] { "v4.icon" }),
                    ("label", false, new[] { "v4.text" }),
                    ("spacer", false, new[] { "v4.spacer" })),
                ["v4.split_tile"] = TemplateNode(
                    ("action", true, new[] { "v4.split_state_button" }),
                    ("badge", false, new[] { "v4.icon" }),
                    ("label", false, new[] { "v4.text" }),
                    ("spacer", false, new[] { "v4.spacer" })),
                ["v4.info_row"] = TemplateNode(
                    ("lead", true, new[] { "v4.icon" }),
                    ("text", true, new[] { "v4.text" }),
                    ("action", false, new[] { "v4.button" }),
                    ("spacer", false, new[] { "v4.spacer" })),
            },
        };
    }

    private static JsonObject CatalogWith(Action<JsonObject> mutate)
    {
        JsonObject catalog = ValidCatalog();
        mutate(catalog);
        return catalog;
    }

    private static JsonObject Kernel(string kernel) => new() { ["kernel"] = kernel };

    private static JsonObject TemplateNode(params (string slot, bool required, string[] primitives)[] slots)
    {
        var array = new JsonArray();
        foreach (var (slot, required, primitives) in slots)
            array.Add(Slot(slot, required, primitives));
        return new JsonObject { ["slots"] = array };
    }

    private static JsonObject Slot(string slot, bool required, params string[] primitives)
    {
        var array = new JsonArray();
        foreach (string primitive in primitives)
            array.Add(primitive);
        return new JsonObject
        {
            ["slot"] = slot,
            ["primitive"] = array,
            ["required"] = required,
        };
    }

    private static JsonObject ProviderAt(JsonObject snapshot, int index = 0) =>
        (JsonObject)((JsonArray)snapshot["providers"]!)[index]!;

    private static JsonObject GroupAt(JsonObject snapshot, int providerIndex = 0, int groupIndex = 0) =>
        (JsonObject)((JsonArray)ProviderAt(snapshot, providerIndex)["groups"]!)[groupIndex]!;

    private static JsonObject ItemAt(JsonObject snapshot, int groupIndex = 0, int itemIndex = 0) =>
        (JsonObject)((JsonArray)GroupAt(snapshot, 0, groupIndex)["items"]!)[itemIndex]!;

    // ------------------------------------------------------------------ discovery helpers
    private static string WriteDiscovery(string directory, string json)
    {
        string path = Path.Combine(directory, "hub.json");
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(json));
        return path;
    }

    private static string WriteGoodDiscovery(string directory, int port, bool includeWriteToken = true)
    {
        var doc = new JsonObject
        {
            ["api"] = 2,
            ["proto"] = "wcb/2",
            ["hubInstanceId"] = "0123456789abcdef0123456789abcdef",
            ["url"] = $"http://127.0.0.1:{port}",
            ["port"] = port,
            ["readToken"] = ReadToken,
            ["pid"] = 4321,
            ["leaseTtlSec"] = 1.0,
            ["schemaVersion"] = 4,
            ["futureField"] = "ignored-by-client",
        };
        if (includeWriteToken)
            doc["token"] = WriteToken;
        return WriteDiscovery(directory, doc.ToJsonString());
    }

    private static async Task WithServer(
        Func<CapturedRequest, CancellationToken, Task<FakeResponse>> handler,
        Func<FakeHubServer, string, Task> body)
    {
        string dir = NewTempDir("srv");
        await using var server = new FakeHubServer(handler);
        try
        {
            string hubPath = WriteGoodDiscovery(dir, server.Port);
            await body(server, hubPath);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static string NewTempDir(string label)
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "wcb-v4-client-tests",
            label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // best effort cleanup of test temp files
        }
    }

    private static byte[] PadTo(byte[] source, int length)
    {
        Check(source.Length <= length, "fixture larger than limit");
        byte[] result = new byte[length];
        Buffer.BlockCopy(source, 0, result, 0, source.Length);
        for (int i = source.Length; i < length; i++) result[i] = (byte)' ';
        return result;
    }

    // ------------------------------------------------------------------ assertions
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

// ---------------------------------------------------------------------- fake loopback Hub
internal sealed class CapturedRequest
{
    public string Method { get; init; } = "";
    public string Path { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record FakeResponse(
    int Status,
    byte[] Body,
    string? Location = null,
    long? DeclaredContentLength = null)
{
    public static FakeResponse Json(int status, string json) =>
        new(status, Encoding.UTF8.GetBytes(json));
}

internal sealed class FakeHubServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<CapturedRequest, CancellationToken, Task<FakeResponse>> _handler;
    private readonly Task _acceptLoop;
    private readonly ConcurrentQueue<CapturedRequest> _requests = new();

    public FakeHubServer(Func<CapturedRequest, CancellationToken, Task<FakeResponse>> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public CapturedRequest[] Requests => _requests.ToArray();

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                CapturedRequest? request = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                if (request == null) return;
                _requests.Enqueue(request);

                FakeResponse response;
                try
                {
                    response = await _handler(request, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    response = FakeResponse.Json(500, "{\"error\":{\"code\":\"test_handler_error\"}}");
                }
                if (_cts.IsCancellationRequested) return;
                await WriteResponseAsync(stream, response, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // client aborts (for example on an oversize response) are expected in tests
            }
        }
    }

    private static async Task<CapturedRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        using var received = new MemoryStream();
        int headerEnd = -1;
        while (received.Length < 64 * 1024)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read <= 0) break;
            received.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(received.GetBuffer(), (int)received.Length);
            if (headerEnd >= 0) break;
        }
        if (headerEnd < 0) return null;

        string headerText = Encoding.ASCII.GetString(received.GetBuffer(), 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        string[] requestLine = lines[0].Split(' ', 3);
        if (requestLine.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        return new CapturedRequest
        {
            Method = requestLine[0],
            Path = requestLine[1],
            Headers = headers,
        };
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i + 3 < length; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, FakeResponse response, CancellationToken ct)
    {
        long contentLength = response.DeclaredContentLength ?? response.Body.Length;
        var builder = new StringBuilder();
        builder.Append("HTTP/1.1 ").Append(response.Status.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(ReasonPhrase(response.Status)).Append("\r\n");
        builder.Append("Content-Type: application/json; charset=utf-8\r\n");
        builder.Append("Content-Length: ").Append(contentLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (response.Location != null)
            builder.Append("Location: ").Append(response.Location).Append("\r\n");
        builder.Append("Cache-Control: no-store\r\n");
        builder.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(builder.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        if (response.Body.Length > 0)
            await stream.WriteAsync(response.Body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        302 => "Found",
        401 => "Unauthorized",
        403 => "Forbidden",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Status",
    };

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _listener.Stop();
        }
        catch
        {
            // listener already stopped
        }
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch
        {
            // accept loop cancellation
        }
        _cts.Dispose();
    }
}
