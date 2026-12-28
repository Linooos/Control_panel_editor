using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace HubV4Tests;

internal static class SnapshotCatalogTests
{
    public static void Run()
    {
        CatalogDefaultAndNarrowed();
        SnapshotEmptyClosedSetAndFilter();
        SnapshotTruncationIsDeterministic();
    }

    private static void CatalogDefaultAndNarrowed()
    {
        using var fx = new Fixture();
        T.Equal(fx.Runtime.CatalogVersion, "2026.12.27.1", "runtime catalog version");
        T.Equal(fx.Runtime.CatalogHash, "5a8c37c6ddaa480ae8e695a14d0b346e144b331dcc8aa46cccbe21df45198b88",
            "runtime catalog hash matches Python reference canonical digest");
        T.Equal(V4Catalog.Default.Version, "2026.12.27.1", "default catalog version constant");
        T.Equal(V4Catalog.Default.Hash, "5a8c37c6ddaa480ae8e695a14d0b346e144b331dcc8aa46cccbe21df45198b88",
            "default catalog hash constant");

        HubHttpResponse response = fx.Runtime.GetCatalog();
        T.Equal(response.StatusCode, 200, "catalog status 200");
        T.Check(response.Body.Length <= ControlV4Validator.MaxCatalogBytes, "catalog body within 128 KiB");
        JsonElement doc = T.Json(response);
        T.Equal(J.KeyList(doc), "catalogVersion,primitives,schemaVersion,templates", "catalog top-level closed set");
        T.Equal(J.S(doc, "catalogVersion"), "2026.12.27.1", "catalog document version");
        T.Equal(J.I(doc, "schemaVersion"), 4L, "catalog document schemaVersion");
        JsonElement primitives = J.O(doc, "primitives");
        T.Equal(primitives.EnumerateObject().Count(), 8, "catalog has 8 primitives");
        T.Equal(J.KeyList(primitives),
            "v4.button,v4.icon,v4.slider,v4.slider_trailing_button,v4.spacer,v4.split_state_button,v4.state_button,v4.text",
            "catalog primitive closed set");
        T.Equal(J.S(J.O(primitives, "v4.button"), "kernel"), "button", "button kernel");
        T.Equal(J.S(J.O(primitives, "v4.state_button"), "kernel"), "state_button", "state_button kernel");
        T.Equal(J.S(J.O(primitives, "v4.split_state_button"), "kernel"), "split_state_button", "split kernel");
        T.Equal(J.S(J.O(primitives, "v4.slider"), "kernel"), "slider", "slider kernel");
        T.Equal(J.S(J.O(primitives, "v4.slider_trailing_button"), "kernel"), "slider_trailing_button",
            "trailing kernel");
        T.Equal(J.S(J.O(primitives, "v4.text"), "kernel"), "text", "text kernel");
        T.Equal(J.S(J.O(primitives, "v4.icon"), "kernel"), "icon", "icon kernel");
        T.Equal(J.S(J.O(primitives, "v4.spacer"), "kernel"), "spacer", "spacer kernel");
        JsonElement templates = J.O(doc, "templates");
        T.Equal(templates.EnumerateObject().Count(), 5, "catalog has 5 templates");
        T.Equal(J.KeyList(templates),
            "v4.action_tile,v4.info_row,v4.slider_row,v4.slider_with_state,v4.split_tile",
            "catalog template closed set");
        foreach (JsonProperty template in templates.EnumerateObject())
        {
            JsonElement slots = J.O(template.Value, "slots");
            T.Check(slots.GetArrayLength() is >= 1 and <= 5, "template slot count <= 5: " + template.Name);
        }
        T.Equal(V4Catalog.FromBytes(response.Body).Hash, V4Catalog.Default.Hash,
            "default catalog hash is canonical over its own document");
        T.Equal(V4Catalog.FromBytes(response.Body).Version, "2026.12.27.1", "default catalog re-parses");
        T.Check(fx.Runtime.GetCatalog().Body.SequenceEqual(response.Body), "catalog responses deterministic");

        const string narrowJson = """
        {"schemaVersion":4,"catalogVersion":"2030.1.1","primitives":{"v4.button":{"kernel":"button"}},"templates":{"v4.action_tile":{"slots":[{"slot":"action","primitive":["v4.button"],"required":true}]}}}
        """;
        V4Catalog narrow = V4Catalog.FromBytes(Encoding.UTF8.GetBytes(narrowJson));
        using var narrowFx = new Fixture(catalog: narrow);
        T.Equal(narrowFx.Runtime.CatalogVersion, "2030.1.1", "narrow runtime version");
        T.Equal(narrowFx.Runtime.CatalogHash, narrow.Hash, "narrow runtime hash");
        HubHttpResponse narrowResponse = narrowFx.Runtime.GetCatalog();
        T.Equal(narrowResponse.StatusCode, 200, "narrow catalog status");
        T.Check(narrowResponse.Body.Length <= ControlV4Validator.MaxCatalogBytes, "narrow catalog size bound");
        T.Equal(V4Catalog.FromBytes(narrowResponse.Body).Hash, narrow.Hash, "narrow catalog round-trips");
        JsonElement narrowDoc = T.Json(narrowResponse);
        T.Equal(J.O(narrowDoc, "primitives").EnumerateObject().Count(), 1, "narrow catalog one primitive");
        T.Equal(J.O(narrowDoc, "templates").EnumerateObject().Count(), 1, "narrow catalog one template");
    }

    private static Fixture MultiProviderFixture()
    {
        var fx = new Fixture(leaseTtl: 1000.0, start: 100.0);
        fx.Deploy("dep-alpha", "alpha.provider", 1, 0, new object[]
        {
            Vectors.Group("power", "v4.slider_with_state",
                Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps()),
                Vectors.Item("wifi", "state", "v4.state_button", 1, Vectors.StateButtonProps())),
            Vectors.Group("tile", "v4.action_tile",
                Vectors.Item("action", "action", "v4.button", 1, Vectors.ButtonProps())),
        }, "Alpha Controls", 50);
        fx.Deploy("dep-beta", "beta.provider", 1, 0,
            new object[] { Vectors.SliderRow("row") }, "Beta Controls", 50);
        fx.Deploy("dep-gamma", "gamma.provider", 1, 0,
            new object[] { Vectors.ActionTile("tile") }, "Gamma Controls", 10);
        return fx;
    }

    private static void SnapshotEmptyClosedSetAndFilter()
    {
        static IEnumerable<string> AllKeys(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (string nested in AllKeys(property.Value))
                        yield return nested;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray())
                {
                    foreach (string nested in AllKeys(item))
                        yield return nested;
                }
            }
        }

        using (var empty = new Fixture())
        {
            HubHttpResponse response = empty.Runtime.GetSnapshot(null);
            T.Equal(response.StatusCode, 200, "empty snapshot status");
            T.Equal(Encoding.UTF8.GetString(response.Body),
                "{\"schemaVersion\":4,\"seq\":0,\"providers\":[],\"truncated\":false}",
                "empty snapshot exact shape");
            T.ExpectError(empty.Runtime.GetSnapshot("ghost.provider"), 404, "unknown_provider",
                "empty snapshot provider filter unknown");
        }

        using var fx = MultiProviderFixture();
        fx.Register("alpha.provider");
        fx.Register("solo.provider");
        JsonElement snap = fx.Snap();
        T.Equal(J.KeyList(snap), "providers,schemaVersion,seq,truncated", "snapshot top-level closed set");
        T.Equal(J.I(snap, "schemaVersion"), 4L, "snapshot schemaVersion");
        T.Equal(J.B(snap, "truncated"), false, "normal snapshot not truncated");
        T.Equal(J.I(snap, "seq"), 5L, "snapshot seq after three deploys and two registers");
        JsonElement[] providers = J.A(snap, "providers");
        T.Equal(providers.Length, 3, "snapshot includes only active deployments");
        T.Equal(string.Join(",", providers.Select(p => J.S(p, "id"))),
            "gamma.provider,alpha.provider,beta.provider", "snapshot sorted by order then provider id");
        T.Equal(string.Join(",", fx.Manager.ListActive().Select(r => r.Blueprint.Provider.Id)),
            "gamma.provider,alpha.provider,beta.provider", "ListActive order matches snapshot order");
        T.Equal(string.Join(",", providers.Select(p => J.S(p, "title"))),
            "Gamma Controls,Alpha Controls,Beta Controls", "snapshot titles come from deployments");
        T.Equal(string.Join(",", providers.Select(p => J.I(p, "order"))), "10,50,50", "snapshot order fields");
        T.Equal(string.Join(",", providers.Select(p => J.B(p, "online"))), "False,True,False",
            "snapshot online only for registered live provider");
        T.Check(providers.All(p => J.KeyList(p) == "groups,id,online,order,title"),
            "snapshot provider closed set");
        T.Check(!T.Body(fx.Runtime.GetSnapshot(null)).Contains("solo.provider", StringComparison.Ordinal),
            "registered-only provider never appears in snapshot");

        // Filtered snapshot keeps top-level shape and seq, does not include others.
        HubHttpResponse filteredResponse = fx.Runtime.GetSnapshot("alpha.provider");
        T.Equal(filteredResponse.StatusCode, 200, "filtered snapshot status");
        JsonElement filtered = T.Json(filteredResponse);
        T.Equal(J.KeyList(filtered), "providers,schemaVersion,seq,truncated", "filtered snapshot top keys");
        T.Equal(J.I(filtered, "seq"), J.I(snap, "seq"), "filtered snapshot keeps seq");
        T.Equal(J.A(filtered, "providers").Length, 1, "filtered snapshot one provider");
        T.Equal(J.S(J.A(filtered, "providers")[0], "id"), "alpha.provider", "filtered snapshot provider id");
        T.Equal(fx.Runtime.GetSnapshot("alpha.provider").StatusCode, 200, "filtered repeated status");
        T.Check(T.Json(fx.Runtime.GetSnapshot("alpha.provider")).GetProperty("providers")[0].GetRawText() ==
                fx.Snap().GetProperty("providers")[1].GetRawText(),
            "filtered provider object identical to unfiltered element");
        T.ExpectError(fx.Runtime.GetSnapshot("solo.provider"), 404, "unknown_provider",
            "registered but undeployed provider filter 404");
        T.ExpectError(fx.Runtime.GetSnapshot("ghost.provider"), 404, "unknown_provider",
            "unknown provider filter 404");
        T.Equal(fx.Runtime.GetSnapshot("alpha.provider").StatusCode, 200, "filter does not alter state");

        // Rich item shape: ackOpId/pending only when present, props reflect authoritative patch.
        fx.Patch("alpha.provider", "power", Vectors.Item("duty", "main", "v4.slider", 2,
            Vectors.SliderProps(45), ack: "a:1"));
        fx.SetNow(100.0);
        fx.Ingress("alpha.provider", Vectors.Toggle("power", "wifi", "t:1", true));
        JsonElement rich = fx.Snap();
        T.Equal(J.KeyList(rich), "providers,schemaVersion,seq,truncated", "rich snapshot top-level keys");
        JsonElement alpha = Fixture.ProviderIn(rich, "alpha.provider");
        T.Equal(J.KeyList(alpha), "groups,id,online,order,title", "rich provider closed set");
        T.Equal(string.Join(",", J.A(alpha, "groups").Select(g => J.S(g, "id"))), "power,tile",
            "groups follow blueprint array order");
        JsonElement power = J.A(alpha, "groups")[0];
        T.Equal(J.KeyList(power), "id,items,template,title", "group closed set");
        T.Equal(J.S(power, "template"), "v4.slider_with_state", "group template from deployment");
        JsonElement[] items = J.A(power, "items");
        T.Equal(string.Join(",", items.Select(i => J.S(i, "id"))), "duty,wifi",
            "items follow blueprint array order");
        T.Equal(J.KeyList(items[0]), "ackOpId,id,kind,props,slot,stateRev", "patched item with ackOpId keys");
        T.Equal(J.I(items[0], "stateRev"), 2L, "patched item stateRev in snapshot");
        T.Equal(J.S(items[0], "ackOpId"), "a:1", "patched item ackOpId in snapshot");
        T.Equal(J.D(J.O(items[0], "props"), "value"), 45.0, "patched item value in snapshot");
        T.Equal(J.D(J.O(items[0], "props"), "step"), 5.0, "patched item static step in snapshot");
        T.Equal(J.KeyList(items[1]), "id,kind,pending,props,slot,stateRev", "pending item keys");
        JsonElement pending = J.O(items[1], "pending");
        T.Equal(J.KeyList(pending), "deadline,desired,opId,type", "snapshot pending closed set");
        T.Equal(J.S(pending, "opId"), "t:1", "snapshot pending opId");
        T.Equal(J.S(pending, "type"), "toggle", "snapshot pending type");
        T.Equal(J.B(pending, "desired"), true, "snapshot pending desired");
        var snapshotKeys = AllKeys(rich).ToHashSet(StringComparer.Ordinal);
        T.Check(snapshotKeys.IsSubsetOf(new[]
        {
            "schemaVersion", "seq", "providers", "truncated", "id", "title", "order", "online", "groups",
            "template", "items", "slot", "kind", "stateRev", "ackOpId", "props", "pending", "opId", "type",
            "desired", "deadline", "visible", "enabled", "busy", "automationName", "status", "statusText",
            "errorCode", "variant", "glyph", "label", "checked", "moreGlyph", "moreEnabled", "size", "tone",
            "text", "typography", "maxLines", "min", "max", "step", "value", "unit", "showValue", "mode",
            "width", "grow",
        }), "snapshot keys are a subset of the closed model key set");
        T.Check(!snapshotKeys.Overlaps(new[]
        {
            "token", "readToken", "manageToken", "bridgeToken", "leaseEpoch", "leaseTtlSec", "leaseExpiresAt",
            "stateDir", "digest", "deploymentId", "revision", "blueprint", "approvedAt", "approvedBy",
            "rollbackOf",
        }), "snapshot contains no deployment/token/lease keys");

        // Retire deterministically removes provider and bumps seq; filter becomes 404.
        long seqBeforeRetire = fx.Runtime.SnapshotSeq;
        fx.Manager.Retire("dep-gamma", new RetireRequest { BaseRevision = 1 });
        JsonElement afterRetire = fx.Snap();
        T.Equal(J.I(afterRetire, "seq"), seqBeforeRetire + 1, "retire bumps snapshot seq");
        T.Equal(string.Join(",", J.A(afterRetire, "providers").Select(p => J.S(p, "id"))),
            "alpha.provider,beta.provider", "retired provider removed from snapshot");
        T.ExpectError(fx.Runtime.GetSnapshot("gamma.provider"), 404, "unknown_provider",
            "retired provider filter 404");
        T.Equal(J.I(T.Json(fx.Runtime.GetSnapshot("alpha.provider")), "seq"), seqBeforeRetire + 1,
            "filtered snapshot seq is global after retire");
    }

    private static Fixture SnapshotFixture(int maxSnapshotBytes)
    {
        var fx = new Fixture(leaseTtl: 1000.0, start: 100.0, maxSnapshotBytes: maxSnapshotBytes);
        fx.Deploy("snap-a", "alpha.provider", 1, 0, new object[]
        {
            Vectors.SliderWithState("sws"),
            Vectors.Group("row", "v4.slider_row",
                Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps()),
                Vectors.Item("value", "value", "v4.text", 1, Vectors.TextProps())),
            Vectors.ActionTile("tile"),
        }, "Alpha", 10);
        fx.Deploy("snap-b", "beta.provider", 1, 0, new object[] { Vectors.SliderRow("brow") }, "Beta", 20);
        fx.Deploy("snap-c", "gamma.provider", 1, 0, new object[] { Vectors.SliderRow("crow") }, "Gamma", 30);
        fx.Register("alpha.provider");
        fx.SetNow(100.0);
        fx.Ingress("alpha.provider", Vectors.Toggle("sws", "wifi", "snap:1", true));
        fx.Ingress("alpha.provider", Vectors.Click("tile", "action", "snap:2"));
        return fx;
    }

    private static int SnapshotSize(Fixture fx) => fx.Runtime.GetSnapshot(null).Body.Length;

    private static void SnapshotTruncationIsDeterministic()
    {
        int fullSize;
        using (var full = SnapshotFixture(V4Runtime.MaxSnapshotBytes))
        {
            byte[] fullBytes = full.Runtime.GetSnapshot(null).Body;
            fullSize = fullBytes.Length;
            T.Check(fullSize <= V4Runtime.MaxSnapshotBytes, "full snapshot within default bound");
            JsonElement fullDoc = T.Json(full.Runtime.GetSnapshot(null));
            T.Equal(J.B(fullDoc, "truncated"), false, "full snapshot not truncated");
            T.Equal(J.I(fullDoc, "seq"), 5L, "full snapshot seq after deploy/register/toggle");
            T.Equal(string.Join(",", J.A(fullDoc, "providers").Select(p => J.S(p, "id"))),
                "alpha.provider,beta.provider,gamma.provider", "full snapshot provider order");
            T.Equal(string.Join(",", J.A(fullDoc, "providers").Select(p => J.A(p, "groups").Length)), "3,1,1",
                "full snapshot group counts");
            T.Equal(J.S(J.O(Fixture.ItemIn(fullDoc, "sws", "wifi"), "pending"), "opId"), "snap:1",
                "full snapshot pending visible");
            T.Equal(J.A(T.Json(full.Poll("alpha.provider")), "events").Length, 2,
                "full fixture queue has two envelopes");
        }

        // Two bytes under the full size: "false" -> "true" saves one byte, so the trailing
        // group (gamma/crow) is removed deterministically.
        using (var mid = SnapshotFixture(fullSize - 2))
        {
            byte[] bytes = mid.Runtime.GetSnapshot(null).Body;
            T.Check(bytes.Length <= fullSize - 2, "mid-truncated snapshot obeys limit");
            JsonElement doc = T.Json(mid.Runtime.GetSnapshot(null));
            T.Equal(J.B(doc, "truncated"), true, "mid-truncated flag true");
            T.Equal(J.I(doc, "seq"), 5L, "truncation leaves seq unchanged");
            T.Equal(string.Join(",", J.A(doc, "providers").Select(p => J.S(p, "id"))),
                "alpha.provider,beta.provider,gamma.provider", "mid trimming keeps providers");
            T.Equal(string.Join(",", J.A(doc, "providers").Select(p => J.A(p, "groups").Length)), "3,1,0",
                "mid trimming removes only trailing group");
            T.Equal(J.S(J.O(Fixture.ItemIn(doc, "sws", "wifi"), "pending"), "opId"), "snap:1",
                "mid trimming preserves pending on surviving group");
            T.Check(mid.Runtime.GetSnapshot(null).Body.SequenceEqual(bytes), "mid truncation deterministic");
            T.Equal(J.A(T.Json(mid.Poll("alpha.provider")), "events").Length, 2,
                "mid trimming does not mutate queue");
            T.Equal(mid.Runtime.SnapshotSeq, 5L, "mid trimming never bumps seq");
        }

        // Tight threshold drops trailing groups first, then trailing providers.
        const int tightLimit = 300;
        using (var tiny = SnapshotFixture(tightLimit))
        {
            byte[] bytes = tiny.Runtime.GetSnapshot(null).Body;
            T.Check(bytes.Length <= tightLimit, "tight snapshot obeys limit");
            JsonElement doc = T.Json(tiny.Runtime.GetSnapshot(null));
            T.Equal(J.B(doc, "truncated"), true, "tight truncated flag true");
            T.Equal(J.I(doc, "seq"), 5L, "tight truncation leaves seq unchanged");
            T.Check(tiny.Runtime.GetSnapshot(null).Body.SequenceEqual(bytes), "tight truncation deterministic");
            string[] keptProviders = J.A(doc, "providers").Select(p => J.S(p, "id")).ToArray();
            string[] prefixProviders = { "alpha.provider", "beta.provider", "gamma.provider" };
            T.Check(keptProviders.Length <= 3, "tight snapshot never adds providers");
            T.Check(keptProviders.SequenceEqual(prefixProviders.Take(keptProviders.Length)),
                "tight snapshot keeps a provider prefix");
            if (keptProviders.Length > 0)
            {
                T.Equal(J.S(J.A(doc, "providers")[0], "id"), "alpha.provider", "tight keeps leading provider first");
                JsonElement[] groups = J.A(J.A(doc, "providers")[0], "groups");
                string[] originalGroups = { "sws", "row", "tile" };
                T.Check(groups.Select(g => J.S(g, "id")).SequenceEqual(originalGroups.Take(groups.Length)),
                    "tight snapshot keeps a group prefix");
            }
            T.Equal(tiny.Runtime.SnapshotSeq, 5L, "tight trimming never bumps seq");
            T.Equal(J.A(T.Json(tiny.Poll("alpha.provider")), "events").Length, 2,
                "tight trimming leaves queue intact");
        }
    }
}
