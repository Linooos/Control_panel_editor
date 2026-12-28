using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Host;
using WinControlBar.Hub.Core.Json;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace HubNativeTests;

internal static class Program
{
    private static int _checks;
    private static int _failures;

    private static int Main()
    {
        RunCommandLineTests();
        RunNativeConsolePlanTests();
        RunStrictJsonTests();
        RunDiscoveryModelTests();
        RunDeploymentValidatorTests();
        RunProviderPatchPolicyTests();

        Console.WriteLine($"{( _failures == 0 ? "PASS" : "FAIL")}: {_checks} checks, {_failures} failure(s)");
        return _failures == 0 ? 0 : 1;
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

    private static byte[] U(string text) => Encoding.UTF8.GetBytes(text);

    private static HubApiException ExpectHubError(Action action, string name)
    {
        _checks++;
        try
        {
            action();
        }
        catch (HubApiException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            _failures++;
            Console.Error.WriteLine($"FAIL: {name} (unexpected {ex.GetType().Name}: {ex.Message})");
            return new HubApiException(0, "test_exception", ex.Message);
        }
        _failures++;
        Console.Error.WriteLine($"FAIL: {name} (no HubApiException)");
        return new HubApiException(0, "test_no_exception", "no exception");
    }

    private static void ExpectCode(Action action, int status, string code, string name, string? path = null)
    {
        HubApiException ex = ExpectHubError(action, name);
        Equal(ex.Status, status, name + " status");
        Equal(ex.Code, code, name + " code");
        if (path is not null)
            Equal(ex.Path, path, name + " path");
    }

    private static void RunCommandLineTests()
    {
        HubCommandLineResult defaults = HubCommandLine.Parse(Array.Empty<string>());
        Equal(defaults.Kind, HubCommandLineKind.Run, "defaults kind");
        HubOptions? opt = defaults.Options;
        Check(opt is not null, "defaults options present");
        if (opt is null) return;
        Check(opt.StateDir.EndsWith(Path.Combine("WinControlBarDeck", "v2"), StringComparison.Ordinal),
            "default state dir ends WinControlBarDeck/v2");
        Equal(opt.Port, 0, "default port");
        Equal(opt.LeaseTtlSec, 6.0, "default lease ttl");
        Check(!opt.NoBridge && !opt.LegacyProviderPublish && !opt.NoLogFile && !opt.NoHook && !opt.Background,
            "default flags off");
        Check(opt.EffectiveLogFile == Path.Combine(opt.StateDir, "hub.log"), "default log path");

        string temp = Path.Combine(Path.GetTempPath(), "wcb-native-tests-state");
        HubCommandLineResult explicitArgs = HubCommandLine.Parse(new[]
        {
            "--state-dir", temp,
            "--port=18765",
            "--lease-ttl", "7.5",
            "--catalog-file", Path.Combine(temp, "legacy-catalog.json"),
            "--v4-catalog-file", Path.Combine(temp, "v4-catalog.json"),
            "--log-file", Path.Combine(temp, "custom.log"),
            "--hook-dll", Path.Combine(temp, "Hook.dll"),
            "--no-bridge",
            "--legacy-provider-publish",
            "--no-hook",
            "--background",
        });
        Equal(explicitArgs.Kind, HubCommandLineKind.Run, "explicit args kind");
        opt = explicitArgs.Options;
        Check(opt is not null, "explicit options present");
        if (opt is not null)
        {
            Equal(opt.StateDir, Path.GetFullPath(temp), "state dir full path");
            Equal(opt.Port, 18765, "explicit port");
            Equal(opt.LeaseTtlSec, 7.5, "explicit lease ttl");
            Check(opt.NoBridge && opt.LegacyProviderPublish && opt.NoHook && opt.Background, "explicit flags");
            Equal(opt.EffectiveLogFile, Path.GetFullPath(Path.Combine(temp, "custom.log")), "explicit log path");
            Equal(opt.CatalogFile, Path.GetFullPath(Path.Combine(temp, "legacy-catalog.json")), "legacy catalog path");
            Equal(opt.V4CatalogFile, Path.GetFullPath(Path.Combine(temp, "v4-catalog.json")), "v4 catalog path");
            Equal(opt.HookDll, Path.GetFullPath(Path.Combine(temp, "Hook.dll")), "hook dll path");
        }

        HubCommandLineResult noLog = HubCommandLine.Parse(new[] { "--no-log-file" });
        Equal(noLog.Kind, HubCommandLineKind.Run, "no-log-file kind");
        Check(noLog.Options?.EffectiveLogFile is null, "no-log-file disables log");

        Equal(HubCommandLine.Parse(new[] { "--help" }).Kind, HubCommandLineKind.Help, "help kind");
        Equal(HubCommandLine.Parse(new[] { "-h" }).Kind, HubCommandLineKind.Help, "short help kind");
        Equal(HubCommandLine.Parse(new[] { "--version" }).Kind, HubCommandLineKind.Version, "version kind");

        Check(HubCommandLine.Parse(new[] { "--port", "65536" }).Kind == HubCommandLineKind.Error, "port too high rejected");
        Check(HubCommandLine.Parse(new[] { "--port", "-1" }).Kind == HubCommandLineKind.Error, "negative port rejected");
        Check(HubCommandLine.Parse(new[] { "--port", "abc" }).Kind == HubCommandLineKind.Error, "non-numeric port rejected");
        Check(HubCommandLine.Parse(new[] { "--lease-ttl", "0.4" }).Kind == HubCommandLineKind.Error, "lease ttl low rejected");
        Check(HubCommandLine.Parse(new[] { "--lease-ttl", "301" }).Kind == HubCommandLineKind.Error, "lease ttl high rejected");
        Check(HubCommandLine.Parse(new[] { "--lease-ttl", "NaN" }).Kind == HubCommandLineKind.Error, "lease ttl finite required");
        Check(HubCommandLine.Parse(new[] { "--unknown" }).Kind == HubCommandLineKind.Error, "unknown flag rejected");
        Check(HubCommandLine.Parse(new[] { "positional" }).Kind == HubCommandLineKind.Error, "positional rejected");
        Check(HubCommandLine.Parse(new[] { "--no-bridge=1" }).Kind == HubCommandLineKind.Error, "flag value rejected");
        Check(HubCommandLine.Parse(new[] { "--state-dir" }).Kind == HubCommandLineKind.Error, "missing value rejected");
        Check(HubCommandLine.Parse(new[] { "--no-log-file", "--log-file", "x.log" }).Kind == HubCommandLineKind.Error,
            "log conflict rejected");
    }

    private static void RunNativeConsolePlanTests()
    {
        NativeConsole.PreparePlan background = NativeConsole.Plan(
            background: true,
            alreadyAttached: false,
            stdoutRedirected: false,
            stderrRedirected: false);
        Check(!background.Attach && !background.BindOutput && !background.BindError,
            "WinExe background never attaches or binds console");

        NativeConsole.PreparePlan backgroundNoConsole = NativeConsole.Plan(
            background: true,
            alreadyAttached: true,
            stdoutRedirected: true,
            stderrRedirected: true);
        Check(!backgroundNoConsole.Attach && !backgroundNoConsole.BindOutput && !backgroundNoConsole.BindError,
            "WinExe background never rebinds redirected or attached streams");

        NativeConsole.PreparePlan redirected = NativeConsole.Plan(
            background: false,
            alreadyAttached: false,
            stdoutRedirected: true,
            stderrRedirected: true);
        Check(redirected.Attach && !redirected.BindOutput && !redirected.BindError,
            "WinExe redirected foreground keeps both pipes and may attach for console control events");

        NativeConsole.PreparePlan interactive = NativeConsole.Plan(
            background: false,
            alreadyAttached: false,
            stdoutRedirected: false,
            stderrRedirected: false);
        Check(interactive.Attach && interactive.BindOutput && interactive.BindError,
            "WinExe interactive foreground attaches parent console and binds both outputs");

        NativeConsole.PreparePlan split = NativeConsole.Plan(
            background: false,
            alreadyAttached: false,
            stdoutRedirected: true,
            stderrRedirected: false);
        Check(split.Attach && !split.BindOutput && split.BindError,
            "WinExe split redirection preserves stdout pipe and binds stderr");

        NativeConsole.PreparePlan attached = NativeConsole.Plan(
            background: false,
            alreadyAttached: true,
            stdoutRedirected: false,
            stderrRedirected: false);
        Check(!attached.Attach && attached.BindOutput && attached.BindError,
            "WinExe already-attached foreground skips duplicate attach");
    }

    private static void RunStrictJsonTests()
    {
        using (JsonDocument doc = StrictJson.Parse(U("""{"a":1,"b":[true,false,null,"x"],"c":{"d":-1.5e2}}""")))
        {
            Equal(doc.RootElement.GetProperty("a").GetInt32(), 1, "strict json number");
            Equal(doc.RootElement.GetProperty("b")[3].GetString(), "x", "strict json string");
        }

        ExpectCode(() => StrictJson.Validate(U("""{"a":1,"a":2}""")), 422, "duplicate_key", "duplicate key");
        ExpectCode(() => StrictJson.Validate(U("""{"a":1,"\u0061":2}""")), 422, "duplicate_key", "escaped duplicate key");
        ExpectCode(() => StrictJson.Validate(U("""{"outer":{"x":1,"x":2}}""")), 422, "duplicate_key", "nested duplicate key");
        ExpectCode(() => StrictJson.Validate(U("""{"x":NaN}""")), 422, "non_finite_number", "NaN rejected");
        ExpectCode(() => StrictJson.Validate(U("""{"x":Infinity}""")), 422, "non_finite_number", "Infinity rejected");
        ExpectCode(() => StrictJson.Validate(U("""{"x":-Infinity}""")), 422, "non_finite_number", "-Infinity rejected");
        ExpectCode(() => StrictJson.Validate(U("""{"x":1,}""")), 422, "invalid_json", "trailing comma rejected");
        ExpectCode(() => StrictJson.Validate(U("""{"x":1} trailing""")), 422, "invalid_json", "trailing data rejected");
        ExpectCode(() => StrictJson.Validate(U("""{"x":01}""")), 422, "invalid_json", "leading zero rejected");
        ExpectCode(() => StrictJson.Validate(U("{\"x\":\"a\nb\"}")), 422, "invalid_json", "raw control char rejected");
        ExpectCode(() => StrictJson.Validate(new byte[] { 0x7b, 0x22, 0xff, 0x22, 0x7d }), 422, "invalid_json", "invalid utf8 rejected");
        ExpectCode(() => StrictJson.Validate(U("\uFEFF{}")), 422, "invalid_json", "BOM rejected");
        ExpectCode(() => StrictJson.Validate(U("")), 422, "invalid_json", "empty body rejected");

        string depth17 = new string('[', 17) + new string(']', 17);
        StrictJson.Validate(U(depth17));
        Check(true, "depth 17 containers accepted");
        string depth18 = new string('[', 18) + new string(']', 18);
        ExpectCode(() => StrictJson.Validate(U(depth18)), 422, "too_deep", "depth 18 containers rejected");

        byte[] oversized = new byte[StrictJson.DefaultMaxBytes + 1];
        Array.Fill(oversized, (byte)' ');
        ExpectCode(() => StrictJson.Validate(oversized), 413, "payload_too_large", "oversized json rejected");
    }

    private static void RunDiscoveryModelTests()
    {
        var hub = new HubDiscoveryDocument
        {
            HubInstanceId = new string('a', 32),
            Url = "http://127.0.0.1:43210",
            Port = 43210,
            Token = new string('b', 64),
            ReadToken = new string('c', 64),
            ManageToken = new string('d', 64),
            Pid = 1234,
            StartedAt = 1766966400.5,
            CatalogAvailable = false,
        };
        string hubJson = JsonSerializer.Serialize(hub);
        using (JsonDocument parsed = JsonDocument.Parse(hubJson))
        {
            JsonElement root = parsed.RootElement;
            Equal(root.GetProperty("api").GetInt32(), 2, "hub discovery api");
            Equal(root.GetProperty("proto").GetInt32(), 2, "hub discovery proto");
            Equal(root.GetProperty("url").GetString(), "http://127.0.0.1:43210", "hub discovery url");
            Equal(root.GetProperty("port").GetInt32(), 43210, "hub discovery port");
            Equal(root.GetProperty("readToken").GetString(), new string('c', 64), "hub discovery readToken");
            Equal(root.GetProperty("token").GetString(), new string('b', 64), "hub discovery token");
            Equal(root.GetProperty("manageToken").GetString(), new string('d', 64), "hub discovery manageToken");
            Equal(root.GetProperty("hubInstanceId").GetString(), new string('a', 32), "hub discovery instance");
            Check(root.TryGetProperty("schemaVersion", out _), "hub discovery includes null schemaVersion");
            Check(root.GetProperty("schemaVersion").ValueKind == JsonValueKind.Null, "schemaVersion null when unavailable");
            Check(root.TryGetProperty("catalogAvailable", out _), "hub discovery catalogAvailable present");
        }

        var bridge = new BridgeDiscoveryDocument
        {
            HubInstanceId = new string('a', 32),
            Port = 43211,
            BridgeToken = new string('e', 64),
        };
        string bridgeJson = JsonSerializer.Serialize(bridge);
        using (JsonDocument parsed = JsonDocument.Parse(bridgeJson))
        {
            JsonElement root = parsed.RootElement;
            Equal(root.GetProperty("host").GetString(), "127.0.0.1", "bridge discovery host");
            Equal(root.GetProperty("port").GetInt32(), 43211, "bridge discovery port");
            Equal(root.GetProperty("bridgeToken").GetString(), new string('e', 64), "bridge discovery token");
            Equal(root.GetProperty("hubInstanceId").GetString(), new string('a', 32), "bridge discovery instance");
            Equal(root.GetProperty("api").GetInt32(), 2, "bridge discovery api");
            Equal(root.GetProperty("proto").GetInt32(), 2, "bridge discovery proto");
        }
    }

    private const string ValidDeploymentBody = """
        {
          "deploymentId": "fan-controls",
          "revision": 1,
          "baseRevision": 0,
          "approvedAt": "2026-12-28T12:00:00Z",
          "approvedBy": "local-operator",
          "blueprint": {
            "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 },
            "groups": [
              {
                "id": "power",
                "title": "Power",
                "template": "v4.action_tile",
                "items": [
                  {
                    "id": "toggle",
                    "slot": "action",
                    "kind": "v4.button",
                    "stateRev": 0,
                    "props": { "label": "Power", "glyph": "\ue713" }
                  }
                ]
              }
            ]
          }
        }
        """;

    private static void RunDeploymentValidatorTests()
    {
        DeploymentPutRequest request = DeploymentValidator.ValidatePut("fan-controls", U(ValidDeploymentBody));
        Equal(request.DeploymentId, "fan-controls", "deployment id");
        Equal(request.Revision, 1L, "deployment revision");
        Equal(request.BaseRevision, 0L, "deployment baseRevision");
        Equal(request.ApprovedAt, "2026-12-28T12:00:00Z", "deployment approvedAt");
        Equal(request.ApprovedBy, "local-operator", "deployment approvedBy");
        Equal(request.Blueprint.Provider.Id, "fan.provider", "deployment provider id");
        Equal(request.Blueprint.Provider.Title, "Fan Controls", "deployment provider title");
        Equal(request.Blueprint.Provider.Order, 100, "deployment provider order");
        Equal(request.Blueprint.Groups.Count, 1, "deployment group count");
        Equal(request.Blueprint.Groups[0].Id, "power", "deployment group id");
        Equal(request.Blueprint.Groups[0].Items.Count, 1, "deployment item count");

        const string fractionalTime = """{"deploymentId":"fan-controls","revision":1,"baseRevision":0,"approvedAt":"2026-12-28T12:00:00.123Z","blueprint":{"provider":{"id":"fan.provider","title":"Fan","order":0},"groups":[{"id":"power","title":"Power","template":"v4.action_tile","items":[{"id":"toggle","slot":"action","kind":"v4.button","stateRev":0,"props":{"label":"Power"}}]}]}}""";
        Equal(DeploymentValidator.ValidatePut("fan-controls", U(fractionalTime)).ApprovedAt,
            "2026-12-28T12:00:00.123Z", "fractional approvedAt accepted");

        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(ValidDeploymentBody[..^1] + ",\"x\":1}")),
            422, "unknown_field", "deployment unknown field", "$.x");
        string duplicateKeyBody = ValidDeploymentBody.Replace(
            "\"revision\": 1,", "\"revision\": 1, \"revision\": 1,", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(duplicateKeyBody)),
            422, "duplicate_key", "deployment duplicate key", "$.revision");
        ExpectCode(() => DeploymentValidator.ValidatePut("other", U(ValidDeploymentBody)),
            422, "deployment_id_mismatch", "deployment id path mismatch", "$.deploymentId");
        ExpectCode(() => DeploymentValidator.ValidatePut("Bad Id!", U(ValidDeploymentBody)),
            422, "invalid_id", "deployment id format", "$.deploymentId");

        string wrongSequence = ValidDeploymentBody.Replace("\"revision\": 1", "\"revision\": 2", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(wrongSequence)),
            422, "invalid_revision", "revision must be base+1", "$.revision");
        string missingBase = ValidDeploymentBody.Replace("\"baseRevision\": 0,", "", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(missingBase)),
            422, "missing_field", "deployment missing baseRevision", "$.baseRevision");
        string badTime = ValidDeploymentBody.Replace("2026-12-28T12:00:00Z", "2026-12-28 12:00:00", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(badTime)),
            422, "invalid_timestamp", "approvedAt format", "$.approvedAt");
        string newlineTitle = ValidDeploymentBody.Replace("Fan Controls", "Fan\\nControls", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(newlineTitle)),
            422, "invalid_text", "provider title newline rejected", "$.blueprint.provider.title");
        string bidiTitle = ValidDeploymentBody.Replace("Fan Controls", "Fan\\u202eControls", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(bidiTitle)),
            422, "invalid_text", "provider title bidi rejected", "$.blueprint.provider.title");
        string badProvider = ValidDeploymentBody.Replace("\"fan.provider\"", "\"Fan.Provider\"", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(badProvider)),
            422, "invalid_provider_id", "provider id format", "$.blueprint.provider.id");
        string badOrder = ValidDeploymentBody.Replace("\"order\": 100", "\"order\": 1001", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(badOrder)),
            422, "invalid_number", "provider order range", "$.blueprint.provider.order");

        const string noGroups = """{"deploymentId":"fan-controls","revision":1,"baseRevision":0,"approvedAt":"2026-12-28T12:00:00Z","blueprint":{"provider":{"id":"fan.provider","title":"Fan","order":0},"groups":[]}}""";
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(noGroups)),
            422, "too_many_groups", "empty groups rejected", "$.blueprint.groups");

        string duplicateGroups = ValidDeploymentBody.Replace(
            "\"groups\": [",
            "\"groups\": [" + GroupJson + ",",
            StringComparison.Ordinal);
        // The inserted group has the same id as the original group.
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(duplicateGroups)),
            422, "duplicate_id", "duplicate group id", "$.blueprint.groups[1].id");

        string badTemplate = ValidDeploymentBody.Replace("\"template\": \"v4.action_tile\"", "\"template\": \"v4.nope\"", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(badTemplate)),
            422, "unknown_template", "unknown group template", "$.blueprint.groups[0].template");

        string tooLongLabel = ValidDeploymentBody.Replace("\"label\": \"Power\"", "\"label\": \"" + new string('x', 129) + "\"", StringComparison.Ordinal);
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(tooLongLabel)),
            422, "text_too_long", "group validation path mapped", "$.blueprint.groups[0].items[0].props.label");

        const string narrowCatalogJson = """{"schemaVersion":4,"catalogVersion":"narrow.1","primitives":{"v4.button":{"kernel":"button"}},"templates":{"v4.action_tile":{"slots":[{"slot":"action","primitive":["v4.button"],"required":true}]}}}""";
        CatalogCapabilities narrow = CatalogCapabilities.FromCatalog(ControlV4Validator.ParseCatalog(narrowCatalogJson));
        DeploymentPutRequest narrowedRequest = DeploymentValidator.ValidatePut("fan-controls", U(ValidDeploymentBody), narrow);
        Equal(narrowedRequest.Blueprint.Groups[0].Id, "power", "narrowed catalog permits deployed action tile");

        string templateNotAllowed = """
            {"deploymentId":"fan-controls","revision":1,"baseRevision":0,"approvedAt":"2026-12-28T12:00:00Z","blueprint":{"provider":{"id":"fan.provider","title":"Fan","order":0},"groups":[{"id":"info","title":"Info","template":"v4.info_row","items":[{"id":"lead","slot":"lead","kind":"v4.icon","stateRev":0,"props":{"glyph":"\ue713"}},{"id":"detail","slot":"text","kind":"v4.text","stateRev":0,"props":{"text":"Ready"}}]}]}}
            """;
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(templateNotAllowed), narrow),
            422, "unknown_template", "narrowed catalog rejects template", "$.blueprint.groups[0].template");

        const string primitiveNarrowJson = """{"schemaVersion":4,"catalogVersion":"narrow.2","primitives":{"v4.icon":{"kernel":"icon"}},"templates":{"v4.action_tile":{"slots":[{"slot":"action","primitive":["v4.button"],"required":true}]}}}""";
        CatalogCapabilities primitiveNarrow = CatalogCapabilities.FromCatalog(ControlV4Validator.ParseCatalog(primitiveNarrowJson));
        ExpectCode(() => DeploymentValidator.ValidatePut("fan-controls", U(ValidDeploymentBody), primitiveNarrow),
            422, "unknown_primitive", "narrowed catalog rejects primitive", "$.blueprint.groups[0].items[0].kind");

        RollbackRequest rollback = DeploymentValidator.ValidateRollback("fan-controls",
            U("""{"baseRevision":2,"toRevision":1}"""));
        Equal(rollback.BaseRevision, 2L, "rollback base");
        Equal(rollback.ToRevision, 1L, "rollback target");
        ExpectCode(() => DeploymentValidator.ValidateRollback("fan-controls", U("""{"baseRevision":2,"toRevision":2}""")),
            422, "invalid_revision", "rollback same revision rejected", "$.toRevision");
        ExpectCode(() => DeploymentValidator.ValidateRollback("fan-controls", U("""{"baseRevision":2,"toRevision":1,"x":1}""")),
            422, "unknown_field", "rollback unknown field", "$.x");

        RetireRequest retire = DeploymentValidator.ValidateRetire("fan-controls", U("""{"baseRevision":3}"""));
        Equal(retire.BaseRevision, 3L, "retire base");
        ExpectCode(() => DeploymentValidator.ValidateRetire("fan-controls", U("""{"baseRevision":0}""")),
            422, "invalid_number", "retire zero base rejected", "$.baseRevision");
    }

    private const string GroupJson = """
        {"id":"power","title":"Power","template":"v4.action_tile","items":[{"id":"toggle","slot":"action","kind":"v4.button","stateRev":0,"props":{"label":"Power"}}]}
        """;

    private static void RunProviderPatchPolicyTests()
    {
        Equal(string.Join(",", ProviderPatchPolicy.StateFieldsFor("v4.button").OrderBy(x => x, StringComparer.Ordinal)),
            "enabled,errorCode,status,statusText", "button state whitelist");
        Equal(string.Join(",", ProviderPatchPolicy.StateFieldsFor("v4.state_button").OrderBy(x => x, StringComparer.Ordinal)),
            "busy,checked,enabled,errorCode,status,statusText", "state_button state whitelist");
        Equal(string.Join(",", ProviderPatchPolicy.StateFieldsFor("v4.split_state_button").OrderBy(x => x, StringComparer.Ordinal)),
            "busy,checked,enabled,errorCode,status,statusText", "split state_button state whitelist");
        Equal(string.Join(",", ProviderPatchPolicy.StateFieldsFor("v4.slider").OrderBy(x => x, StringComparer.Ordinal)),
            "busy,enabled,errorCode,status,statusText,value", "slider state whitelist");
        Equal(string.Join(",", ProviderPatchPolicy.StateFieldsFor("v4.slider_trailing_button").OrderBy(x => x, StringComparer.Ordinal)),
            "checked,enabled,errorCode,status,statusText", "trailing state whitelist");
        Equal(string.Join(",", ProviderPatchPolicy.StateFieldsFor("v4.text").OrderBy(x => x, StringComparer.Ordinal)),
            "text", "text state whitelist");
        Check(!ProviderPatchPolicy.StateFieldsFor("v4.icon").Any(), "icon has no state fields");
        Check(!ProviderPatchPolicy.StateFieldsFor("v4.spacer").Any(), "spacer has no state fields");

        ControlItemV4 sliderBase = ParseItem("slider", "main", "v4.slider_row",
            """{"min":0,"max":100,"step":5,"value":40,"unit":"%"}""");
        ControlItemV4 sliderState = ParseItem("slider", "main", "v4.slider_row",
            """{"min":0,"max":100,"step":5,"value":60,"unit":"%","enabled":false,"busy":true,"status":"warning","statusText":"Warm","errorCode":"fan.warm"}""");
        Check(ProviderPatchPolicy.FindStaticDifference(sliderBase, sliderState) is null, "slider state changes allowed");
        ControlItemV4 sliderStatic = ParseItem("slider", "main", "v4.slider_row",
            """{"min":5,"max":100,"step":5,"value":60,"unit":"%"}""");
        Equal(ProviderPatchPolicy.FindStaticDifference(sliderBase, sliderStatic), "min", "slider static min rejected");
        ControlItemV4 sliderVisible = ParseItem("slider", "main", "v4.slider_row",
            """{"min":0,"max":100,"step":5,"value":40,"unit":"%","visible":false}""");
        Equal(ProviderPatchPolicy.FindStaticDifference(sliderBase, sliderVisible), "visible", "slider visible static");

        ControlItemV4 stateBase = ParseItem("state", "action", "v4.action_tile",
            """{"label":"WiFi","checked":false}""");
        ControlItemV4 stateAllowed = ParseItem("state", "action", "v4.action_tile",
            """{"label":"WiFi","checked":true,"busy":true,"enabled":false,"status":"ok","statusText":"On","errorCode":"wifi.on"}""");
        Check(ProviderPatchPolicy.FindStaticDifference(stateBase, stateAllowed) is null, "state_button state changes allowed");
        ControlItemV4 stateLabel = ParseItem("state", "action", "v4.action_tile",
            """{"label":"Other","checked":false}""");
        Equal(ProviderPatchPolicy.FindStaticDifference(stateBase, stateLabel), "label", "state_button label static");
        HubApiException forbidden = ExpectHubError(
            () => ProviderPatchPolicy.EnsureStaticFieldsUnchanged(stateBase, stateLabel),
            "EnsureStaticFieldsUnchanged throws");
        Equal(forbidden.Status, 422, "state_field_forbidden status");
        Equal(forbidden.Code, "state_field_forbidden", "state_field_forbidden code");
        Equal(forbidden.Path, "$.props.label", "state_field_forbidden path");
        Equal(forbidden.Extra["field"], (object?)"label", "state_field_forbidden field extra");

        ControlItemV4 textBase = ParseItem("detail", "value", "v4.slider_row", """{"text":"A","tone":"default"}""");
        ControlItemV4 textState = ParseItem("detail", "value", "v4.slider_row", """{"text":"B","tone":"default"}""");
        Check(ProviderPatchPolicy.FindStaticDifference(textBase, textState) is null, "text runtime text allowed");
        ControlItemV4 textTone = ParseItem("detail", "value", "v4.slider_row", """{"text":"B","tone":"accent"}""");
        Equal(ProviderPatchPolicy.FindStaticDifference(textBase, textTone), "tone", "text tone static");
        ControlItemV4 textTypography = ParseItem("detail", "value", "v4.slider_row", """{"text":"A","tone":"default","typography":"title"}""");
        Equal(ProviderPatchPolicy.FindStaticDifference(textBase, textTypography), "typography", "text typography static");

        ControlItemV4 trailingBase = ParseItem("trail", "trail", "v4.slider_row",
            """{"mode":"toggle","checked":false,"glyph":"\ue713"}""");
        ControlItemV4 trailingState = ParseItem("trail", "trail", "v4.slider_row",
            """{"mode":"toggle","checked":true,"glyph":"\ue713","enabled":false,"status":"ok"}""");
        Check(ProviderPatchPolicy.FindStaticDifference(trailingBase, trailingState) is null, "trailing state allowed");
        ControlItemV4 trailingGlyph = ParseItem("trail", "trail", "v4.slider_row",
            """{"mode":"toggle","checked":false,"glyph":"\ue777"}""");
        Equal(ProviderPatchPolicy.FindStaticDifference(trailingBase, trailingGlyph), "glyph", "trailing glyph static");

        ControlItemV4 iconBase = ParseItem("lead", "lead", "v4.slider_row", """{"glyph":"\ue713"}""");
        ControlItemV4 iconSame = ParseItem("lead", "lead", "v4.slider_row", """{"glyph":"\ue713"}""");
        ControlItemV4 iconOther = ParseItem("lead", "lead", "v4.slider_row", """{"glyph":"\ue777"}""");
        Check(ProviderPatchPolicy.FindStaticDifference(iconBase, iconSame) is null, "icon identical allowed");
        Equal(ProviderPatchPolicy.FindStaticDifference(iconBase, iconOther), "glyph", "icon glyph static");

        ControlItemV4 spacerBase = ParseItem("space", "spacer", "v4.slider_row", """{"grow":true}""");
        ControlItemV4 spacerSame = ParseItem("space", "spacer", "v4.slider_row", """{"grow":true}""");
        ControlItemV4 spacerWidth = ParseItem("space", "spacer", "v4.slider_row", """{"grow":true,"width":10}""");
        Check(ProviderPatchPolicy.FindStaticDifference(spacerBase, spacerSame) is null, "spacer identical allowed");
        Equal(ProviderPatchPolicy.FindStaticDifference(spacerBase, spacerWidth), "width", "spacer width static");
    }

    private static ControlItemV4 ParseItem(string id, string slot, string template, string propsJson)
    {
        string kind = slot switch
        {
            "main" => "v4.slider",
            "action" when id == "state" => "v4.state_button",
            "trail" => "v4.slider_trailing_button",
            "lead" => "v4.icon",
            "value" => "v4.text",
            "spacer" => "v4.spacer",
            _ => throw new InvalidOperationException("unsupported test item"),
        };
        string json = "{\"id\":\"" + id + "\",\"slot\":\"" + slot + "\",\"kind\":\"" + kind +
                      "\",\"stateRev\":1,\"props\":" + propsJson + "}";
        using JsonDocument doc = JsonDocument.Parse(json);
        return ControlV4Validator.ValidateItem(doc.RootElement.Clone(), template);
    }
}
