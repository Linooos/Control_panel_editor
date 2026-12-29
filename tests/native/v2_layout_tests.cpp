// Native tests for the pure renderer v2 layout planner.
//
// Build/run with the portable Zig toolchain from the repo root:
//   .runtime\pytools\ziglang\zig.exe c++ -std=c++20 -O2 -Wall -Wextra ^
//       tests\native\v2_layout_tests.cpp src\renderer-v2\deck_layout_v2.cpp ^
//       -o v2_layout_tests.exe
//   .\v2_layout_tests.exe
//
// These tests link ONLY deck_layout_v2.cpp. The module uses just the header
// models from deck_catalog_v2.h / deck_snapshot_v2.h; the snapshots and
// catalogs below are self-built V2Snapshot / CatalogSnapshot fixtures. No
// WinRT, WinUI, Win32, native Hook, or Hub process is connected or exercised.
// All metric numbers are synthetic test inputs, not native measurements.

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <limits>
#include <string>
#include <utility>
#include <vector>

#include "../../src/renderer-v2/deck_layout_v2.h"

static int fails = 0;
static long long checks = 0;

#define CHECK(x)                                                               \
    do {                                                                       \
        ++checks;                                                              \
        if (!(x)) {                                                            \
            std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #x);            \
            ++fails;                                                           \
        }                                                                      \
    } while (0)

#define CHECK_NEAR(actual, expected)                                           \
    do {                                                                       \
        ++checks;                                                              \
        const double actual_ = (actual);                                       \
        const double expected_ = (expected);                                   \
        if (!(std::fabs(actual_ - expected_) <= 1e-9)) {                       \
            std::printf("FAIL %s:%d %s: got %.17g want %.17g\n", __FILE__,     \
                        __LINE__, #actual, actual_, expected_);                \
            ++fails;                                                           \
        }                                                                      \
    } while (0)

// ---------------------------------------------------------------------------
// Synthetic model builders (match the parsed model fields in the headers).
// ---------------------------------------------------------------------------

static CatalogSnapshot MakeCatalog(int sliderMin = 96, int sliderMax = 480,
                                   bool allowFixed = true) {
    CatalogSnapshot c;
    c.schemaVersion = kCatalogV2SchemaVersion;
    c.catalogVersion = "test.v2.layout";
    c.hash = std::string(64, 'a');

    CatalogPrimitive icon;
    icon.id = "icon.lead";
    icon.kernel = CatalogKernel::Icon;

    CatalogPrimitive slider;
    slider.id = "slider.main";
    slider.kernel = CatalogKernel::Slider;
    slider.length.defaultValueFill = true;
    slider.length.defaultDip = 0;
    slider.length.minDip = sliderMin;
    slider.length.maxDip = sliderMax;
    slider.length.allowFixed = allowFixed;

    CatalogPrimitive text;
    text.id = "text.detail";
    text.kernel = CatalogKernel::TextDetail;

    CatalogPrimitive button;
    button.id = "button.icon";
    button.kernel = CatalogKernel::ButtonIcon;

    c.primitives = {icon, slider, text, button};

    CatalogTemplate inlineTpl;
    inlineTpl.id = "inline-slider";
    inlineTpl.kind = CatalogTemplateKind::Fixed;
    inlineTpl.frame.mode = CatalogFrameMode::Row;
    inlineTpl.frame.heightDip = 42;
    CatalogSlot lead;
    lead.slot = "lead";
    lead.primitive = "icon.lead";
    lead.kernel = CatalogKernel::Icon;
    lead.required = false;
    CatalogSlot main;
    main.slot = "main";
    main.primitive = "slider.main";
    main.kernel = CatalogKernel::Slider;
    main.required = true;
    main.lengthFill = true;
    CatalogSlot detail;
    detail.slot = "detail";
    detail.primitive = "text.detail";
    detail.kernel = CatalogKernel::TextDetail;
    detail.required = false;
    inlineTpl.slots = {lead, main, detail};

    CatalogTemplate flex;
    flex.id = "flex-left";
    flex.kind = CatalogTemplateKind::Flex;
    flex.justify = CatalogFlexJustify::Start;
    flex.frame.mode = CatalogFrameMode::Row;
    flex.frame.heightDip = 42;
    flex.allowed = {"icon.lead", "slider.main", "button.icon", "text.detail"};
    flex.limits = CatalogFlexLimits{1, 4, 1, 2};

    CatalogTemplate flexFill;
    flexFill.id = "flex-fill";
    flexFill.kind = CatalogTemplateKind::Flex;
    flexFill.justify = CatalogFlexJustify::SpaceBetween;
    flexFill.frame.mode = CatalogFrameMode::Row;
    flexFill.frame.heightDip = 42;
    flexFill.allowed = {"icon.lead", "slider.main", "button.icon", "text.detail"};
    flexFill.limits = CatalogFlexLimits{1, 4, 1, 2};

    c.templates = {inlineTpl, flex, flexFill};
    return c;
}

static V2SnapshotItem IconItem(const std::string& slot = "lead",
                               const std::string& glyph = "I") {
    V2SnapshotItem item;
    item.slot = slot;
    item.primitive = "icon.lead";
    item.kernel = V2SnapshotKernel::Icon;
    item.icon.glyph = glyph;
    return item;
}

static V2SnapshotItem SliderItem(const std::string& slot = "main", bool fill = true,
                                 int fixedDip = 0, bool enabled = true,
                                 int64_t valueMilli = 50000) {
    V2SnapshotItem item;
    item.slot = slot;
    item.primitive = "slider.main";
    item.kernel = V2SnapshotKernel::Slider;
    item.slider.length.fill = fill;
    item.slider.length.dip = fill ? 0 : fixedDip;
    item.slider.props.label = "Level";
    item.slider.props.unit = "%";
    item.slider.props.minMilli = 0;
    item.slider.props.maxMilli = 100000;
    item.slider.props.stepMilli = 1000;
    item.slider.props.valueMilli = valueMilli;
    item.slider.state.valueMilli = valueMilli;
    item.slider.state.enabled = enabled;
    return item;
}

static V2SnapshotItem TextItem(const std::string& slot = "detail",
                               const std::string& text = "2400 RPM") {
    V2SnapshotItem item;
    item.slot = slot;
    item.primitive = "text.detail";
    item.kernel = V2SnapshotKernel::TextDetail;
    item.text.propsText = text;
    item.text.stateText = text;
    return item;
}

static V2SnapshotItem ButtonItem(const std::string& slot = "btn", bool enabled = true,
                                 const std::string& glyph = "B",
                                 const std::string& label = "Button") {
    V2SnapshotItem item;
    item.slot = slot;
    item.primitive = "button.icon";
    item.kernel = V2SnapshotKernel::ButtonIcon;
    item.button.glyph = glyph;
    item.button.label = label;
    item.button.enabled = enabled;
    return item;
}

static V2SnapshotRow MakeRow(const std::string& provider, const std::string& id,
                             bool online, std::vector<V2SnapshotItem> items,
                             const std::string& templateId = "flex-left") {
    V2SnapshotRow r;
    r.provider = provider;
    r.title = provider + " title";
    r.order = 0;
    r.online = online;
    r.id = id;
    r.templateId = templateId;
    r.items = std::move(items);
    r.layoutRev = 7;
    r.leaseEpoch = 3;
    return r;
}

static V2SnapshotTile MakeTile(const std::string& provider, const std::string& id,
                               bool online, V2TileKind kind, bool active,
                               const std::string& title, const std::string& glyph) {
    V2SnapshotTile t;
    t.provider = provider;
    t.providerTitle = provider + " title";
    t.title = title;
    t.order = 0;
    t.online = online;
    t.id = id;
    t.kind = kind;
    t.glyph = glyph;
    t.hasActive = (kind != V2TileKind::Action);
    t.active = t.hasActive ? active : false;
    t.layoutRev = 11;
    t.leaseEpoch = 5;
    return t;
}

static V2Snapshot MakeSnapshot(std::vector<V2SnapshotRow> rows = {},
                               std::vector<V2SnapshotTile> tiles = {}) {
    V2Snapshot s;
    s.proto = kV2SnapshotProto;
    s.schemaVersion = kV2SnapshotSchemaVersion;
    s.catalogVersion = "test.v2.layout";
    s.catalogHash = std::string(64, 'a');
    s.hubInstanceId = "0123456789abcdef0123456789abcdef";
    s.seq = 1;
    s.connected = true;
    s.rows = std::move(rows);
    s.tiles = std::move(tiles);
    return s;
}

// Synthetic engineering inputs for tests. None of this is native geometry.
static V2LayoutMetrics MakeMetrics() {
    V2LayoutMetrics m;
    m.rowAvailableWidthDip = 500.0;
    m.horizontalGapDip = 8.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 36.0;
    m.sliderMinDip = 96;
    m.sliderMaxDip = 480;
    m.textMaxFraction = 0.30;
    m.textFallbackDip = 64.0;
    m.textMinDip = 16.0;

    m.tileColumns = 3;
    m.tileCellWidthDip = 160.0;
    m.tileCellHeightDip = 92.0;
    m.tileGapXDip = 8.0;
    m.tileGapYDip = 12.0;
    m.tileExistingSlots = 0;
    m.tileOriginXDip = 0.0;
    m.tileOriginYDip = 0.0;
    return m;
}

// ---------------------------------------------------------------------------
// Sentinel / equality helpers to prove failures leave `out` untouched.
// ---------------------------------------------------------------------------

static V2LayoutPlan MakeSentinelPlan() {
    V2LayoutPlan p;
    p.ok = true;

    V2RowLayout r;
    r.provider = "sentinel.provider";
    r.rowId = "keep.me";
    r.templateId = "sentinel-template";
    r.layoutRev = 99;
    r.leaseEpoch = 4;
    r.online = false;
    r.effectiveEnabled = false;
    r.frameHeightDip = 33.5;
    r.justify = V2RowJustify::SpaceBetween;
    r.totalWidthDip = 12.5;
    r.remainingWidthDip = 34.5;
    r.leadingInsetDip = 1.25;
    r.trailingInsetDip = 2.25;
    r.gapDip = 3.25;
    V2PlannedPrimitive pr;
    pr.slot = "lead";
    pr.primitive = "icon.lead";
    pr.kind = V2SnapshotKernel::Icon;
    pr.stateEnabled = true;
    pr.enabled = false;
    pr.widthDip = 12.5;
    pr.xDip = 4.25;
    pr.lengthWasFill = false;
    r.items.push_back(pr);
    p.rows.push_back(r);

    V2TileLayout t;
    t.provider = "sentinel.provider";
    t.tileId = "keep.tile";
    t.kind = V2TileKind::ToggleSplit;
    t.glyph = "S";
    t.title = "Keep";
    t.active = true;
    t.online = true;
    t.effectiveEnabled = true;
    t.slotIndex = 7;
    t.row = 1;
    t.col = 2;
    t.xDip = 1.5;
    t.yDip = 2.5;
    t.widthDip = 3.5;
    t.heightDip = 4.5;
    p.tiles.push_back(t);

    V2LayoutDiagnostic d;
    d.code = "sentinel_diag";
    d.provider = "sentinel.provider";
    d.row = "keep.me";
    p.diagnostics.push_back(d);
    return p;
}

static bool SamePrimitive(const V2PlannedPrimitive& a, const V2PlannedPrimitive& b) {
    return a.slot == b.slot && a.primitive == b.primitive && a.kind == b.kind &&
           a.stateEnabled == b.stateEnabled && a.enabled == b.enabled &&
           a.widthDip == b.widthDip && a.xDip == b.xDip && a.lengthWasFill == b.lengthWasFill;
}

static bool SamePlan(const V2LayoutPlan& a, const V2LayoutPlan& b) {
    if (a.ok != b.ok || a.rows.size() != b.rows.size() ||
        a.tiles.size() != b.tiles.size() || a.diagnostics.size() != b.diagnostics.size()) {
        return false;
    }
    for (size_t i = 0; i < a.rows.size(); ++i) {
        const V2RowLayout& x = a.rows[i];
        const V2RowLayout& y = b.rows[i];
        if (x.provider != y.provider || x.rowId != y.rowId || x.templateId != y.templateId ||
            x.layoutRev != y.layoutRev || x.leaseEpoch != y.leaseEpoch ||
            x.online != y.online || x.effectiveEnabled != y.effectiveEnabled ||
            x.frameHeightDip != y.frameHeightDip || x.justify != y.justify ||
            x.totalWidthDip != y.totalWidthDip || x.remainingWidthDip != y.remainingWidthDip ||
            x.leadingInsetDip != y.leadingInsetDip || x.trailingInsetDip != y.trailingInsetDip ||
            x.gapDip != y.gapDip ||
            x.items.size() != y.items.size()) {
            return false;
        }
        for (size_t j = 0; j < x.items.size(); ++j) {
            if (!SamePrimitive(x.items[j], y.items[j])) return false;
        }
    }
    for (size_t i = 0; i < a.tiles.size(); ++i) {
        const V2TileLayout& x = a.tiles[i];
        const V2TileLayout& y = b.tiles[i];
        if (x.provider != y.provider || x.tileId != y.tileId || x.kind != y.kind ||
            x.glyph != y.glyph || x.title != y.title || x.active != y.active ||
            x.online != y.online || x.effectiveEnabled != y.effectiveEnabled ||
            x.slotIndex != y.slotIndex || x.row != y.row || x.col != y.col ||
            x.xDip != y.xDip || x.yDip != y.yDip || x.widthDip != y.widthDip ||
            x.heightDip != y.heightDip) {
            return false;
        }
    }
    for (size_t i = 0; i < a.diagnostics.size(); ++i) {
        const V2LayoutDiagnostic& x = a.diagnostics[i];
        const V2LayoutDiagnostic& y = b.diagnostics[i];
        if (x.code != y.code || x.provider != y.provider || x.row != y.row) return false;
    }
    return true;
}

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

static void TestInlineSliderOrderAndWidths() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2LayoutMetrics m = MakeMetrics();
    V2SnapshotRow row = MakeRow("local.fan", "duty", true,
                                {IconItem("lead"), SliderItem("main", true),
                                 TextItem("detail", "2400 RPM")},
                                "inline-slider");
    row.layoutRev = 42;
    row.leaseEpoch = 7;
    const V2Snapshot snap = MakeSnapshot({row});
    const V2MeasuredWidths measured = {{"local.fan", "duty", "detail", 100.0}};

    V2LayoutPlan plan;
    V2LayoutError err;
    err.code = "stale";
    CHECK(PlanV2Layout(cat, snap, m, measured, plan, &err));
    CHECK(err.Ok());
    CHECK(err.code.empty());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.tiles.empty());
    CHECK(plan.rows.size() == 1);
    if (plan.rows.size() != 1) return;

    const V2RowLayout& r = plan.rows[0];
    CHECK(r.provider == "local.fan");
    CHECK(r.rowId == "duty");
    CHECK(r.templateId == "inline-slider");
    CHECK(r.layoutRev == 42);
    CHECK(r.leaseEpoch == 7);
    CHECK(r.online);
    CHECK(r.effectiveEnabled);
    CHECK_NEAR(r.frameHeightDip, 42.0);
    CHECK(r.justify == V2RowJustify::Start);
    CHECK_NEAR(r.totalWidthDip, 500.0);
    CHECK_NEAR(r.remainingWidthDip, 0.0);
    CHECK_NEAR(r.leadingInsetDip, 0.0);
    CHECK_NEAR(r.trailingInsetDip, 0.0);
    CHECK_NEAR(r.gapDip, 8.0);
    CHECK(r.items.size() == 3);
    if (r.items.size() != 3) return;

    CHECK(r.items[0].slot == "lead");
    CHECK(r.items[0].primitive == "icon.lead");
    CHECK(r.items[0].kind == V2SnapshotKernel::Icon);
    CHECK(r.items[1].slot == "main");
    CHECK(r.items[1].primitive == "slider.main");
    CHECK(r.items[1].kind == V2SnapshotKernel::Slider);
    CHECK(r.items[2].slot == "detail");
    CHECK(r.items[2].primitive == "text.detail");
    CHECK(r.items[2].kind == V2SnapshotKernel::TextDetail);

    // Text measured at 100 (inside [fallback 64, floor(500*0.30)=150]).
    // Fixed+text+gaps consume 24+100+16=140; fill slider receives 360.
    CHECK_NEAR(r.items[0].widthDip, 24.0);
    CHECK_NEAR(r.items[1].widthDip, 360.0);
    CHECK_NEAR(r.items[2].widthDip, 100.0);
    CHECK_NEAR(r.items[0].xDip, 0.0);
    CHECK_NEAR(r.items[1].xDip, 32.0);
    CHECK_NEAR(r.items[2].xDip, 400.0);
    CHECK(!r.items[0].lengthWasFill);
    CHECK(r.items[1].lengthWasFill);
    CHECK(!r.items[2].lengthWasFill);
    for (const V2PlannedPrimitive& p : r.items) {
        CHECK(p.stateEnabled);
        CHECK(p.enabled);
    }
    CHECK_NEAR(r.items[0].widthDip + 8.0 + r.items[1].widthDip + 8.0 + r.items[2].widthDip,
               r.totalWidthDip);
}

static void TestFlexLeftWidthsAndBounds() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 760.0;
    m.horizontalGapDip = 10.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 32.0;
    m.sliderMinDip = 120;
    m.sliderMaxDip = 300;

    const V2SnapshotRow row =
        MakeRow("local.fan", "fan.mode", true,
                {IconItem("lead"), SliderItem("main", true), ButtonItem("down"),
                 ButtonItem("up")});
    const V2Snapshot snap = MakeSnapshot({row});

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.rows.size() == 1);
    if (plan.rows.size() == 1) {
        const V2RowLayout& r = plan.rows[0];
        CHECK(r.items.size() == 4);
        if (r.items.size() == 4) {
            CHECK(r.items[0].slot == "lead");
            CHECK(r.items[1].slot == "main");
            CHECK(r.items[2].slot == "down");
            CHECK(r.items[3].slot == "up");
            CHECK_NEAR(r.items[0].widthDip, 24.0);
            CHECK_NEAR(r.items[1].widthDip, 300.0); // residual 642 clamped to metrics max 300
            CHECK_NEAR(r.items[2].widthDip, 32.0);
            CHECK_NEAR(r.items[3].widthDip, 32.0);
            CHECK(!r.items[0].lengthWasFill);
            CHECK(r.items[1].lengthWasFill);
            CHECK(!r.items[2].lengthWasFill);
            CHECK(!r.items[3].lengthWasFill);
            CHECK_NEAR(r.frameHeightDip, 42.0);
            CHECK(r.justify == V2RowJustify::Start);
            CHECK_NEAR(r.leadingInsetDip, 0.0);
            CHECK_NEAR(r.gapDip, 10.0);
            CHECK_NEAR(r.items[0].xDip, 0.0);
            CHECK_NEAR(r.items[1].xDip, 34.0);
            CHECK_NEAR(r.items[2].xDip, 344.0);
            CHECK_NEAR(r.items[3].xDip, 386.0);
            CHECK_NEAR(r.totalWidthDip, 418.0);
            CHECK_NEAR(r.remainingWidthDip, 342.0);
            CHECK_NEAR(r.trailingInsetDip, 342.0);
            CHECK_NEAR(r.leadingInsetDip + r.totalWidthDip + r.trailingInsetDip,
                        m.rowAvailableWidthDip);
            CHECK(r.totalWidthDip <= m.rowAvailableWidthDip);
        }
    }

    // Other widths + gaps = 24+32+32+3*10 = 118. The flex-left fill slider
    // minimum is 120, so the necessary 238 DIP must be strictly less than the
    // available width: equality (238) and 237 are rejected, 239 mounts.
    m.rowAvailableWidthDip = 238.0;
    V2LayoutPlan atEqual = MakeSentinelPlan();
    const V2LayoutPlan atEqualBefore = atEqual;
    CHECK(PlanV2Layout(cat, snap, m, {}, atEqual, &err));
    CHECK(err.Ok());
    CHECK(atEqual.ok);
    CHECK(atEqual.rows.empty());
    CHECK(atEqual.diagnostics.size() == 1);
    if (atEqual.diagnostics.size() == 1) {
        CHECK(atEqual.diagnostics[0].code == "row_no_room");
        CHECK(atEqual.diagnostics[0].provider == "local.fan");
        CHECK(atEqual.diagnostics[0].row == "fan.mode");
    }
    CHECK(!SamePlan(atEqual, atEqualBefore));

    m.rowAvailableWidthDip = 237.0;
    V2LayoutPlan belowMin = MakeSentinelPlan();
    const V2LayoutPlan before = belowMin;
    CHECK(PlanV2Layout(cat, snap, m, {}, belowMin, &err));
    CHECK(err.Ok());
    CHECK(belowMin.ok);
    CHECK(belowMin.rows.empty());
    CHECK(belowMin.tiles.empty());
    CHECK(belowMin.diagnostics.size() == 1);
    if (belowMin.diagnostics.size() == 1) {
        CHECK(belowMin.diagnostics[0].code == "row_no_room");
        CHECK(belowMin.diagnostics[0].provider == "local.fan");
        CHECK(belowMin.diagnostics[0].row == "fan.mode");
    }
    CHECK(!SamePlan(belowMin, before)); // successful call replaces out despite skip

    m.rowAvailableWidthDip = 239.0;
    V2LayoutPlan aboveMin;
    CHECK(PlanV2Layout(cat, snap, m, {}, aboveMin, &err));
    CHECK(err.Ok());
    CHECK(aboveMin.ok);
    CHECK(aboveMin.diagnostics.empty());
    CHECK(aboveMin.rows.size() == 1);
    if (aboveMin.rows.size() == 1 && aboveMin.rows[0].items.size() == 4) {
        const V2RowLayout& r = aboveMin.rows[0];
        CHECK_NEAR(r.items[1].widthDip, 121.0);
        CHECK(r.items[1].lengthWasFill);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 34.0);
        CHECK_NEAR(r.items[2].xDip, 165.0);
        CHECK_NEAR(r.items[3].xDip, 207.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.gapDip, 10.0);
        CHECK_NEAR(r.trailingInsetDip, 0.0);
        CHECK_NEAR(r.totalWidthDip, 239.0);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
    }

    // Catalog preset narrows the fill range: [140,260] intersect metrics
    // [120,300] and kernel [96,480] => [140,260].
    const CatalogSnapshot narrow = MakeCatalog(140, 260);
    V2LayoutPlan presetCap;
    m.rowAvailableWidthDip = 760.0;
    CHECK(PlanV2Layout(narrow, snap, m, {}, presetCap, &err));
    CHECK(err.Ok());
    CHECK(presetCap.rows.size() == 1);
    if (presetCap.rows.size() == 1 && presetCap.rows[0].items.size() == 4) {
        CHECK_NEAR(presetCap.rows[0].items[1].widthDip, 260.0);
        CHECK_NEAR(presetCap.rows[0].totalWidthDip, 378.0);
        CHECK_NEAR(presetCap.rows[0].remainingWidthDip, 382.0);
        CHECK_NEAR(presetCap.rows[0].trailingInsetDip, 382.0);
        CHECK_NEAR(presetCap.rows[0].leadingInsetDip, 0.0);
    }

    // With the preset narrowing the minimum to 140, the necessary width is
    // 118 + 140 = 258: equality rejects, 259 mounts with slider 141.
    m.rowAvailableWidthDip = 258.0;
    V2LayoutPlan presetExact;
    CHECK(PlanV2Layout(narrow, snap, m, {}, presetExact, &err));
    CHECK(err.Ok() && presetExact.ok);
    CHECK(presetExact.rows.empty());
    CHECK(presetExact.diagnostics.size() == 1);
    if (presetExact.diagnostics.size() == 1) {
        CHECK(presetExact.diagnostics[0].code == "row_no_room");
    }
    m.rowAvailableWidthDip = 259.0;
    V2LayoutPlan presetOver;
    CHECK(PlanV2Layout(narrow, snap, m, {}, presetOver, &err));
    CHECK(err.Ok() && presetOver.ok);
    CHECK(presetOver.rows.size() == 1);
    if (presetOver.rows.size() == 1 && presetOver.rows[0].items.size() == 4) {
        CHECK_NEAR(presetOver.rows[0].items[1].widthDip, 141.0);
        CHECK_NEAR(presetOver.rows[0].totalWidthDip, 259.0);
        CHECK_NEAR(presetOver.rows[0].remainingWidthDip, 0.0);
        CHECK_NEAR(presetOver.rows[0].trailingInsetDip, 0.0);
    }
    V2LayoutPlan presetShort;
    m.rowAvailableWidthDip = 257.0;
    CHECK(PlanV2Layout(narrow, snap, m, {}, presetShort, &err));
    CHECK(err.Ok());
    CHECK(presetShort.ok);
    CHECK(presetShort.rows.empty());
    CHECK(presetShort.diagnostics.size() == 1);
    if (presetShort.diagnostics.size() == 1) {
        CHECK(presetShort.diagnostics[0].code == "row_no_room");
    }
}

static void TestTextMeasuredClampAndFallback() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 400.0;
    m.horizontalGapDip = 8.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 36.0;
    m.textMaxFraction = 0.25; // U = floor(400*0.25) = 100
    m.textFallbackDip = 80.0;
    m.textMinDip = 20.0; // below fallback: fallback remains the preferred floor

    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("p.one", "normal", true, {TextItem("detail")}),
         MakeRow("p.one", "below", true, {TextItem("detail")}),
         MakeRow("p.one", "above", true, {TextItem("detail")}),
         MakeRow("p.one", "missing", true, {TextItem("detail")}),
         MakeRow("p.one", "atcap", true, {TextItem("detail")}),
         MakeRow("p.two", "normal", true, {TextItem("detail")})});
    const V2MeasuredWidths measured = {
        {"p.one", "normal", "detail", 90.0},  // inside [80,100]
        {"p.one", "below", "detail", 10.0},   // clamps up to fallback floor 80
        {"p.one", "above", "detail", 1000.0}, // clamps down to cap 100
        {"p.one", "atcap", "detail", 100.0},  // exactly cap
        {"p.two", "normal", "detail", 75.0},  // key includes provider; clamps to 80
        {"unused.provider", "ghost", "detail", 44.0}, // extra keys are harmless
    };

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, measured, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.rows.size() == 6);
    if (plan.rows.size() == 6) {
        const double expected[6] = {90.0, 80.0, 100.0, 80.0, 100.0, 80.0};
        for (size_t i = 0; i < 6; ++i) {
            CHECK(plan.rows[i].items.size() == 1);
            if (plan.rows[i].items.size() != 1) continue;
            CHECK_NEAR(plan.rows[i].items[0].widthDip, expected[i]);
            CHECK_NEAR(plan.rows[i].totalWidthDip, expected[i]);
            CHECK_NEAR(plan.rows[i].remainingWidthDip, 400.0 - expected[i]);
            CHECK(!plan.rows[i].items[0].lengthWasFill);
            CHECK(plan.rows[i].items[0].stateEnabled);
            CHECK(plan.rows[i].items[0].enabled);
        }
    }

    // Fractional cap is floored: 203 * 0.30 = 60.9 => 60.
    m.rowAvailableWidthDip = 203.0;
    m.textMaxFraction = 0.30;
    m.textFallbackDip = 10.0;
    m.textMinDip = 0.0;
    V2LayoutPlan floored;
    CHECK(PlanV2Layout(cat, MakeSnapshot({MakeRow("p.one", "frac", true, {TextItem("detail")})}),
                       m, {{"p.one", "frac", "detail", 500.0}}, floored, &err));
    CHECK(err.Ok());
    CHECK(floored.rows.size() == 1);
    if (floored.rows.size() == 1 && floored.rows[0].items.size() == 1) {
        CHECK_NEAR(floored.rows[0].items[0].widthDip, 60.0);
        CHECK_NEAR(floored.rows[0].totalWidthDip, 60.0);
        CHECK_NEAR(floored.rows[0].remainingWidthDip, 143.0);
    }

    // A fallback reservation above the cap is ellipsized to the cap, while
    // the explicit hard textMin still fits (20 <= 50).
    m.rowAvailableWidthDip = 200.0;
    m.textMaxFraction = 0.25; // U = 50
    m.textFallbackDip = 80.0;
    m.textMinDip = 20.0;
    V2LayoutPlan squeezed;
    CHECK(PlanV2Layout(cat,
                       MakeSnapshot({MakeRow("p.one", "squeezed", true, {TextItem("detail")}),
                                     MakeRow("p.one", "shortfit", true, {TextItem("detail")})}),
                       m,
                       {{"p.one", "shortfit", "detail", 30.0}},
                       squeezed, &err));
    CHECK(err.Ok());
    CHECK(squeezed.ok);
    CHECK(squeezed.diagnostics.empty());
    CHECK(squeezed.rows.size() == 2);
    if (squeezed.rows.size() == 2) {
        CHECK_NEAR(squeezed.rows[0].items[0].widthDip, 50.0); // missing measurement
        CHECK_NEAR(squeezed.rows[1].items[0].widthDip, 50.0); // soft floor capped to U
        CHECK_NEAR(squeezed.rows[1].remainingWidthDip, 150.0);
    }

    // The explicit hard minimum cannot fit under U => that text row is skipped,
    // while the icon-only row in the same plan still mounts.
    m.textFallbackDip = 80.0;
    m.textMinDip = 60.0; // U=50 < 60
    V2LayoutPlan hardMin;
    CHECK(PlanV2Layout(cat,
                       MakeSnapshot({MakeRow("p.one", "blocked", true, {TextItem("detail")}),
                                     MakeRow("p.one", "icon.only", true, {IconItem("lead")})}),
                       m, {}, hardMin, &err));
    CHECK(err.Ok());
    CHECK(hardMin.ok);
    CHECK(hardMin.rows.size() == 1);
    CHECK(hardMin.diagnostics.size() == 1);
    if (hardMin.rows.size() == 1 && hardMin.rows[0].items.size() == 1) {
        CHECK(hardMin.rows[0].rowId == "icon.only");
        CHECK_NEAR(hardMin.rows[0].items[0].widthDip, 24.0);
    }
    if (hardMin.diagnostics.size() == 1) {
        CHECK(hardMin.diagnostics[0].code == "row_no_room");
        CHECK(hardMin.diagnostics[0].provider == "p.one");
        CHECK(hardMin.diagnostics[0].row == "blocked");
    }
}

static void TestMixedWithoutSliderLeftAligns() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 600.0;
    m.horizontalGapDip = 12.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 40.0;
    m.textMaxFraction = 0.20; // U = 120
    m.textFallbackDip = 50.0;
    m.textMinDip = 0.0;

    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "mixed.mode", true,
                 {IconItem("lead"), TextItem("detail"), ButtonItem("first"), ButtonItem("second")})});
    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {{"local.fan", "mixed.mode", "detail", 87.0}}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.rows.size() == 1);
    if (plan.rows.size() != 1) return;
    const V2RowLayout& r = plan.rows[0];
    CHECK(r.items.size() == 4);
    if (r.items.size() != 4) return;
    CHECK(r.items[0].slot == "lead");
    CHECK(r.items[1].slot == "detail");
    CHECK(r.items[2].slot == "first");
    CHECK(r.items[3].slot == "second");
    CHECK_NEAR(r.items[0].widthDip, 24.0);
    CHECK_NEAR(r.items[1].widthDip, 87.0);
    CHECK_NEAR(r.items[2].widthDip, 40.0);
    CHECK_NEAR(r.items[3].widthDip, 40.0);
    for (const V2PlannedPrimitive& p : r.items) {
        CHECK(!p.lengthWasFill);
        CHECK(p.stateEnabled);
        CHECK(p.enabled);
    }
    // 24+12+87+12+40+12+40 = 227; leftover 373 is trailing blank, not stretch.
    CHECK_NEAR(r.frameHeightDip, 42.0);
    CHECK(r.justify == V2RowJustify::Start);
    CHECK_NEAR(r.totalWidthDip, 227.0);
    CHECK_NEAR(r.remainingWidthDip, 373.0);
    CHECK_NEAR(r.leadingInsetDip, 0.0);
    CHECK_NEAR(r.trailingInsetDip, 373.0);
    CHECK_NEAR(r.gapDip, 12.0);
    CHECK_NEAR(r.items[0].xDip, 0.0);
    CHECK_NEAR(r.items[1].xDip, 36.0);
    CHECK_NEAR(r.items[2].xDip, 135.0);
    CHECK_NEAR(r.items[3].xDip, 187.0);
    CHECK_NEAR(r.items[3].xDip + r.items[3].widthDip, r.totalWidthDip);
    CHECK_NEAR(r.leadingInsetDip + r.totalWidthDip + r.trailingInsetDip, 600.0);
}

static void TestExactBudgetOffByOneAndIsolation() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 66.0;
    m.horizontalGapDip = 10.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 32.0;
    m.sliderMinDip = 96;
    m.sliderMaxDip = 480;
    m.textMaxFraction = 0.25;
    m.textFallbackDip = 16.0;
    m.textMinDip = 0.0;

    // Fixed templates (inline-slider) keep the legacy permissive fit rule:
    // an exact fit (total == available) is allowed. This is in contrast to
    // the strict flex-left/flex-fill rules tested separately below.
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "exact", true, {IconItem("lead"), ButtonItem("btn")},
                 "inline-slider"),
         MakeRow("local.fan", "too.wide", true, {ButtonItem("a"), ButtonItem("b")},
                 "inline-slider"),
         MakeRow("other.app", "single", true, {IconItem("lead")}, "inline-slider")});

    V2LayoutPlan exact;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, exact, &err));
    CHECK(err.Ok());
    CHECK(exact.ok);
    CHECK(exact.tiles.empty());
    CHECK(exact.rows.size() == 2);
    CHECK(exact.diagnostics.size() == 1);
    if (exact.rows.size() == 2) {
        CHECK(exact.rows[0].rowId == "exact");
        CHECK(exact.rows[0].items.size() == 2);
        if (exact.rows[0].items.size() == 2) {
            CHECK_NEAR(exact.rows[0].items[0].widthDip, 24.0);
            CHECK_NEAR(exact.rows[0].items[1].widthDip, 32.0);
            CHECK_NEAR(exact.rows[0].items[0].xDip, 0.0);
            CHECK_NEAR(exact.rows[0].items[1].xDip, 34.0);
            CHECK_NEAR(exact.rows[0].items[1].xDip + exact.rows[0].items[1].widthDip, 66.0);
        }
        CHECK(exact.rows[0].justify == V2RowJustify::Start);
        CHECK_NEAR(exact.rows[0].frameHeightDip, 42.0);
        CHECK_NEAR(exact.rows[0].totalWidthDip, 66.0);
        CHECK_NEAR(exact.rows[0].remainingWidthDip, 0.0);
        CHECK_NEAR(exact.rows[0].leadingInsetDip, 0.0);
        CHECK_NEAR(exact.rows[0].trailingInsetDip, 0.0);
        CHECK_NEAR(exact.rows[0].gapDip, 10.0);

        CHECK(exact.rows[1].provider == "other.app");
        CHECK(exact.rows[1].rowId == "single");
        CHECK_NEAR(exact.rows[1].totalWidthDip, 24.0);
        CHECK_NEAR(exact.rows[1].remainingWidthDip, 42.0);
        CHECK_NEAR(exact.rows[1].leadingInsetDip, 0.0);
        CHECK_NEAR(exact.rows[1].trailingInsetDip, 42.0);
        CHECK_NEAR(exact.rows[1].gapDip, 0.0);
        CHECK_NEAR(exact.rows[1].items[0].xDip, 0.0);
    }
    if (exact.diagnostics.size() == 1) {
        CHECK(exact.diagnostics[0].code == "row_no_room");
        CHECK(exact.diagnostics[0].provider == "local.fan");
        CHECK(exact.diagnostics[0].row == "too.wide");
    }

    // One DIP less: the previously exact row now fails; the unrelated row and
    // its geometry are unchanged. Skipped diagnostics stay in snapshot order.
    m.rowAvailableWidthDip = 65.0;
    V2LayoutPlan tight;
    CHECK(PlanV2Layout(cat, snap, m, {}, tight, &err));
    CHECK(err.Ok());
    CHECK(tight.ok);
    CHECK(tight.rows.size() == 1);
    CHECK(tight.diagnostics.size() == 2);
    if (tight.rows.size() == 1) {
        CHECK(tight.rows[0].rowId == "single");
        CHECK_NEAR(tight.rows[0].totalWidthDip, 24.0);
        CHECK_NEAR(tight.rows[0].remainingWidthDip, 41.0);
        CHECK_NEAR(tight.rows[0].trailingInsetDip, 41.0);
    }
    if (tight.diagnostics.size() == 2) {
        CHECK(tight.diagnostics[0].code == "row_no_room");
        CHECK(tight.diagnostics[0].row == "exact");
        CHECK(tight.diagnostics[1].code == "row_no_room");
        CHECK(tight.diagnostics[1].row == "too.wide");
    }
}

static void TestFillSliderMinimumBoundary() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 172.0; // 24 + 10 + 96 + 10 + 32 = 172 exactly
    m.horizontalGapDip = 10.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 32.0;
    m.sliderMinDip = 96;
    m.sliderMaxDip = 480;

    // Fixed inline-slider keeps the legacy rule: an exact minimum fit is valid.
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "needs.fill", true,
                 {IconItem("lead"), SliderItem("main", true), ButtonItem("btn")},
                 "inline-slider"),
         MakeRow("other.app", "icon.only", true, {IconItem("lead")}, "inline-slider")});

    V2LayoutPlan exact;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, exact, &err));
    CHECK(err.Ok());
    CHECK(exact.ok);
    CHECK(exact.diagnostics.empty());
    CHECK(exact.rows.size() == 2);
    if (exact.rows.size() == 2) {
        CHECK(exact.rows[0].rowId == "needs.fill");
        CHECK(exact.rows[0].items.size() == 3);
        if (exact.rows[0].items.size() == 3) {
            CHECK_NEAR(exact.rows[0].items[0].widthDip, 24.0);
            CHECK_NEAR(exact.rows[0].items[1].widthDip, 96.0);
            CHECK_NEAR(exact.rows[0].items[2].widthDip, 32.0);
            CHECK(exact.rows[0].items[1].lengthWasFill);
            CHECK_NEAR(exact.rows[0].items[0].xDip, 0.0);
            CHECK_NEAR(exact.rows[0].items[1].xDip, 34.0);
            CHECK_NEAR(exact.rows[0].items[2].xDip, 140.0);
            CHECK_NEAR(exact.rows[0].items[2].xDip + exact.rows[0].items[2].widthDip, 172.0);
        }
        CHECK(exact.rows[0].justify == V2RowJustify::Start);
        CHECK_NEAR(exact.rows[0].frameHeightDip, 42.0);
        CHECK_NEAR(exact.rows[0].totalWidthDip, 172.0);
        CHECK_NEAR(exact.rows[0].remainingWidthDip, 0.0);
        CHECK_NEAR(exact.rows[0].leadingInsetDip, 0.0);
        CHECK_NEAR(exact.rows[0].trailingInsetDip, 0.0);
        CHECK_NEAR(exact.rows[0].gapDip, 10.0);
        CHECK(exact.rows[1].rowId == "icon.only");
        CHECK_NEAR(exact.rows[1].totalWidthDip, 24.0);
        CHECK_NEAR(exact.rows[1].remainingWidthDip, 148.0);
        CHECK_NEAR(exact.rows[1].trailingInsetDip, 148.0);
        CHECK_NEAR(exact.rows[1].gapDip, 0.0);
    }

    m.rowAvailableWidthDip = 171.0;
    V2LayoutPlan shortByOne;
    CHECK(PlanV2Layout(cat, snap, m, {}, shortByOne, &err));
    CHECK(err.Ok());
    CHECK(shortByOne.ok);
    CHECK(shortByOne.rows.size() == 1);
    CHECK(shortByOne.diagnostics.size() == 1);
    if (shortByOne.rows.size() == 1) {
        CHECK(shortByOne.rows[0].rowId == "icon.only");
        CHECK_NEAR(shortByOne.rows[0].trailingInsetDip, 147.0);
    }
    if (shortByOne.diagnostics.size() == 1) {
        CHECK(shortByOne.diagnostics[0].code == "row_no_room");
        CHECK(shortByOne.diagnostics[0].row == "needs.fill");
    }
}

static void TestOfflineRowAndDisabledSliderState() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2LayoutMetrics m = MakeMetrics();
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "offline.row", false,
                 {IconItem("lead"), SliderItem("main", true, 0, true), ButtonItem("go", true),
                  TextItem("detail", "offline text")}),
         MakeRow("other.app", "duty.disabled", true,
                 {IconItem("lead"), SliderItem("main", true, 0, false), ButtonItem("go", true)})});
    const V2MeasuredWidths measured = {{"local.fan", "offline.row", "detail", 80.0}};

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, measured, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.rows.size() == 2);
    if (plan.rows.size() != 2) return;

    const V2RowLayout& off = plan.rows[0];
    CHECK(off.provider == "local.fan");
    CHECK(off.rowId == "offline.row"); // retained, not deleted
    CHECK(!off.online);
    CHECK(!off.effectiveEnabled);
    CHECK(off.items.size() == 4);
    if (off.items.size() == 4) {
        CHECK(off.items[0].slot == "lead");
        CHECK(off.items[1].slot == "main");
        CHECK(off.items[2].slot == "go");
        CHECK(off.items[3].slot == "detail");
        CHECK_NEAR(off.items[0].widthDip, 24.0);
        // Other widths/gaps: 24+36+80+3*8 = 164; fill residual = 336.
        CHECK_NEAR(off.items[1].widthDip, 336.0);
        CHECK_NEAR(off.items[2].widthDip, 36.0);
        CHECK_NEAR(off.items[3].widthDip, 80.0);
        CHECK(!off.items[0].lengthWasFill);
        CHECK(off.items[1].lengthWasFill);
        CHECK(!off.items[2].lengthWasFill);
        CHECK(!off.items[3].lengthWasFill);
        for (const V2PlannedPrimitive& p : off.items) {
            CHECK(p.stateEnabled); // snapshot's slider/button state was enabled=true
            CHECK(!p.enabled);     // online=false gates every primitive
        }
        CHECK(off.justify == V2RowJustify::Start);
        CHECK_NEAR(off.frameHeightDip, 42.0);
        CHECK_NEAR(off.leadingInsetDip, 0.0);
        CHECK_NEAR(off.gapDip, 8.0);
        CHECK_NEAR(off.trailingInsetDip, 0.0);
        CHECK_NEAR(off.items[0].xDip, 0.0);
        CHECK_NEAR(off.items[1].xDip, 32.0);
        CHECK_NEAR(off.items[2].xDip, 376.0);
        CHECK_NEAR(off.items[3].xDip, 420.0);
        CHECK_NEAR(off.totalWidthDip, 500.0);
        CHECK_NEAR(off.remainingWidthDip, 0.0);
    }

    const V2RowLayout& dis = plan.rows[1];
    CHECK(dis.provider == "other.app");
    CHECK(dis.rowId == "duty.disabled");
    CHECK(dis.online);
    CHECK(dis.effectiveEnabled); // a disabled slider does not disable the whole row
    CHECK(dis.items.size() == 3);
    if (dis.items.size() == 3) {
        CHECK(dis.items[0].stateEnabled);
        CHECK(dis.items[0].enabled);
        CHECK(!dis.items[1].stateEnabled);
        CHECK(!dis.items[1].enabled);
        CHECK(dis.items[2].stateEnabled);
        CHECK(dis.items[2].enabled);
        CHECK_NEAR(dis.items[0].widthDip, 24.0);
        // Other widths/gaps: 24+36+2*8 = 76; fill residual = 424.
        CHECK_NEAR(dis.items[1].widthDip, 424.0);
        CHECK_NEAR(dis.items[2].widthDip, 36.0);
        CHECK(dis.items[1].lengthWasFill);
        CHECK(dis.justify == V2RowJustify::Start);
        CHECK_NEAR(dis.frameHeightDip, 42.0);
        CHECK_NEAR(dis.leadingInsetDip, 0.0);
        CHECK_NEAR(dis.gapDip, 8.0);
        CHECK_NEAR(dis.trailingInsetDip, 0.0);
        CHECK_NEAR(dis.items[0].xDip, 0.0);
        CHECK_NEAR(dis.items[1].xDip, 32.0);
        CHECK_NEAR(dis.items[2].xDip, 464.0);
        CHECK_NEAR(dis.totalWidthDip, 500.0);
        CHECK_NEAR(dis.remainingWidthDip, 0.0);
    }
}

static void TestFixedSliderLengthClamp() {
    const CatalogSnapshot cat = MakeCatalog(120, 240, true);
    const V2LayoutMetrics m = MakeMetrics();
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "fixed.normal", true,
                 {IconItem("lead"), SliderItem("main", false, 200, true), ButtonItem("go")}),
         MakeRow("local.fan", "fixed.low", true, {SliderItem("main", false, 50, true)}),
         MakeRow("local.fan", "fixed.high", true, {SliderItem("main", false, 9999, true)}),
         MakeRow("local.fan", "fill.narrowed", true, {SliderItem("main", true, 0, true)})});

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.rows.size() == 4);
    if (plan.rows.size() != 4) return;

    const V2RowLayout& normal = plan.rows[0];
    CHECK(normal.rowId == "fixed.normal");
    CHECK(normal.items.size() == 3);
    if (normal.items.size() == 3) {
        CHECK_NEAR(normal.items[0].widthDip, 24.0);
        CHECK_NEAR(normal.items[1].widthDip, 200.0);
        CHECK_NEAR(normal.items[2].widthDip, 36.0);
        CHECK(!normal.items[0].lengthWasFill);
        CHECK(!normal.items[1].lengthWasFill);
        CHECK(!normal.items[2].lengthWasFill);
        CHECK(normal.items[1].stateEnabled);
        CHECK(normal.items[1].enabled);
    }
    CHECK_NEAR(normal.totalWidthDip, 276.0); // 24+8+200+8+36
    CHECK_NEAR(normal.remainingWidthDip, 224.0);

    const V2RowLayout& low = plan.rows[1];
    CHECK(low.rowId == "fixed.low");
    CHECK(low.items.size() == 1);
    if (low.items.size() == 1) {
        CHECK_NEAR(low.items[0].widthDip, 120.0); // clamped up to preset min
        CHECK(!low.items[0].lengthWasFill);
    }
    CHECK_NEAR(low.totalWidthDip, 120.0);
    CHECK_NEAR(low.remainingWidthDip, 380.0);

    const V2RowLayout& high = plan.rows[2];
    CHECK(high.rowId == "fixed.high");
    CHECK(high.items.size() == 1);
    if (high.items.size() == 1) {
        CHECK_NEAR(high.items[0].widthDip, 240.0); // clamped down to preset max
        CHECK(!high.items[0].lengthWasFill);
    }
    CHECK_NEAR(high.totalWidthDip, 240.0);
    CHECK_NEAR(high.remainingWidthDip, 260.0);

    const V2RowLayout& fill = plan.rows[3];
    CHECK(fill.rowId == "fill.narrowed");
    CHECK(fill.items.size() == 1);
    if (fill.items.size() == 1) {
        // Residual 500 is clamped to min(metrics max 480, preset max 240) = 240.
        CHECK_NEAR(fill.items[0].widthDip, 240.0);
        CHECK(fill.items[0].lengthWasFill);
    }
    CHECK_NEAR(fill.totalWidthDip, 240.0);
    CHECK_NEAR(fill.remainingWidthDip, 260.0);

    // A preset that forbids fixed length is a fatal malformed-snapshot input,
    // not a silent conversion to fill and not a row-level skip.
    const CatalogSnapshot noFixed = MakeCatalog(120, 240, false);
    const V2Snapshot bad = MakeSnapshot(
        {MakeRow("local.fan", "fixed.forbidden", true, {SliderItem("main", false, 200, true)})});
    V2LayoutPlan out = MakeSentinelPlan();
    const V2LayoutPlan before = out;
    V2LayoutError badErr;
    CHECK(!PlanV2Layout(noFixed, bad, m, {}, out, &badErr));
    CHECK(badErr.code == "invalid_snapshot");
    CHECK(!badErr.Ok());
    CHECK(!badErr.Summary().empty());
    CHECK(SamePlan(out, before));
}

static void TestMalformedMetricsFailAtomically() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "duty", true,
                 {IconItem("lead"), SliderItem("main", true), TextItem("detail")})},
        {MakeTile("local.fan", "tile.a", true, V2TileKind::Toggle, true, "Tile A", "A")});
    const V2LayoutMetrics good = MakeMetrics();
    const V2LayoutPlan before = MakeSentinelPlan();

    auto expectBad = [&](const char* label, const V2LayoutMetrics& mm) {
        V2LayoutPlan candidate = before;
        V2LayoutError e;
        e.code = "stale";
        e.path = "stale";
        e.detail = "stale";
        const bool ok = PlanV2Layout(cat, snap, mm, {}, candidate, &e);
        const bool passed = !ok && e.code == "invalid_metrics" && !e.Ok() &&
                            !e.path.empty() && !e.detail.empty() && SamePlan(candidate, before);
        CHECK(passed);
        if (!passed) {
            std::printf("  metrics case '%s': ok=%d code=%s path=%s detail=%s\n", label,
                        ok ? 1 : 0, e.code.c_str(), e.path.c_str(), e.detail.c_str());
        }
    };

    const double nan = std::numeric_limits<double>::quiet_NaN();
    const double inf = std::numeric_limits<double>::infinity();
    {
        V2LayoutMetrics mm; // deliberately not injected
        expectBad("zero-initialized metrics", mm);
    }
    { V2LayoutMetrics mm = good; mm.rowAvailableWidthDip = 0.0; expectBad("row width zero", mm); }
    { V2LayoutMetrics mm = good; mm.rowAvailableWidthDip = -1.0; expectBad("row width negative", mm); }
    { V2LayoutMetrics mm = good; mm.rowAvailableWidthDip = nan; expectBad("row width nan", mm); }
    { V2LayoutMetrics mm = good; mm.rowAvailableWidthDip = inf; expectBad("row width inf", mm); }
    { V2LayoutMetrics mm = good; mm.horizontalGapDip = -0.5; expectBad("row gap negative", mm); }
    { V2LayoutMetrics mm = good; mm.horizontalGapDip = nan; expectBad("row gap nan", mm); }
    { V2LayoutMetrics mm = good; mm.iconWidthDip = 0.0; expectBad("icon width zero", mm); }
    { V2LayoutMetrics mm = good; mm.iconWidthDip = -4.0; expectBad("icon width negative", mm); }
    { V2LayoutMetrics mm = good; mm.iconWidthDip = inf; expectBad("icon width inf", mm); }
    { V2LayoutMetrics mm = good; mm.buttonWidthDip = 0.0; expectBad("button width zero", mm); }
    { V2LayoutMetrics mm = good; mm.buttonWidthDip = -4.0; expectBad("button width negative", mm); }
    { V2LayoutMetrics mm = good; mm.buttonWidthDip = nan; expectBad("button width nan", mm); }
    { V2LayoutMetrics mm = good; mm.sliderMinDip = 95; expectBad("slider min below 96", mm); }
    { V2LayoutMetrics mm = good; mm.sliderMaxDip = 481; expectBad("slider max above 480", mm); }
    { V2LayoutMetrics mm = good; mm.sliderMinDip = 200; mm.sliderMaxDip = 150;
      expectBad("slider min above max", mm); }
    { V2LayoutMetrics mm = good; mm.sliderMinDip = 0; mm.sliderMaxDip = 0;
      expectBad("slider bounds zero", mm); }
    { V2LayoutMetrics mm = good; mm.textMaxFraction = 0.0; expectBad("text fraction zero", mm); }
    { V2LayoutMetrics mm = good; mm.textMaxFraction = 1.0; expectBad("text fraction one", mm); }
    { V2LayoutMetrics mm = good; mm.textMaxFraction = -0.2; expectBad("text fraction negative", mm); }
    { V2LayoutMetrics mm = good; mm.textMaxFraction = nan; expectBad("text fraction nan", mm); }
    { V2LayoutMetrics mm = good; mm.textMaxFraction = inf; expectBad("text fraction inf", mm); }
    { V2LayoutMetrics mm = good; mm.textFallbackDip = -1.0; expectBad("text fallback negative", mm); }
    { V2LayoutMetrics mm = good; mm.textFallbackDip = nan; expectBad("text fallback nan", mm); }
    { V2LayoutMetrics mm = good; mm.textFallbackDip = inf; expectBad("text fallback inf", mm); }
    { V2LayoutMetrics mm = good; mm.textMinDip = -1.0; expectBad("text min negative", mm); }
    { V2LayoutMetrics mm = good; mm.textMinDip = nan; expectBad("text min nan", mm); }
    { V2LayoutMetrics mm = good; mm.textMinDip = inf; expectBad("text min inf", mm); }
    { V2LayoutMetrics mm = good; mm.tileColumns = 0; expectBad("tile columns zero", mm); }
    { V2LayoutMetrics mm = good; mm.tileColumns = -1; expectBad("tile columns negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellWidthDip = 0.0; expectBad("tile width zero", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellWidthDip = -1.0; expectBad("tile width negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellWidthDip = nan; expectBad("tile width nan", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellWidthDip = inf; expectBad("tile width inf", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellHeightDip = 0.0; expectBad("tile height zero", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellHeightDip = -1.0; expectBad("tile height negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellHeightDip = nan; expectBad("tile height nan", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellHeightDip = inf; expectBad("tile height inf", mm); }
    { V2LayoutMetrics mm = good; mm.tileGapXDip = -1.0; expectBad("tile gap x negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileGapXDip = nan; expectBad("tile gap x nan", mm); }
    { V2LayoutMetrics mm = good; mm.tileGapYDip = -1.0; expectBad("tile gap y negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileGapYDip = inf; expectBad("tile gap y inf", mm); }
    { V2LayoutMetrics mm = good; mm.tileExistingSlots = -1; expectBad("existing slots negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileMaxRows = -1; expectBad("tile max rows negative", mm); }
    { V2LayoutMetrics mm = good; mm.tileOriginXDip = nan; expectBad("tile origin x nan", mm); }
    { V2LayoutMetrics mm = good; mm.tileOriginYDip = inf; expectBad("tile origin y inf", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellWidthDip = 1e308; mm.tileGapXDip = 1e308;
      expectBad("tile horizontal pitch overflow", mm); }
    { V2LayoutMetrics mm = good; mm.tileCellHeightDip = 1e308; mm.tileGapYDip = 1e308;
      expectBad("tile vertical pitch overflow", mm); }

    // A later valid call clears the previous error and replaces the output.
    V2LayoutPlan goodOut = before;
    V2LayoutError stale;
    stale.code = "invalid_metrics";
    stale.path = "$.stale";
    stale.detail = "stale";
    CHECK(PlanV2Layout(cat, snap, good, {}, goodOut, &stale));
    CHECK(stale.Ok());
    CHECK(stale.code.empty());
    CHECK(stale.path.empty());
    CHECK(stale.detail.empty());
    CHECK(goodOut.ok);
    CHECK(goodOut.rows.size() == 1);
    CHECK(goodOut.tiles.size() == 1);
    CHECK(!SamePlan(goodOut, before));

    // Null error pointer on failure must not crash and must preserve out.
    V2LayoutPlan nullErrOut = before;
    V2LayoutMetrics badColumns = good;
    badColumns.tileColumns = 0;
    CHECK(!PlanV2Layout(cat, snap, badColumns, {}, nullErrOut, nullptr));
    CHECK(SamePlan(nullErrOut, before));
}

static void TestEmptyTilesStillValidateMetrics() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2Snapshot empty = MakeSnapshot();
    V2LayoutPlan plan;
    V2LayoutError err;
    // Valid metrics + empty snapshot is a valid empty plan.
    CHECK(PlanV2Layout(cat, empty, MakeMetrics(), {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.rows.empty());
    CHECK(plan.tiles.empty());
    CHECK(plan.diagnostics.empty());

    const V2LayoutPlan before = MakeSentinelPlan();
    V2LayoutMetrics noColumns = MakeMetrics();
    noColumns.tileColumns = 0;
    V2LayoutPlan out = before;
    err.code = "stale";
    CHECK(!PlanV2Layout(cat, empty, noColumns, {}, out, &err));
    CHECK(err.code == "invalid_metrics");
    CHECK(SamePlan(out, before));

    V2LayoutMetrics negativeWidth = MakeMetrics();
    negativeWidth.tileCellWidthDip = -3.25;
    CHECK(!PlanV2Layout(cat, empty, negativeWidth, {}, out, &err));
    CHECK(err.code == "invalid_metrics");
    CHECK(SamePlan(out, before));
}

static void TestMalformedMeasurements() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2Snapshot snap = MakeSnapshot({MakeRow("p", "r", true, {TextItem("detail")})});
    const V2LayoutMetrics m = MakeMetrics();
    const V2LayoutPlan before = MakeSentinelPlan();
    const double nan = std::numeric_limits<double>::quiet_NaN();
    const double inf = std::numeric_limits<double>::infinity();

    auto expectBad = [&](const V2MeasuredWidths& widths) {
        V2LayoutPlan out = before;
        V2LayoutError err;
        const bool ok = PlanV2Layout(cat, snap, m, widths, out, &err);
        CHECK(!ok);
        CHECK(err.code == "invalid_measured_widths");
        CHECK(!err.Ok());
        CHECK(SamePlan(out, before));
    };
    expectBad({{"p", "r", "detail", -1.0}});
    expectBad({{"p", "r", "detail", nan}});
    expectBad({{"p", "r", "detail", inf}});
    expectBad({{"p", "r", "detail", 40.0}, {"p", "r", "detail", 41.0}}); // duplicate key
}

static void TestInvalidModelInputsAtomic() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2LayoutMetrics m = MakeMetrics();
    const V2LayoutPlan before = MakeSentinelPlan();

    auto expectFailure = [&](const char* expectedCode, const CatalogSnapshot& c,
                             const V2Snapshot& s) {
        V2LayoutPlan out = before;
        V2LayoutError err;
        const bool ok = PlanV2Layout(c, s, m, {}, out, &err);
        const bool passed = !ok && err.code == expectedCode && !err.Ok() && SamePlan(out, before);
        CHECK(passed);
        if (!passed) {
            std::printf("  expected %s: ok=%d code=%s detail=%s\n", expectedCode, ok ? 1 : 0,
                        err.code.c_str(), err.detail.c_str());
        }
    };

    {
        V2SnapshotRow row = MakeRow("p", "r", true, {IconItem("lead")});
        row.templateId = "missing-template";
        expectFailure("invalid_snapshot", cat, MakeSnapshot({row}));
    }
    {
        V2SnapshotItem item = IconItem("lead");
        item.primitive = "missing.primitive";
        expectFailure("invalid_snapshot", cat, MakeSnapshot({MakeRow("p", "r", true, {item})}));
    }
    {
        V2SnapshotItem item = IconItem("lead");
        item.primitive = "button.icon"; // catalog kernel is ButtonIcon, item claims Icon
        expectFailure("invalid_snapshot", cat, MakeSnapshot({MakeRow("p", "r", true, {item})}));
    }
    expectFailure("invalid_snapshot", cat, MakeSnapshot({MakeRow("p", "r", true, {})}));
    expectFailure("invalid_snapshot", cat,
                  MakeSnapshot({MakeRow("p", "r", true, {IconItem("lead"), IconItem("lead")})}));
    expectFailure("invalid_snapshot", cat,
                  MakeSnapshot({MakeRow("p", "r", true, {IconItem("a"), IconItem("b"),
                                                          IconItem("c"), IconItem("d"),
                                                          IconItem("e")})}));
    expectFailure("invalid_snapshot", cat,
                  MakeSnapshot({MakeRow("p", "r", true,
                                        {SliderItem("first", true), SliderItem("second", true)})}));
    {
        const CatalogSnapshot badPreset = MakeCatalog(300, 200);
        expectFailure("invalid_catalog", badPreset,
                      MakeSnapshot({MakeRow("p", "r", true, {SliderItem("main", true)})}));
    }
    {
        const CatalogSnapshot outsideKernel = MakeCatalog(500, 600);
        expectFailure("invalid_catalog", outsideKernel,
                      MakeSnapshot({MakeRow("p", "r", true, {SliderItem("main", true)})}));
    }
    {
        V2SnapshotTile badTile =
            MakeTile("p", "t", true, V2TileKind::Action, false, "Bad tile", "X");
        badTile.kind = static_cast<V2TileKind>(99);
        expectFailure("invalid_snapshot", cat, MakeSnapshot({}, {badTile}));
    }
}

static std::vector<V2SnapshotTile> MakeOrderedTiles(size_t count) {
    std::vector<V2SnapshotTile> tiles;
    tiles.reserve(count);
    for (size_t i = 0; i < count; ++i) {
        const V2TileKind kind = static_cast<V2TileKind>(i % 3);
        const std::string provider = (i % 2 == 0) ? "local.fan" : "other.app";
        const std::string id = "tile-" + std::to_string(i);
        const std::string title = "Tile " + std::to_string(i);
        const std::string glyph(1, static_cast<char>('A' + static_cast<int>(i % 26)));
        tiles.push_back(MakeTile(provider, id, true, kind, (i % 2 == 0), title, glyph));
    }
    return tiles;
}

static void TestTileGeometryForOneFourSixteen() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.tileColumns = 3;
    m.tileCellWidthDip = 160.0;
    m.tileCellHeightDip = 92.0;
    m.tileGapXDip = 8.0;
    m.tileGapYDip = 12.0;
    m.tileExistingSlots = 5;
    m.tileOriginXDip = 0.0;
    m.tileOriginYDip = 0.0;
    const double pitchX = 160.0 + 8.0;
    const double pitchY = 92.0 + 12.0;

    for (size_t count : {size_t{1}, size_t{4}, size_t{16}}) {
        const std::vector<V2SnapshotTile> tiles = MakeOrderedTiles(count);
        V2LayoutPlan plan;
        V2LayoutError err;
        CHECK(PlanV2Layout(cat, MakeSnapshot({}, tiles), m, {}, plan, &err));
        CHECK(err.Ok());
        CHECK(plan.ok);
        CHECK(plan.rows.empty());
        CHECK(plan.diagnostics.empty());
        CHECK(plan.tiles.size() == count);
        if (plan.tiles.size() != count) continue;
        for (size_t i = 0; i < count; ++i) {
            const V2TileLayout& got = plan.tiles[i];
            const V2SnapshotTile& src = tiles[i];
            const int64_t idx = 5 + static_cast<int64_t>(i);
            const int64_t row = idx / 3;
            const int64_t col = idx % 3;
            CHECK(got.provider == src.provider);
            CHECK(got.tileId == src.id);
            CHECK(got.kind == src.kind);
            CHECK(got.glyph == src.glyph);
            CHECK(got.title == src.title);
            const bool expectedActive = (src.kind == V2TileKind::Action) ? false : src.active;
            CHECK(got.active == expectedActive);
            CHECK(got.online);
            CHECK(got.effectiveEnabled);
            CHECK(got.slotIndex == idx);
            CHECK(got.row == row);
            CHECK(got.col == col);
            CHECK_NEAR(got.xDip, static_cast<double>(col) * pitchX);
            CHECK_NEAR(got.yDip, static_cast<double>(row) * pitchY);
            CHECK_NEAR(got.widthDip, m.tileCellWidthDip);
            CHECK_NEAR(got.heightDip, m.tileCellHeightDip);
        }
    }
}

static void TestTileOfflineCompactionAndOrigin() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.tileColumns = 3;
    m.tileCellWidthDip = 160.0;
    m.tileCellHeightDip = 92.0;
    m.tileGapXDip = 8.0;
    m.tileGapYDip = 12.0;
    m.tileExistingSlots = 2;
    m.tileOriginXDip = 7.5;
    m.tileOriginYDip = 11.25;

    V2SnapshotTile t0 =
        MakeTile("local.fan", "tile.a", true, V2TileKind::Toggle, true, "Toggle A", "A");
    V2SnapshotTile t1 = MakeTile("local.fan", "tile.offline.1", false, V2TileKind::Action, false,
                                 "Offline One", "B");
    V2SnapshotTile t2 =
        MakeTile("other.app", "tile.b", true, V2TileKind::ToggleSplit, true, "Split B", "C");
    V2SnapshotTile t3 = MakeTile("other.app", "tile.offline.2", false, V2TileKind::Toggle, true,
                                 "Offline Two", "D");
    V2SnapshotTile t4 =
        MakeTile("other.app", "tile.c", true, V2TileKind::Action, false, "Action C", "E");
    t4.active = true; // malformed stray active on an action must still emit active=false
    t4.hasActive = true;

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, MakeSnapshot({}, {t0, t1, t2, t3, t4}), m, {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.rows.empty());
    CHECK(plan.diagnostics.empty()); // offline omission is not a row diagnostic
    CHECK(plan.tiles.size() == 3);
    if (plan.tiles.size() != 3) return;

    // Online tiles are compacted: emitted i = 0,1,2 => slots 2,3,4.
    const V2TileLayout& a = plan.tiles[0];
    CHECK(a.provider == "local.fan");
    CHECK(a.tileId == "tile.a");
    CHECK(a.kind == V2TileKind::Toggle);
    CHECK(a.glyph == "A");
    CHECK(a.title == "Toggle A");
    CHECK(a.active);
    CHECK(a.online);
    CHECK(a.effectiveEnabled);
    CHECK(a.slotIndex == 2);
    CHECK(a.row == 0);
    CHECK(a.col == 2);
    CHECK_NEAR(a.xDip, 7.5 + 2.0 * 168.0); // 343.5
    CHECK_NEAR(a.yDip, 11.25);
    CHECK_NEAR(a.widthDip, 160.0);
    CHECK_NEAR(a.heightDip, 92.0);

    const V2TileLayout& b = plan.tiles[1];
    CHECK(b.provider == "other.app");
    CHECK(b.tileId == "tile.b");
    CHECK(b.kind == V2TileKind::ToggleSplit);
    CHECK(b.glyph == "C");
    CHECK(b.title == "Split B");
    CHECK(b.active);
    CHECK(b.online);
    CHECK(b.effectiveEnabled);
    CHECK(b.slotIndex == 3);
    CHECK(b.row == 1);
    CHECK(b.col == 0);
    CHECK_NEAR(b.xDip, 7.5);
    CHECK_NEAR(b.yDip, 11.25 + 104.0); // 115.25

    const V2TileLayout& c = plan.tiles[2];
    CHECK(c.provider == "other.app");
    CHECK(c.tileId == "tile.c");
    CHECK(c.kind == V2TileKind::Action);
    CHECK(c.glyph == "E");
    CHECK(c.title == "Action C");
    CHECK(!c.active);
    CHECK(c.online);
    CHECK(c.effectiveEnabled);
    CHECK(c.slotIndex == 4);
    CHECK(c.row == 1);
    CHECK(c.col == 1);
    CHECK_NEAR(c.xDip, 7.5 + 168.0); // 175.5
    CHECK_NEAR(c.yDip, 115.25);
}

static void TestTileCapacityOmitsClippedWithDiagnostic() {
    const CatalogSnapshot cat = MakeCatalog();
    const std::vector<V2SnapshotTile> tiles = MakeOrderedTiles(3);

    // Actual WinControlBar flyout case: 3x3 visible grid, 7 native/operator
    // slots already occupied, Provider publishes 3 tiles. Only idx 7 and 8 fit;
    // idx 9 would be row 3 outside the visible canvas and must be omitted.
    V2LayoutMetrics m = MakeMetrics();
    m.tileExistingSlots = 7;
    m.tileMaxRows = 3;
    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, MakeSnapshot({}, tiles), m, {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.tiles.size() == 2);
    CHECK(plan.diagnostics.size() == 1);
    if (plan.tiles.size() == 2) {
        CHECK(plan.tiles[0].tileId == "tile-0" && plan.tiles[0].slotIndex == 7);
        CHECK(plan.tiles[0].row == 2 && plan.tiles[0].col == 1);
        CHECK(plan.tiles[1].tileId == "tile-1" && plan.tiles[1].slotIndex == 8);
        CHECK(plan.tiles[1].row == 2 && plan.tiles[1].col == 2);
    }
    if (plan.diagnostics.size() == 1) {
        CHECK(plan.diagnostics[0].code == "tile_no_room");
        CHECK(plan.diagnostics[0].provider == "local.fan");
        CHECK(plan.diagnostics[0].row == "tile-2");
    }

    // Full 3x3 native page: no free slot, all Provider tiles diagnosed and none
    // emitted outside the viewport. (tileMaxRows=0 means legacy unbounded pure
    // planner mode; Hook always injects a measured value >= 1.)
    m.tileExistingSlots = 9;
    V2LayoutPlan full;
    V2LayoutError ferr;
    CHECK(PlanV2Layout(cat, MakeSnapshot({}, tiles), m, {}, full, &ferr));
    CHECK(ferr.Ok() && full.ok);
    CHECK(full.tiles.empty());
    CHECK(full.diagnostics.size() == 3);
    for (size_t i = 0; i < full.diagnostics.size(); ++i) {
        const auto& d = full.diagnostics[i];
        CHECK(d.code == "tile_no_room");
        CHECK(d.provider == ((i % 2 == 0) ? "local.fan" : "other.app"));
        CHECK(d.row == "tile-" + std::to_string(i));
    }
}

static void TestTileGeometryOverflowIsFatalAndAtomic() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.tileColumns = 2;
    m.tileCellWidthDip = 1e308;
    m.tileGapXDip = 0.0;
    m.tileExistingSlots = 0;
    m.tileOriginXDip = 1e308;
    m.tileOriginYDip = 0.0;

    const std::vector<V2SnapshotTile> tiles = {
        MakeTile("p", "tile.0", true, V2TileKind::Action, false, "Zero", "A"),
        MakeTile("p", "tile.1", true, V2TileKind::Toggle, true, "One", "B")};
    const V2LayoutPlan before = MakeSentinelPlan();
    V2LayoutPlan out = before;
    V2LayoutError err;
    CHECK(!PlanV2Layout(cat, MakeSnapshot({}, tiles), m, {}, out, &err));
    CHECK(err.code == "invalid_metrics"); // second tile's x = 1e308 + 1e308 -> inf
    CHECK(!err.Ok());
    CHECK(SamePlan(out, before));
}

static void TestFractionalBudgetNeverExceedsAvailable() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("local.fan", "fractional", true,
                 {IconItem("lead"), SliderItem("main", true), ButtonItem("go")})});
    long long mounted = 0;
    long long skipped = 0;
    for (int k = 0; k <= 120; ++k) {
        V2LayoutMetrics m = MakeMetrics();
        m.rowAvailableWidthDip = 170.0 + static_cast<double>(k) * 0.1;
        m.horizontalGapDip = 7.4;
        m.iconWidthDip = 24.3;
        m.buttonWidthDip = 32.7;
        m.sliderMinDip = 96;
        m.sliderMaxDip = 480;
        V2LayoutPlan plan;
        V2LayoutError err;
        CHECK(PlanV2Layout(cat, snap, m, {}, plan, &err));
        CHECK(err.Ok());
        CHECK(plan.ok);
        if (plan.rows.empty()) {
            ++skipped;
            CHECK(plan.diagnostics.size() == 1);
            continue;
        }
        ++mounted;
        CHECK(plan.rows.size() == 1);
        if (plan.rows.size() != 1 || plan.rows[0].items.size() != 3) continue;
        const V2RowLayout& r = plan.rows[0];
        CHECK(r.totalWidthDip <= m.rowAvailableWidthDip); // exact, no epsilon allowance
        CHECK(std::isfinite(r.totalWidthDip));
        CHECK(std::isfinite(r.remainingWidthDip));
        CHECK(r.remainingWidthDip >= 0.0);
        CHECK_NEAR(r.remainingWidthDip, m.rowAvailableWidthDip - r.totalWidthDip);
        CHECK_NEAR(r.items[0].widthDip, 24.3);
        CHECK_NEAR(r.items[2].widthDip, 32.7);
        CHECK(std::isfinite(r.items[1].widthDip));
        CHECK(r.items[1].widthDip >= 96.0 - 1e-12);
        CHECK(r.items[1].widthDip <= 480.0 + 1e-12);
        CHECK(r.justify == V2RowJustify::Start);
        CHECK_NEAR(r.frameHeightDip, 42.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, r.remainingWidthDip);
        CHECK_NEAR(r.gapDip, 7.4);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 24.3 + 7.4);
        CHECK_NEAR(r.items[2].xDip, r.items[1].xDip + r.items[1].widthDip + 7.4);
        CHECK_NEAR(r.items[2].xDip + r.items[2].widthDip, r.totalWidthDip);
        CHECK_NEAR(r.leadingInsetDip + r.totalWidthDip + r.trailingInsetDip,
                   m.rowAvailableWidthDip);
        const double reconstructed = r.items[0].widthDip + 7.4 + r.items[1].widthDip + 7.4 +
                                     r.items[2].widthDip;
        CHECK_NEAR(r.totalWidthDip, reconstructed);
    }
    // All 121 fractional widths leave a residual in [98.2, 110.2], above the
    // 96 DIP minimum, so every row must mount and none may round past the cap.
    CHECK(mounted == 121);
    CHECK(skipped == 0);
}

static void TestFrameHeightAndJustifyFromCatalog() {
    CatalogSnapshot cat = MakeCatalog();
    for (CatalogTemplate& t : cat.templates) {
        if (t.id == "inline-slider") t.frame.heightDip = 44;
        else if (t.id == "flex-left") t.frame.heightDip = 48;
        else if (t.id == "flex-fill") t.frame.heightDip = 52;
    }
    const V2LayoutMetrics m = MakeMetrics();
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("p.fixed", "row.fixed", true,
                 {IconItem("lead"), SliderItem("main", true), TextItem("detail", "2400 RPM")},
                 "inline-slider"),
         MakeRow("p.start", "row.start", true, {IconItem("lead")}, "flex-left"),
         MakeRow("p.between", "row.between", true, {IconItem("lead")}, "flex-fill")});

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {{"p.fixed", "row.fixed", "detail", 100.0}}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.diagnostics.empty());
    CHECK(plan.rows.size() == 3);
    if (plan.rows.size() != 3) return;

    const V2RowLayout& fixed = plan.rows[0];
    CHECK(fixed.templateId == "inline-slider");
    CHECK(fixed.justify == V2RowJustify::Start);
    CHECK_NEAR(fixed.frameHeightDip, 44.0);
    CHECK_NEAR(fixed.totalWidthDip, 500.0);
    CHECK_NEAR(fixed.remainingWidthDip, 0.0);
    CHECK_NEAR(fixed.leadingInsetDip, 0.0);
    CHECK_NEAR(fixed.trailingInsetDip, 0.0);
    CHECK_NEAR(fixed.gapDip, 8.0);
    if (fixed.items.size() == 3) {
        CHECK_NEAR(fixed.items[0].xDip, 0.0);
        CHECK_NEAR(fixed.items[1].xDip, 32.0);
        CHECK_NEAR(fixed.items[2].xDip, 400.0);
    }

    const V2RowLayout& start = plan.rows[1];
    CHECK(start.templateId == "flex-left");
    CHECK(start.justify == V2RowJustify::Start);
    CHECK_NEAR(start.frameHeightDip, 48.0);
    CHECK_NEAR(start.totalWidthDip, 24.0);
    CHECK_NEAR(start.remainingWidthDip, 476.0);
    CHECK_NEAR(start.leadingInsetDip, 0.0);
    CHECK_NEAR(start.trailingInsetDip, 476.0);
    CHECK_NEAR(start.gapDip, 0.0);
    if (start.items.size() == 1) CHECK_NEAR(start.items[0].xDip, 0.0);

    const V2RowLayout& between = plan.rows[2];
    CHECK(between.templateId == "flex-fill");
    CHECK(between.justify == V2RowJustify::SpaceBetween);
    CHECK_NEAR(between.frameHeightDip, 52.0);
    CHECK_NEAR(between.totalWidthDip, 24.0);
    CHECK_NEAR(between.remainingWidthDip, 476.0);
    CHECK_NEAR(between.leadingInsetDip, 238.0);
    CHECK_NEAR(between.trailingInsetDip, 238.0);
    CHECK_NEAR(between.gapDip, 0.0);
    if (between.items.size() == 1) {
        CHECK_NEAR(between.items[0].xDip, 238.0);
        CHECK_NEAR(between.items[0].xDip + between.items[0].widthDip, 262.0);
    }
    CHECK_NEAR(between.leadingInsetDip + between.totalWidthDip + between.trailingInsetDip,
               m.rowAvailableWidthDip);
}

static void TestPlannerRejectsInvalidTemplateFrameAndJustify() {
    const V2Snapshot snapFlex =
        MakeSnapshot({MakeRow("p", "r", true, {IconItem("lead")}, "flex-left")});
    const V2Snapshot snapFixed =
        MakeSnapshot({MakeRow("p", "r", true, {IconItem("lead")}, "inline-slider")});
    const V2LayoutMetrics m = MakeMetrics();
    const V2LayoutPlan before = MakeSentinelPlan();

    auto expectFailure = [&](const char* code, const CatalogSnapshot& c, const V2Snapshot& s) {
        V2LayoutPlan out = before;
        V2LayoutError err;
        const bool ok = PlanV2Layout(c, s, m, {}, out, &err);
        const bool passed = !ok && err.code == code && !err.Ok() && SamePlan(out, before);
        CHECK(passed);
        if (!passed) {
            std::printf("  expected %s: ok=%d code=%s detail=%s\n", code, ok ? 1 : 0,
                        err.code.c_str(), err.detail.c_str());
        }
    };

    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "flex-left") t.frame.mode = static_cast<CatalogFrameMode>(1);
        expectFailure("invalid_catalog", c, snapFlex);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "flex-left") t.frame.heightDip = 0;
        expectFailure("invalid_catalog", c, snapFlex);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "flex-left") t.frame.heightDip = 513;
        expectFailure("invalid_catalog", c, snapFlex);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "flex-left") t.frame.heightDip = -1;
        expectFailure("invalid_catalog", c, snapFlex);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "flex-left") t.justify = static_cast<CatalogFlexJustify>(2);
        expectFailure("invalid_catalog", c, snapFlex);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "inline-slider") t.frame.heightDip = 0;
        expectFailure("invalid_catalog", c, snapFixed);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "inline-slider") t.frame.heightDip = 600;
        expectFailure("invalid_catalog", c, snapFixed);
    }
    {
        CatalogSnapshot c = MakeCatalog();
        for (CatalogTemplate& t : c.templates)
            if (t.id == "inline-slider") t.frame.mode = static_cast<CatalogFrameMode>(7);
        expectFailure("invalid_catalog", c, snapFixed);
    }
}

static void TestFlexLeftStrictFixedOnly() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 66.0;
    m.horizontalGapDip = 10.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 32.0;

    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("p.flex", "pair", true, {IconItem("lead"), ButtonItem("btn")}, "flex-left"),
         MakeRow("p.flex", "solo", true, {IconItem("lead")}, "flex-left"),
         MakeRow("p.fixed", "pair.fixed", true, {IconItem("lead"), ButtonItem("btn")},
                 "inline-slider")});

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.rows.size() == 2);
    CHECK(plan.diagnostics.size() == 1);
    if (plan.diagnostics.size() == 1) {
        CHECK(plan.diagnostics[0].code == "row_no_room");
        CHECK(plan.diagnostics[0].provider == "p.flex");
        CHECK(plan.diagnostics[0].row == "pair");
    }
    if (plan.rows.size() == 2) {
        CHECK(plan.rows[0].rowId == "solo");
        CHECK(plan.rows[0].justify == V2RowJustify::Start);
        CHECK_NEAR(plan.rows[0].frameHeightDip, 42.0);
        CHECK_NEAR(plan.rows[0].totalWidthDip, 24.0);
        CHECK_NEAR(plan.rows[0].remainingWidthDip, 42.0);
        CHECK_NEAR(plan.rows[0].leadingInsetDip, 0.0);
        CHECK_NEAR(plan.rows[0].trailingInsetDip, 42.0);
        CHECK_NEAR(plan.rows[0].gapDip, 0.0);
        if (plan.rows[0].items.size() == 1) CHECK_NEAR(plan.rows[0].items[0].xDip, 0.0);

        const V2RowLayout& fixed = plan.rows[1];
        CHECK(fixed.rowId == "pair.fixed");
        CHECK(fixed.templateId == "inline-slider");
        CHECK(fixed.justify == V2RowJustify::Start);
        CHECK_NEAR(fixed.frameHeightDip, 42.0);
        CHECK_NEAR(fixed.totalWidthDip, 66.0);
        CHECK_NEAR(fixed.remainingWidthDip, 0.0);
        CHECK_NEAR(fixed.leadingInsetDip, 0.0);
        CHECK_NEAR(fixed.trailingInsetDip, 0.0);
        CHECK_NEAR(fixed.gapDip, 10.0);
        if (fixed.items.size() == 2) {
            CHECK_NEAR(fixed.items[0].xDip, 0.0);
            CHECK_NEAR(fixed.items[1].xDip, 34.0);
            CHECK_NEAR(fixed.items[1].xDip + fixed.items[1].widthDip, 66.0);
        }
    }

    // One DIP above the strict fixed-only total (66) mounts with trailing 1.
    m.rowAvailableWidthDip = 67.0;
    V2LayoutPlan over;
    CHECK(PlanV2Layout(cat, snap, m, {}, over, &err));
    CHECK(err.Ok());
    CHECK(over.ok);
    CHECK(over.diagnostics.empty());
    CHECK(over.rows.size() == 3);
    if (over.rows.size() == 3 && over.rows[0].items.size() == 2) {
        const V2RowLayout& r = over.rows[0];
        CHECK(r.rowId == "pair");
        CHECK(r.justify == V2RowJustify::Start);
        CHECK_NEAR(r.totalWidthDip, 66.0);
        CHECK_NEAR(r.remainingWidthDip, 1.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, 1.0);
        CHECK_NEAR(r.gapDip, 10.0);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 34.0);
        CHECK_NEAR(r.items[1].xDip + r.items[1].widthDip, 66.0);
        CHECK_NEAR(r.leadingInsetDip + r.totalWidthDip + r.trailingInsetDip, 67.0);
    }

    // A single fixed-width flex-left item is also strict: equality rejects.
    const V2Snapshot solo =
        MakeSnapshot({MakeRow("p.flex", "solo", true, {IconItem("lead")}, "flex-left")});
    m.rowAvailableWidthDip = 24.0;
    V2LayoutPlan soloExact = MakeSentinelPlan();
    const V2LayoutPlan soloBefore = soloExact;
    CHECK(PlanV2Layout(cat, solo, m, {}, soloExact, &err));
    CHECK(err.Ok() && soloExact.ok);
    CHECK(soloExact.rows.empty());
    CHECK(soloExact.diagnostics.size() == 1);
    if (soloExact.diagnostics.size() == 1) {
        CHECK(soloExact.diagnostics[0].code == "row_no_room");
        CHECK(soloExact.diagnostics[0].row == "solo");
    }
    CHECK(!SamePlan(soloExact, soloBefore));

    m.rowAvailableWidthDip = 25.0;
    V2LayoutPlan soloOver;
    CHECK(PlanV2Layout(cat, solo, m, {}, soloOver, &err));
    CHECK(err.Ok() && soloOver.ok);
    CHECK(soloOver.rows.size() == 1);
    if (soloOver.rows.size() == 1 && soloOver.rows[0].items.size() == 1) {
        const V2RowLayout& r = soloOver.rows[0];
        CHECK_NEAR(r.totalWidthDip, 24.0);
        CHECK_NEAR(r.remainingWidthDip, 1.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, 1.0);
        CHECK_NEAR(r.gapDip, 0.0);
        CHECK_NEAR(r.items[0].xDip, 0.0);
    }

    // The fixed inline-slider template still accepts an exact single-item fit.
    const V2Snapshot fixedSolo = MakeSnapshot(
        {MakeRow("p.fixed", "solo.fixed", true, {IconItem("lead")}, "inline-slider")});
    m.rowAvailableWidthDip = 24.0;
    V2LayoutPlan fixedExact;
    CHECK(PlanV2Layout(cat, fixedSolo, m, {}, fixedExact, &err));
    CHECK(err.Ok() && fixedExact.ok);
    CHECK(fixedExact.diagnostics.empty());
    CHECK(fixedExact.rows.size() == 1);
    if (fixedExact.rows.size() == 1) {
        CHECK_NEAR(fixedExact.rows[0].totalWidthDip, 24.0);
        CHECK_NEAR(fixedExact.rows[0].remainingWidthDip, 0.0);
        CHECK_NEAR(fixedExact.rows[0].trailingInsetDip, 0.0);
    }
}

static void TestFlexLeftFillSliderStrict() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    m.rowAvailableWidthDip = 172.0;
    m.horizontalGapDip = 10.0;
    m.iconWidthDip = 24.0;
    m.buttonWidthDip = 32.0;
    m.sliderMinDip = 96;
    m.sliderMaxDip = 480;

    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("p.flex", "fill", true,
                 {IconItem("lead"), SliderItem("main", true), ButtonItem("btn")}, "flex-left")});

    // Necessary width = 24 + 10 + 96 + 10 + 32 = 172. Equality and 171 reject.
    V2LayoutPlan equal = MakeSentinelPlan();
    const V2LayoutPlan equalBefore = equal;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, equal, &err));
    CHECK(err.Ok());
    CHECK(equal.ok);
    CHECK(equal.rows.empty());
    CHECK(equal.diagnostics.size() == 1);
    if (equal.diagnostics.size() == 1) {
        CHECK(equal.diagnostics[0].code == "row_no_room");
        CHECK(equal.diagnostics[0].provider == "p.flex");
        CHECK(equal.diagnostics[0].row == "fill");
    }
    CHECK(!SamePlan(equal, equalBefore));

    m.rowAvailableWidthDip = 171.0;
    V2LayoutPlan shortByOne;
    CHECK(PlanV2Layout(cat, snap, m, {}, shortByOne, &err));
    CHECK(err.Ok() && shortByOne.ok);
    CHECK(shortByOne.rows.empty());
    CHECK(shortByOne.diagnostics.size() == 1);
    if (shortByOne.diagnostics.size() == 1) {
        CHECK(shortByOne.diagnostics[0].code == "row_no_room");
    }

    // One DIP above the necessary width: slider absorbs the residual (97),
    // and the row may fill the available width exactly after the min check.
    m.rowAvailableWidthDip = 173.0;
    V2LayoutPlan over;
    CHECK(PlanV2Layout(cat, snap, m, {}, over, &err));
    CHECK(err.Ok());
    CHECK(over.ok);
    CHECK(over.diagnostics.empty());
    CHECK(over.rows.size() == 1);
    if (over.rows.size() == 1 && over.rows[0].items.size() == 3) {
        const V2RowLayout& r = over.rows[0];
        CHECK(r.justify == V2RowJustify::Start);
        CHECK_NEAR(r.frameHeightDip, 42.0);
        CHECK_NEAR(r.items[0].widthDip, 24.0);
        CHECK_NEAR(r.items[1].widthDip, 97.0);
        CHECK(r.items[1].lengthWasFill);
        CHECK_NEAR(r.items[2].widthDip, 32.0);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 34.0);
        CHECK_NEAR(r.items[2].xDip, 141.0);
        CHECK_NEAR(r.items[2].xDip + r.items[2].widthDip, 173.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.gapDip, 10.0);
        CHECK_NEAR(r.trailingInsetDip, 0.0);
        CHECK_NEAR(r.totalWidthDip, 173.0);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
    }

    // A single fill slider is strict on its minimum (96): equality rejects.
    const V2Snapshot singleFill = MakeSnapshot(
        {MakeRow("p.flex", "single.fill", true, {SliderItem("main", true)}, "flex-left")});
    m.rowAvailableWidthDip = 96.0;
    V2LayoutPlan singleExact;
    CHECK(PlanV2Layout(cat, singleFill, m, {}, singleExact, &err));
    CHECK(err.Ok() && singleExact.ok);
    CHECK(singleExact.rows.empty());
    CHECK(singleExact.diagnostics.size() == 1);
    if (singleExact.diagnostics.size() == 1) {
        CHECK(singleExact.diagnostics[0].code == "row_no_room");
    }
    m.rowAvailableWidthDip = 96.5;
    V2LayoutPlan singleOver;
    CHECK(PlanV2Layout(cat, singleFill, m, {}, singleOver, &err));
    CHECK(err.Ok() && singleOver.ok);
    CHECK(singleOver.rows.size() == 1);
    if (singleOver.rows.size() == 1 && singleOver.rows[0].items.size() == 1) {
        const V2RowLayout& r = singleOver.rows[0];
        CHECK_NEAR(r.items[0].widthDip, 96.5);
        CHECK(r.items[0].lengthWasFill);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, 0.0);
        CHECK_NEAR(r.gapDip, 0.0);
        CHECK_NEAR(r.totalWidthDip, 96.5);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
    }

    // Residual above the slider maximum clamps: 760 - (24+10+10+32) = 684,
    // clamped to metrics max 300 => total 376, trailing blank 384.
    m.rowAvailableWidthDip = 760.0;
    m.sliderMaxDip = 300;
    V2LayoutPlan capped;
    CHECK(PlanV2Layout(cat, snap, m, {}, capped, &err));
    CHECK(err.Ok() && capped.ok);
    CHECK(capped.rows.size() == 1);
    if (capped.rows.size() == 1 && capped.rows[0].items.size() == 3) {
        const V2RowLayout& r = capped.rows[0];
        CHECK(r.justify == V2RowJustify::Start);
        CHECK_NEAR(r.items[0].widthDip, 24.0);
        CHECK_NEAR(r.items[1].widthDip, 300.0);
        CHECK(r.items[1].lengthWasFill);
        CHECK_NEAR(r.items[2].widthDip, 32.0);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 34.0);
        CHECK_NEAR(r.items[2].xDip, 344.0);
        CHECK_NEAR(r.items[2].xDip + r.items[2].widthDip, 376.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.gapDip, 10.0);
        CHECK_NEAR(r.trailingInsetDip, 384.0);
        CHECK_NEAR(r.totalWidthDip, 376.0);
        CHECK_NEAR(r.remainingWidthDip, 384.0);
        CHECK_NEAR(r.leadingInsetDip + r.totalWidthDip + r.trailingInsetDip, 760.0);
    }
}

static void TestFlexFillSpaceBetweenGeometry() {
    const CatalogSnapshot cat = MakeCatalog();
    V2LayoutMetrics m = MakeMetrics();
    V2LayoutError err;

    // n = 4: S = 24+120+80+36 = 260; slack 240 split over 3 blanks = 80 each.
    const V2Snapshot snap4 = MakeSnapshot(
        {MakeRow("p.between", "four", true,
                 {IconItem("lead"), SliderItem("main", false, 120), TextItem("detail"),
                  ButtonItem("go")},
                 "flex-fill")});
    V2LayoutPlan p4;
    CHECK(PlanV2Layout(cat, snap4, m, {{"p.between", "four", "detail", 80.0}}, p4, &err));
    CHECK(err.Ok());
    CHECK(p4.ok);
    CHECK(p4.diagnostics.empty());
    CHECK(p4.rows.size() == 1);
    if (p4.rows.size() == 1 && p4.rows[0].items.size() == 4) {
        const V2RowLayout& r = p4.rows[0];
        CHECK(r.justify == V2RowJustify::SpaceBetween);
        CHECK_NEAR(r.frameHeightDip, 42.0);
        CHECK_NEAR(r.items[0].widthDip, 24.0);
        CHECK_NEAR(r.items[1].widthDip, 120.0);
        CHECK_NEAR(r.items[2].widthDip, 80.0);
        CHECK_NEAR(r.items[3].widthDip, 36.0);
        CHECK(!r.items[1].lengthWasFill);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 104.0);
        CHECK_NEAR(r.items[2].xDip, 304.0);
        CHECK_NEAR(r.items[3].xDip, 464.0);
        CHECK_NEAR(r.items[3].xDip + r.items[3].widthDip, 500.0);
        CHECK_NEAR(r.gapDip, 80.0);
        CHECK(r.gapDip != 8.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, 0.0);
        CHECK_NEAR(r.totalWidthDip, 500.0);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
    }

    // n = 2 at 200: S = 60, one blank = 140, first left / last right.
    m.rowAvailableWidthDip = 200.0;
    const V2Snapshot snap2 = MakeSnapshot(
        {MakeRow("p.between", "two", true, {IconItem("lead"), ButtonItem("go")}, "flex-fill")});
    V2LayoutPlan p2;
    CHECK(PlanV2Layout(cat, snap2, m, {}, p2, &err));
    CHECK(err.Ok() && p2.ok);
    CHECK(p2.rows.size() == 1);
    if (p2.rows.size() == 1 && p2.rows[0].items.size() == 2) {
        const V2RowLayout& r = p2.rows[0];
        CHECK(r.justify == V2RowJustify::SpaceBetween);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 164.0);
        CHECK_NEAR(r.items[1].xDip + r.items[1].widthDip, 200.0);
        CHECK_NEAR(r.gapDip, 140.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, 0.0);
        CHECK_NEAR(r.totalWidthDip, 200.0);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
    }

    // n = 1: centered with equal leading and trailing slack.
    const V2Snapshot snap1 = MakeSnapshot(
        {MakeRow("p.between", "one.icon", true, {IconItem("lead")}, "flex-fill"),
         MakeRow("p.between", "one.button", true, {ButtonItem("go")}, "flex-fill"),
         MakeRow("p.between", "one.slider", true, {SliderItem("main", false, 120)}, "flex-fill")});
    V2LayoutPlan p1;
    CHECK(PlanV2Layout(cat, snap1, m, {}, p1, &err));
    CHECK(err.Ok() && p1.ok);
    CHECK(p1.diagnostics.empty());
    CHECK(p1.rows.size() == 3);
    if (p1.rows.size() == 3) {
        const V2RowLayout& r0 = p1.rows[0];
        CHECK(r0.justify == V2RowJustify::SpaceBetween);
        CHECK_NEAR(r0.frameHeightDip, 42.0);
        CHECK_NEAR(r0.items[0].widthDip, 24.0);
        CHECK_NEAR(r0.leadingInsetDip, 88.0);
        CHECK_NEAR(r0.trailingInsetDip, 88.0);
        CHECK_NEAR(r0.gapDip, 0.0);
        CHECK_NEAR(r0.totalWidthDip, 24.0);
        CHECK_NEAR(r0.remainingWidthDip, 176.0);
        CHECK_NEAR(r0.items[0].xDip, 88.0);
        CHECK_NEAR(r0.leadingInsetDip + r0.totalWidthDip + r0.trailingInsetDip, 200.0);

        const V2RowLayout& r1 = p1.rows[1];
        CHECK_NEAR(r1.items[0].widthDip, 36.0);
        CHECK_NEAR(r1.leadingInsetDip, 82.0);
        CHECK_NEAR(r1.trailingInsetDip, 82.0);
        CHECK_NEAR(r1.gapDip, 0.0);
        CHECK_NEAR(r1.totalWidthDip, 36.0);
        CHECK_NEAR(r1.remainingWidthDip, 164.0);
        CHECK_NEAR(r1.items[0].xDip, 82.0);

        const V2RowLayout& r2 = p1.rows[2];
        CHECK_NEAR(r2.items[0].widthDip, 120.0);
        CHECK_NEAR(r2.leadingInsetDip, 40.0);
        CHECK_NEAR(r2.trailingInsetDip, 40.0);
        CHECK_NEAR(r2.gapDip, 0.0);
        CHECK_NEAR(r2.totalWidthDip, 120.0);
        CHECK_NEAR(r2.remainingWidthDip, 80.0);
        CHECK_NEAR(r2.items[0].xDip, 40.0);
    }

    // S = 180 with two blanks: at available 180/179 the row is rejected;
    // at 181 each blank is 0.5 and the row exactly fills the width.
    const V2Snapshot snapExact = MakeSnapshot(
        {MakeRow("p.between", "exact", true,
                 {IconItem("lead"), SliderItem("main", false, 120), ButtonItem("go")},
                 "flex-fill")});
    m.rowAvailableWidthDip = 180.0;
    V2LayoutPlan eq = MakeSentinelPlan();
    const V2LayoutPlan eqBefore = eq;
    CHECK(PlanV2Layout(cat, snapExact, m, {}, eq, &err));
    CHECK(err.Ok() && eq.ok);
    CHECK(eq.rows.empty());
    CHECK(eq.diagnostics.size() == 1);
    if (eq.diagnostics.size() == 1) {
        CHECK(eq.diagnostics[0].code == "row_no_room");
        CHECK(eq.diagnostics[0].provider == "p.between");
        CHECK(eq.diagnostics[0].row == "exact");
    }
    CHECK(!SamePlan(eq, eqBefore));

    m.rowAvailableWidthDip = 179.0;
    V2LayoutPlan overflow;
    CHECK(PlanV2Layout(cat, snapExact, m, {}, overflow, &err));
    CHECK(err.Ok() && overflow.ok);
    CHECK(overflow.rows.empty());
    CHECK(overflow.diagnostics.size() == 1);
    if (overflow.diagnostics.size() == 1) {
        CHECK(overflow.diagnostics[0].code == "row_no_room");
    }

    m.rowAvailableWidthDip = 181.0;
    V2LayoutPlan frac;
    CHECK(PlanV2Layout(cat, snapExact, m, {}, frac, &err));
    CHECK(err.Ok() && frac.ok);
    CHECK(frac.diagnostics.empty());
    CHECK(frac.rows.size() == 1);
    if (frac.rows.size() == 1 && frac.rows[0].items.size() == 3) {
        const V2RowLayout& r = frac.rows[0];
        CHECK_NEAR(r.items[0].widthDip, 24.0);
        CHECK_NEAR(r.items[1].widthDip, 120.0);
        CHECK_NEAR(r.items[2].widthDip, 36.0);
        CHECK_NEAR(r.gapDip, 0.5);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 24.5);
        CHECK_NEAR(r.items[2].xDip, 145.0);
        CHECK_NEAR(r.items[2].xDip + r.items[2].widthDip, 181.0);
        CHECK_NEAR(r.totalWidthDip, 181.0);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
        CHECK_NEAR(r.leadingInsetDip, 0.0);
        CHECK_NEAR(r.trailingInsetDip, 0.0);
    }

    // n = 2 equality also rejects (S = 60): 60 no room, 61 gives one 1 DIP blank.
    m.rowAvailableWidthDip = 60.0;
    V2LayoutPlan twoEq;
    CHECK(PlanV2Layout(cat, snap2, m, {}, twoEq, &err));
    CHECK(err.Ok() && twoEq.ok);
    CHECK(twoEq.rows.empty());
    CHECK(twoEq.diagnostics.size() == 1);
    if (twoEq.diagnostics.size() == 1) {
        CHECK(twoEq.diagnostics[0].code == "row_no_room");
        CHECK(twoEq.diagnostics[0].row == "two");
    }
    m.rowAvailableWidthDip = 61.0;
    V2LayoutPlan twoOver;
    CHECK(PlanV2Layout(cat, snap2, m, {}, twoOver, &err));
    CHECK(err.Ok() && twoOver.ok);
    CHECK(twoOver.rows.size() == 1);
    if (twoOver.rows.size() == 1 && twoOver.rows[0].items.size() == 2) {
        const V2RowLayout& r = twoOver.rows[0];
        CHECK_NEAR(r.gapDip, 1.0);
        CHECK_NEAR(r.items[0].xDip, 0.0);
        CHECK_NEAR(r.items[1].xDip, 25.0);
        CHECK_NEAR(r.items[1].xDip + r.items[1].widthDip, 61.0);
        CHECK_NEAR(r.totalWidthDip, 61.0);
        CHECK_NEAR(r.remainingWidthDip, 0.0);
    }
}

static void TestFlexFillRejectsFillSlider() {
    const CatalogSnapshot cat = MakeCatalog();
    const V2LayoutMetrics m = MakeMetrics();
    const V2Snapshot snap = MakeSnapshot(
        {MakeRow("p.between", "healthy", true, {IconItem("lead"), ButtonItem("go")},
                 "flex-fill"),
         MakeRow("p.between", "mixed.fill", true,
                 {IconItem("lead"), SliderItem("main", true), ButtonItem("go")}, "flex-fill"),
         MakeRow("p.between", "solo.fill", true, {SliderItem("main", true)}, "flex-fill"),
         MakeRow("p.after", "healthy.last", true, {IconItem("lead")}, "flex-fill")});

    V2LayoutPlan plan;
    V2LayoutError err;
    CHECK(PlanV2Layout(cat, snap, m, {}, plan, &err));
    CHECK(err.Ok());
    CHECK(plan.ok);
    CHECK(plan.rows.size() == 2);
    CHECK(plan.diagnostics.size() == 2);
    if (plan.diagnostics.size() == 2) {
        CHECK(plan.diagnostics[0].code == "row_fill_slider_not_allowed");
        CHECK(plan.diagnostics[0].provider == "p.between");
        CHECK(plan.diagnostics[0].row == "mixed.fill");
        CHECK(plan.diagnostics[1].code == "row_fill_slider_not_allowed");
        CHECK(plan.diagnostics[1].provider == "p.between");
        CHECK(plan.diagnostics[1].row == "solo.fill");
    }
    if (plan.rows.size() == 2) {
        // Healthy rows before and after the rejected rows still mount.
        const V2RowLayout& r0 = plan.rows[0];
        CHECK(r0.rowId == "healthy");
        CHECK(r0.justify == V2RowJustify::SpaceBetween);
        CHECK_NEAR(r0.frameHeightDip, 42.0);
        CHECK_NEAR(r0.gapDip, 440.0);
        CHECK_NEAR(r0.leadingInsetDip, 0.0);
        CHECK_NEAR(r0.trailingInsetDip, 0.0);
        CHECK_NEAR(r0.totalWidthDip, 500.0);
        CHECK_NEAR(r0.remainingWidthDip, 0.0);
        if (r0.items.size() == 2) {
            CHECK_NEAR(r0.items[0].xDip, 0.0);
            CHECK_NEAR(r0.items[1].xDip, 464.0);
            CHECK_NEAR(r0.items[1].xDip + r0.items[1].widthDip, 500.0);
            CHECK(!r0.items[0].lengthWasFill);
            CHECK(!r0.items[1].lengthWasFill);
        }

        const V2RowLayout& r1 = plan.rows[1];
        CHECK(r1.rowId == "healthy.last");
        CHECK(r1.justify == V2RowJustify::SpaceBetween);
        CHECK_NEAR(r1.leadingInsetDip, 238.0);
        CHECK_NEAR(r1.trailingInsetDip, 238.0);
        CHECK_NEAR(r1.gapDip, 0.0);
        CHECK_NEAR(r1.totalWidthDip, 24.0);
        CHECK_NEAR(r1.remainingWidthDip, 476.0);
        if (r1.items.size() == 1) CHECK_NEAR(r1.items[0].xDip, 238.0);
    }
    for (const V2RowLayout& r : plan.rows) {
        CHECK(r.rowId != "mixed.fill");
        CHECK(r.rowId != "solo.fill");
    }
}

int main() {
    TestInlineSliderOrderAndWidths();
    TestFlexLeftWidthsAndBounds();
    TestTextMeasuredClampAndFallback();
    TestMixedWithoutSliderLeftAligns();
    TestExactBudgetOffByOneAndIsolation();
    TestFillSliderMinimumBoundary();
    TestOfflineRowAndDisabledSliderState();
    TestFixedSliderLengthClamp();
    TestMalformedMetricsFailAtomically();
    TestEmptyTilesStillValidateMetrics();
    TestMalformedMeasurements();
    TestInvalidModelInputsAtomic();
    TestTileGeometryForOneFourSixteen();
    TestTileOfflineCompactionAndOrigin();
    TestTileCapacityOmitsClippedWithDiagnostic();
    TestTileGeometryOverflowIsFatalAndAtomic();
    TestFractionalBudgetNeverExceedsAvailable();
    TestFrameHeightAndJustifyFromCatalog();
    TestPlannerRejectsInvalidTemplateFrameAndJustify();
    TestFlexLeftStrictFixedOnly();
    TestFlexLeftFillSliderStrict();
    TestFlexFillSpaceBetweenGeometry();
    TestFlexFillRejectsFillSlider();

    std::printf("%s: %lld checks, %d failure(s)\n", fails == 0 ? "PASS" : "FAIL", checks, fails);
    return fails == 0 ? 0 : 1;
}
