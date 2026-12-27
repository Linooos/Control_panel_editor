using System.Globalization;
using System.Text.Json;
using WinControlBar.App.Models;
using WinControlBar.App.Services;

var failures = new List<string>();
int checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok) failures.Add(what);
}
bool HasCjk(string? s) => s != null && s.Any(c => c >= '\u4e00' && c <= '\u9fff');
string[] Titles(IEnumerable<CustomActionItem> items) => items.Select(a => a.Title).ToArray();

string[] ZhDefaultTitles = { "截屏", "锁屏", "熄屏", "任务管理器" };
string[] EnDefaultTitles = { "Screenshot", "Lock", "Screen off", "Task Manager" };
string[] DefaultIds = { "screenshot", "lock", "screenoff", "taskmgr" };

// ---------- 1. Language normalization and pure title lookup ----------
{
    Loc.SetLanguage(Loc.ZhCn);
    Check(Loc.CurrentLanguage == Loc.ZhCn, "loc: set zh-CN");
    Check(Loc.NormalizeLanguage("en-US") == Loc.EnUs && Loc.NormalizeLanguage("EN-us") == Loc.EnUs, "loc: normalize en-US case-insensitive");
    Check(Loc.NormalizeLanguage("zh-CN") == Loc.ZhCn && Loc.NormalizeLanguage("ZH-cn") == Loc.ZhCn, "loc: normalize zh-CN case-insensitive");
    string osDefault = Loc.DetectDefaultLanguage();
    Check(Loc.NormalizeLanguage("") == osDefault && Loc.NormalizeLanguage(null) == osDefault && Loc.NormalizeLanguage("fr-FR") == osDefault,
        "loc: empty/null/unknown language falls back to OS UI language");

    Check(Loc.DefaultActionTitle("screenshot", Loc.EnUs) == "Screenshot"
        && Loc.DefaultActionTitle("lock", Loc.EnUs) == "Lock"
        && Loc.DefaultActionTitle("screenoff", Loc.EnUs) == "Screen off"
        && Loc.DefaultActionTitle("taskmgr", Loc.EnUs) == "Task Manager",
        "loc: explicit en-US default action titles");
    Check(Loc.DefaultActionTitle("screenshot", Loc.ZhCn) == "截屏"
        && Loc.DefaultActionTitle("lock", Loc.ZhCn) == "锁屏"
        && Loc.DefaultActionTitle("screenoff", Loc.ZhCn) == "熄屏"
        && Loc.DefaultActionTitle("taskmgr", Loc.ZhCn) == "任务管理器",
        "loc: explicit zh-CN default action titles");
    Check(Loc.DefaultActionTitle("bogus", Loc.EnUs) == "bogus", "loc: unknown default key returns input unchanged");
    Check(Loc.CurrentLanguage == Loc.ZhCn, "loc: pure lookup does not mutate CurrentLanguage");
    Check(Loc.DefaultActionTitle("screenshot") == "截屏", "loc: current-language default title follows zh-CN");
    Loc.SetLanguage(Loc.EnUs);
    Check(Loc.DefaultActionTitle("screenshot") == "Screenshot", "loc: current-language default title follows en-US");
}

// ---------- 2. Factory default actions are generated in the requested/current language ----------
{
    Loc.SetLanguage(Loc.ZhCn);
    var zh = AppConfig.CreateDefaultCustomActions();
    Check(Titles(zh).SequenceEqual(ZhDefaultTitles), "defaults zh-CN: titles remain Chinese");
    Check(zh.Select(a => a.Id).SequenceEqual(DefaultIds), "defaults zh-CN: stable ids unchanged");
    Check(zh.Select(a => a.DefaultTitleKey).SequenceEqual(DefaultIds), "defaults zh-CN: stable defaultTitleKey per action");
    Check(zh.All(a => a.ActionType == "builtin" && a.Target == a.Id), "defaults zh-CN: builtin targets unchanged");
    Check(zh.Select(a => a.Placement).SequenceEqual(new[] { "tile", "tile", "tile", "footer" }), "defaults zh-CN: placement unchanged");
    Check(zh.Select(a => a.Enabled).SequenceEqual(new[] { true, true, false, true }), "defaults zh-CN: enabled flags unchanged");
    Check(zh.Select(a => a.CloseBeforeExecute).SequenceEqual(new[] { true, false, true, false }), "defaults zh-CN: closeBeforeExecute unchanged");

    var enExplicit = AppConfig.CreateDefaultCustomActions(Loc.EnUs);
    Check(Titles(enExplicit).SequenceEqual(EnDefaultTitles), "defaults explicit en-US: English titles");
    Check(enExplicit.All(a => !HasCjk(a.Title)), "defaults explicit en-US: no CJK in titles");
    Check(enExplicit.Select(a => a.DefaultTitleKey).SequenceEqual(DefaultIds), "defaults explicit en-US: stable keys");
    Check(Loc.CurrentLanguage == Loc.ZhCn, "defaults explicit language does not mutate Loc");

    Loc.SetLanguage(Loc.EnUs);
    var en = AppConfig.CreateDefaultCustomActions();
    Check(Titles(en).SequenceEqual(EnDefaultTitles), "defaults current en-US: new user gets English titles");
    Check(en.Select(a => (a.Id, a.ActionType, a.Target, a.Placement, a.Enabled, a.CloseBeforeExecute, a.Glyph))
            .SequenceEqual(zh.Select(a => (a.Id, a.ActionType, a.Target, a.Placement, a.Enabled, a.CloseBeforeExecute, a.Glyph))),
        "defaults zh/en: all non-title fields identical");
}

// ---------- 3. Switching language on untouched defaults (new and legacy) ----------
{
    Loc.SetLanguage(Loc.EnUs);
    var cfg = new AppConfig { Language = "en-US", CustomActions = AppConfig.CreateDefaultCustomActions(Loc.ZhCn) };
    bool changed = DefaultActionLocalization.LocalizeDefaultActions(cfg.CustomActions, Loc.EnUs);
    Check(changed && Titles(cfg.CustomActions).SequenceEqual(EnDefaultTitles), "switch zh->en: factory defaults translated");
    Check(cfg.CustomActions.All(a => !HasCjk(a.Title)), "switch zh->en: no CJK left");
    Check(cfg.CustomActions.Select(a => a.DefaultTitleKey).SequenceEqual(DefaultIds), "switch zh->en: keys preserved");
    Check(DefaultActionLocalization.LocalizeDefaultActions(cfg.CustomActions, Loc.EnUs) == false, "switch en->en: idempotent, reports no change");
    Loc.SetLanguage(Loc.ZhCn);
    changed = DefaultActionLocalization.LocalizeDefaultActions(cfg.CustomActions, Loc.ZhCn);
    Check(changed && Titles(cfg.CustomActions).SequenceEqual(ZhDefaultTitles), "switch en->zh: titles return to Chinese");

    // Explicit target language must be used without changing the UI language.
    Loc.SetLanguage(Loc.ZhCn);
    var pure = AppConfig.CreateDefaultCustomActions(Loc.EnUs);
    Check(DefaultActionLocalization.LocalizeDefaultActions(pure, Loc.ZhCn), "localize explicit zh-CN (from en defaults) changes");
    Check(Titles(pure).SequenceEqual(ZhDefaultTitles) && Loc.CurrentLanguage == Loc.ZhCn, "localize explicit target language, Loc untouched");
}

// ---------- 4. Legacy config (zh defaults, no defaultTitleKey) switches to en, JSON stays compatible ----------
{
    Loc.SetLanguage(Loc.ZhCn);
    const string legacyJson = """
    {
      "enabled": true,
      "language": "en-US",
      "futureTopLevel": {"keep": 17},
      "customActions": [
        {"id":"screenshot","title":"截屏","glyph":"\uE722","actionType":"builtin","target":"screenshot","placement":"tile","closeBeforeExecute":true,"enabled":true,"futureActionField":[1,2]},
        {"id":"lock","title":"锁屏","glyph":"\uE72E","actionType":"builtin","target":"lock","placement":"tile","enabled":true},
        {"id":"screenoff","title":"熄屏","glyph":"\uE7F4","actionType":"builtin","target":"screenoff","placement":"tile","enabled":false},
        {"id":"taskmgr","title":"任务管理器","glyph":"\uE9D9","actionType":"builtin","target":"taskmgr","placement":"footer","enabled":true}
      ]
    }
    """;
    var legacy = JsonSerializer.Deserialize<AppConfig>(legacyJson)!;
    Check(legacy.CustomActions.Count == 4 && legacy.CustomActions.All(a => a.DefaultTitleKey == null), "legacy: missing defaultTitleKey reads as null");
    Loc.SetLanguage(Loc.EnUs);
    bool changed = DefaultActionLocalization.LocalizeDefaultActions(legacy.CustomActions, Loc.EnUs);
    Check(changed && Titles(legacy.CustomActions).SequenceEqual(EnDefaultTitles), "legacy zh config switched to en: defaults translated");
    Check(legacy.CustomActions.Select(a => a.DefaultTitleKey).SequenceEqual(DefaultIds), "legacy: defaultTitleKey marker written in memory");

    string saved = JsonSerializer.Serialize(legacy);
    using var doc = JsonDocument.Parse(saved);
    var root = doc.RootElement;
    Check(root.TryGetProperty("futureTopLevel", out var ft) && ft.GetProperty("keep").GetInt32() == 17, "json: unknown top-level field preserved");
    var items = root.GetProperty("customActions");
    Check(items[0].TryGetProperty("futureActionField", out _), "json: unknown per-action field preserved");
    Check(items[0].GetProperty("defaultTitleKey").GetString() == "screenshot"
        && items[3].GetProperty("defaultTitleKey").GetString() == "taskmgr", "json: defaultTitleKey written for defaults");
    Check(items[0].GetProperty("title").GetString() == "Screenshot" && items[3].GetProperty("title").GetString() == "Task Manager", "json: translated title persisted");
    var roundTrip = JsonSerializer.Deserialize<AppConfig>(saved)!;
    Check(Titles(roundTrip.CustomActions).SequenceEqual(EnDefaultTitles), "json: round-trip keeps translated titles");
    Check(DefaultActionLocalization.LocalizeDefaultActions(roundTrip.CustomActions, Loc.ZhCn) && Titles(roundTrip.CustomActions).SequenceEqual(ZhDefaultTitles),
        "json: round-tripped config still switches back to zh");
}

// ---------- 5. User-customized titles are never overwritten ----------
{
    Loc.SetLanguage(Loc.EnUs);
    // Legacy config renamed one of the factory actions before any markers existed.
    const string legacyRenamedJson = """
    {
      "language": "zh-CN",
      "customActions": [
        {"id":"screenshot","title":"一键截屏","actionType":"builtin","target":"screenshot","placement":"tile","enabled":true},
        {"id":"lock","title":"锁屏","actionType":"builtin","target":"lock","placement":"tile","enabled":true},
        {"id":"screenoff","title":"熄屏","actionType":"builtin","target":"screenoff","placement":"tile","enabled":false},
        {"id":"taskmgr","title":"任务管理器","actionType":"builtin","target":"taskmgr","placement":"footer","enabled":true}
      ]
    }
    """;
    var legacy = JsonSerializer.Deserialize<AppConfig>(legacyRenamedJson)!;
    bool changed = DefaultActionLocalization.LocalizeDefaultActions(legacy.CustomActions, Loc.EnUs);
    Check(changed, "custom legacy: untouched items change");
    Check(legacy.CustomActions[0].Title == "一键截屏", "custom legacy: renamed title stays");
    Check(legacy.CustomActions[0].DefaultTitleKey == null, "custom legacy: no default marker added to renamed title");
    Check(Titles(legacy.CustomActions.Skip(1)).SequenceEqual(new[] { "Lock", "Screen off", "Task Manager" }), "custom legacy: other defaults translated");
    Check(legacy.CustomActions.Skip(1).All(a => a.DefaultTitleKey != null), "custom legacy: other defaults marked");
    using (var d = JsonDocument.Parse(JsonSerializer.Serialize(legacy)))
        Check(!d.RootElement.GetProperty("customActions")[0].TryGetProperty("defaultTitleKey", out _), "json: custom title emits no defaultTitleKey null");
    Loc.SetLanguage(Loc.ZhCn);
    changed = DefaultActionLocalization.LocalizeDefaultActions(legacy.CustomActions, Loc.ZhCn);
    Check(changed && legacy.CustomActions[0].Title == "一键截屏", "custom legacy: stays across switch back");
    Check(Titles(legacy.CustomActions.Skip(1)).SequenceEqual(new[] { "锁屏", "熄屏", "任务管理器" }), "custom legacy: defaults restored to zh");

    // A user-added action that happens to reuse a default title and target.
    Loc.SetLanguage(Loc.EnUs);
    var reAdded = new CustomActionItem { Id = "a1b2c3d4", Title = "截屏", ActionType = "builtin", Target = "screenshot" };
    var userList = new List<CustomActionItem> { reAdded };
    Check(DefaultActionLocalization.LocalizeDefaultActions(userList, Loc.EnUs) == false && reAdded.Title == "截屏" && reAdded.DefaultTitleKey == null,
        "custom: user-added builtin action with same title/target is untouched");

    // A custom title equal to a different built-in action's default.
    var wrongTitle = new CustomActionItem { Id = "screenshot", Title = "锁屏", ActionType = "builtin", Target = "screenshot" };
    var wrongList = new List<CustomActionItem> { wrongTitle };
    Check(DefaultActionLocalization.LocalizeDefaultActions(wrongList, Loc.EnUs) == false && wrongTitle.Title == "锁屏" && wrongTitle.DefaultTitleKey == null,
        "custom: other key's default title is not mistaken for a default");

    // Marker on an action whose title was edited outside the app (stale marker).
    var staleMarker = new CustomActionItem { Id = "screenshot", Title = "My Snap", DefaultTitleKey = "screenshot", ActionType = "builtin", Target = "screenshot" };
    var staleList = new List<CustomActionItem> { staleMarker };
    Check(DefaultActionLocalization.LocalizeDefaultActions(staleList, Loc.ZhCn) && staleMarker.Title == "My Snap" && staleMarker.DefaultTitleKey == null,
        "custom: stale marker cleared and title kept");
}

// ---------- 6. Custom Actions editor keeps user edits sticky and untouched defaults localizable ----------
{
    Loc.SetLanguage(Loc.ZhCn);
    // Save without changing the title -> still a factory default.
    var a = AppConfig.CreateDefaultCustomActions()[0];
    DefaultActionLocalization.ApplyUserEdit(a, "截屏", "builtin", "screenshot");
    Check(a.DefaultTitleKey == "screenshot", "edit: unchanged title keeps default marker");
    Check(DefaultActionLocalization.LocalizeDefaultActions(new List<CustomActionItem> { a }, Loc.EnUs) && a.Title == "Screenshot",
        "edit: unchanged default still translates");

    // Any title edit -> sticky.
    var b = AppConfig.CreateDefaultCustomActions()[1];
    DefaultActionLocalization.ApplyUserEdit(b, "一键锁屏", "builtin", "lock");
    Check(b.DefaultTitleKey == null && b.Title == "一键锁屏", "edit: renamed title clears marker");
    var bl = new List<CustomActionItem> { b };
    Check(DefaultActionLocalization.LocalizeDefaultActions(bl, Loc.EnUs) == false && b.Title == "一键锁屏" && b.DefaultTitleKey == null,
        "edit: renamed title never translated to en");
    Check(DefaultActionLocalization.LocalizeDefaultActions(bl, Loc.ZhCn) == false && b.Title == "一键锁屏", "edit: renamed title stays over zh switch");

    // Editing the title to another key's default is still a user edit.
    var c = AppConfig.CreateDefaultCustomActions()[0];
    DefaultActionLocalization.ApplyUserEdit(c, "锁屏", "builtin", "screenshot");
    var cl = new List<CustomActionItem> { c };
    Check(c.DefaultTitleKey == null && DefaultActionLocalization.LocalizeDefaultActions(cl, Loc.EnUs) == false && c.Title == "锁屏",
        "edit: typed title equal to another default stays custom");

    // Changing action type away from builtin -> sticky.
    Loc.SetLanguage(Loc.EnUs);
    var d = AppConfig.CreateDefaultCustomActions()[0];
    DefaultActionLocalization.ApplyUserEdit(d, "Screenshot", "exe", "calc.exe");
    Check(d.DefaultTitleKey == null && d.Title == "Screenshot" && d.ActionType == "exe" && d.Target == "calc.exe", "edit: type change clears marker");
    var dl = new List<CustomActionItem> { d };
    Check(DefaultActionLocalization.LocalizeDefaultActions(dl, Loc.ZhCn) == false && d.Title == "Screenshot", "edit: type-changed action not translated");

    // Changing the builtin target -> sticky unless the title matches the new default.
    Loc.SetLanguage(Loc.ZhCn);
    var e = AppConfig.CreateDefaultCustomActions()[0];
    DefaultActionLocalization.ApplyUserEdit(e, "截屏", "builtin", "lock");
    var el = new List<CustomActionItem> { e };
    Check(e.DefaultTitleKey == null && DefaultActionLocalization.LocalizeDefaultActions(el, Loc.EnUs) == false && e.Title == "截屏",
        "edit: target change without matching title stays custom");
    var f = AppConfig.CreateDefaultCustomActions()[0];
    DefaultActionLocalization.ApplyUserEdit(f, "锁屏", "builtin", "lock");
    Check(f.DefaultTitleKey == null && f.Title == "锁屏" && DefaultActionLocalization.LocalizeDefaultActions(new List<CustomActionItem> { f }, Loc.EnUs) == false,
        "edit: retarget plus typed title is still a user edit");

    // Legacy default edited in place without changing title gains the marker and stays translatable.
    Loc.SetLanguage(Loc.ZhCn);
    var legacy = JsonSerializer.Deserialize<AppConfig>("""
    {"customActions":[{"id":"screenshot","title":"截屏","actionType":"builtin","target":"screenshot","placement":"tile","enabled":true}]}
    """)!;
    var g = legacy.CustomActions[0];
    DefaultActionLocalization.ApplyUserEdit(g, "截屏", "builtin", "screenshot");
    Check(g.DefaultTitleKey == "screenshot" && DefaultActionLocalization.LocalizeDefaultActions(legacy.CustomActions, Loc.EnUs) && g.Title == "Screenshot",
        "edit: legacy default saved unchanged translates");
}

// ---------- 7. EnergySaverAcOnly tile localization + fallback behavior ----------
{
    Loc.SetLanguage(Loc.EnUs);
    string title = Loc.TileTitle("Microsoft.QuickAction.EnergySaverAcOnly", "节能模式");
    string desc = Loc.TileDesc("Microsoft.QuickAction.EnergySaverAcOnly", "从当前系统控制中心自动发现");
    Check(title == "Energy saver (AC only)" && !HasCjk(title), "tile en: EnergySaverAcOnly title localized");
    Check(desc.Length > 0 && desc != "从当前系统控制中心自动发现" && !HasCjk(desc), "tile en: EnergySaverAcOnly description localized");
    Check(Loc.TileTitle("Microsoft.QuickAction.EnergySaver", "节能模式") == "Energy saver" && Loc.TileDesc("Microsoft.QuickAction.EnergySaver", "x") == "Reduce energy use",
        "tile en: EnergySaver generic id localized");
    Check(Loc.TileTitle("Microsoft.QuickAction.WiFi", "WLAN") == "Wi-Fi" && Loc.TileDesc("Microsoft.QuickAction.WiFi", "x") == "Wireless network connections",
        "tile en: existing Wi-Fi mapping unchanged");
    Check(Loc.TileTitle("Vendor.Unknown.Tile", "节能模式") == "节能模式" && Loc.TileDesc("Vendor.Unknown.Tile", "系统说明") == "系统说明",
        "tile en: unknown id keeps system fallback");

    Loc.SetLanguage(Loc.ZhCn);
    Check(Loc.TileTitle("Microsoft.QuickAction.EnergySaverAcOnly", "节能模式") == "节能模式", "tile zh: keeps system title fallback");
    Check(Loc.TileDesc("Microsoft.QuickAction.EnergySaverAcOnly", "从当前系统控制中心自动发现") == "从当前系统控制中心自动发现", "tile zh: keeps description fallback");
    Check(Loc.TileTitle("Microsoft.QuickAction.WiFi", "WLAN") == "WLAN", "tile zh: existing behavior unchanged");
}

// ---------- 8. Diagnostic toggle text and sentence-case settings copy ----------
{
    Loc.SetLanguage(Loc.EnUs);
    Check(Loc.T("common_on") == "On" && Loc.T("common_off") == "Off", "toggle en: On/Off");
    Check(!HasCjk(Loc.T("common_on")) && !HasCjk(Loc.T("common_off")), "toggle en: no CJK");
    Check(Loc.T("st_remember_pos_title") == "Remember scroll position", "settings en: Remember scroll position sentence case");
    Check(!HasCjk(Loc.T("st_remember_pos_title")), "settings en: remember title is English");
    Loc.SetLanguage(Loc.ZhCn);
    Check(Loc.T("common_on") == "开" && Loc.T("common_off") == "关", "toggle zh: 开/关");
    Check(Loc.T("st_remember_pos_title") == "保留位置", "settings zh: remember title unchanged");
}

// ---------- 9. ConfigService.ResetDefaults persists coherent language + default titles ----------
{
    var savedCulture = CultureInfo.CurrentUICulture;
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v4-l10n-" + Guid.NewGuid().ToString("N")[..10]);
    Directory.CreateDirectory(dir);
    try
    {
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        Loc.SetLanguage(Loc.ZhCn);
        var svc = new ConfigService(dir);
        svc.Current.Language = "zh-CN";
        svc.Current.CustomActions[0].Title = "我的截屏";
        Check(svc.Save(notifyHook: false), "reset: pre-save custom state");
        Check(svc.ResetDefaults(), "reset: ResetDefaults succeeds");
        Check(svc.Current.Language == Loc.EnUs, "reset: language becomes OS default en-US");
        Check(Titles(svc.Current.CustomActions).SequenceEqual(EnDefaultTitles), "reset: defaults generated in reset language");
        Check(svc.Current.CustomActions.Select(a => a.DefaultTitleKey).SequenceEqual(DefaultIds), "reset: markers present");
        var reread = new ConfigService(dir);
        Check(reread.Current.Language == Loc.EnUs && Titles(reread.Current.CustomActions).SequenceEqual(EnDefaultTitles),
            "reset: persisted language and English defaults survive reload");
    }
    finally
    {
        CultureInfo.CurrentUICulture = savedCulture;
        try { Directory.Delete(dir, true); } catch { }
    }
}

// ---------- 10. Discovered-only quick action (EnergySaverAcOnly) goes through Loc.TileTitle/TileDesc ----------
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v4-l10n-tiles-" + Guid.NewGuid().ToString("N")[..10]);
    Directory.CreateDirectory(dir);
    try
    {
        var svc = new ConfigService(dir);
        string discovered = Path.Combine(dir, "discovered_tiles.json");
        File.WriteAllText(discovered, """
        [
          {"id":"Microsoft.QuickAction.EnergySaverAcOnly","title":"节能模式","index":0},
          {"id":"Vendor.Future.Tile","title":"系统未知磁贴","index":1}
        ]
        """);

        Loc.SetLanguage(Loc.EnUs);
        var en = svc.GetMergedTiles(discovered);
        var enEnergy = en.Single(t => t.Id == "Microsoft.QuickAction.EnergySaverAcOnly");
        var enUnknown = en.Single(t => t.Id == "Vendor.Future.Tile");
        Check(enEnergy.Title == "Energy saver (AC only)" && !HasCjk(enEnergy.Title), "discovered en: EnergySaverAcOnly title localized");
        Check(enEnergy.Description == "Reduce energy use when running on AC power" && !HasCjk(enEnergy.Description),
            "discovered en: EnergySaverAcOnly description localized (not generic fallback)");
        Check(enEnergy.Glyph == "\uE713", "discovered en: EnergySaverAcOnly keeps fallback glyph");
        Check(enUnknown.Title == "系统未知磁贴", "discovered en: unknown tile keeps system title");
        Check(enUnknown.Description == "Discovered from current Control Center", "discovered en: unknown tile keeps generic note");

        Loc.SetLanguage(Loc.ZhCn);
        var zh = svc.GetMergedTiles(discovered);
        var zhEnergy = zh.Single(t => t.Id == "Microsoft.QuickAction.EnergySaverAcOnly");
        var zhUnknown = zh.Single(t => t.Id == "Vendor.Future.Tile");
        Check(zhEnergy.Title == "节能模式", "discovered zh: EnergySaverAcOnly title unchanged");
        Check(zhEnergy.Description == "从当前系统控制中心自动发现", "discovered zh: EnergySaverAcOnly generic description unchanged");
        Check(zhUnknown.Title == "系统未知磁贴" && zhUnknown.Description == "从当前系统控制中心自动发现",
            "discovered zh: unknown tile unchanged");
    }
    finally { try { Directory.Delete(dir, true); } catch { } }
}

Console.WriteLine($"v4 P1 l10n: {checks - failures.Count}/{checks} checks passed");
if (failures.Count > 0)
{
    foreach (var f in failures) Console.WriteLine("FAIL: " + f);
    return 1;
}
return 0;
