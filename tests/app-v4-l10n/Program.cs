using System.Globalization;
using System.Text.RegularExpressions;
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

// ---------- 11. P4 / MCP copy: every key used by the MCP and draft views exists in both languages ----------
{
    string repoRoot = FindRepoRoot();
    string locPath = Path.Combine(repoRoot, "src", "app-v3", "Services", "Loc.cs");
    string locSrc = File.ReadAllText(locPath);
    int split = locSrc.IndexOf("private static string GetEn", StringComparison.Ordinal);
    Check(split > 0, "p4 l10n: Loc.cs has GetEn after GetZh");
    string zhPart = split > 0 ? locSrc[..split] : locSrc;
    string enPart = split > 0 ? locSrc[split..] : "";
    var keyValue = new Regex("\"([a-z0-9_]+)\"\\s*=>\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant);
    var zhMap = keyValue.Matches(zhPart).Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
    var enMap = keyValue.Matches(enPart).Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
    Check(zhMap.Count > 200 && enMap.Count > 200, $"p4 l10n: Loc.cs maps parsed (zh={zhMap.Count}, en={enMap.Count})");
    Check(zhMap.Count == enMap.Count && zhMap.Keys.All(enMap.ContainsKey) && enMap.Keys.All(zhMap.ContainsKey),
        $"loc: zh/en key parity (zh={zhMap.Count}, en={enMap.Count})");
    bool HasCjkAny(string s) => s.Any(c => (c >= '\u3400' && c <= '\u9fff') ||
                                           (c >= '\u3000' && c <= '\u303f') ||
                                           (c >= '\uff00' && c <= '\uffef'));
    foreach (var pair in enMap)
    {
        Check(pair.Value.Length > 0 && pair.Value != pair.Key, $"loc en: nonempty value for {pair.Key}");
        Check(!HasCjkAny(pair.Value), $"loc en: no CJK/CJK punctuation for {pair.Key}");
    }
    Check(zhMap.TryGetValue("ca_dlg_save", out string? caSaveZh) && caSaveZh == "保存" &&
          enMap.TryGetValue("ca_dlg_save", out string? caSaveEn) && caSaveEn == "Save",
        "loc: ca_dlg_save has both zh and en (existing P1 gap closed)");

    // Every MCP key shipped in Loc.cs must be translated in English (no CJK,
    // not the bare key, not empty) and present in Chinese as well.
    string[] mcpKeys = zhMap.Keys.Where(k => k.StartsWith("mcp_", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
    Check(mcpKeys.Length >= 50, "p4 l10n: mcp_* key family discovered (" + mcpKeys.Length + ")");
    foreach (string key in mcpKeys)
    {
        Check(enMap.ContainsKey(key), $"p4 en: mcp key present: {key}");
        if (!enMap.TryGetValue(key, out string? enValue)) continue;
        Check(enValue.Length >= 2 && enValue != key, $"p4 en: mcp key has English copy: {key}");
        Check(!HasCjk(enValue), $"p4 en: mcp key has no CJK: {key}");
        Check(zhMap[key].Length >= 1 && zhMap[key] != key, $"p4 zh: mcp key has Chinese copy: {key}");
    }

    // Every control-group / review-draft key (cg_*) must exist in both maps and
    // must not leak Chinese into the English UI.
    string[] cgKeys = zhMap.Keys.Where(k => k.StartsWith("cg_", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
    Check(cgKeys.Length >= 25, "p4 l10n: cg_* draft/control-group key family discovered (" + cgKeys.Length + ")");
    foreach (string key in cgKeys)
    {
        Check(enMap.ContainsKey(key), $"p4 en: cg key present: {key}");
        if (enMap.TryGetValue(key, out string? enValue))
        {
            Check(enValue.Length >= 2 && enValue != key, $"p4 en: cg key has English copy: {key}");
            Check(!HasCjk(enValue), $"p4 en: cg key has no CJK: {key}");
        }
        Check(zhMap[key].Length >= 1 && zhMap[key] != key, $"p4 zh: cg key has Chinese copy: {key}");
    }

    // Read-only source scan: every literal key referenced by the MCP page and
    // the controls/draft page (L("key") / Loc.T("key")) must resolve in both
    // languages, so a new P4 string cannot ship as a raw key in either UI.
    var viewKeys = new SortedSet<string>(StringComparer.Ordinal);
    string[] viewFiles =
    {
        Path.Combine(repoRoot, "src", "app-v3", "Views", "McpPage.xaml.cs"),
        Path.Combine(repoRoot, "src", "app-v3", "Views", "SliderAreaPage.xaml.cs"),
        Path.Combine(repoRoot, "src", "app-v3", "Views", "ControlPreviewModel.cs"),
        Path.Combine(repoRoot, "src", "app-v3", "Views", "V4ReadOnlyRenderer.cs"),
        Path.Combine(repoRoot, "src", "app-v3", "Views", "SettingsPage.xaml.cs"),
    };
    foreach (string path in viewFiles)
    {
        Check(File.Exists(path), "p4 l10n: view source exists: " + Path.GetFileName(path));
        if (!File.Exists(path)) continue;
        string src = File.ReadAllText(path);
        foreach (Match m in Regex.Matches(src, "(?:\\bL|Loc\\.T)\\(\"([a-z0-9_]+)\"\\)"))
        {
            if (m.Groups[1].Value.StartsWith("ca_default_", StringComparison.Ordinal)) continue;
            viewKeys.Add(m.Groups[1].Value);
        }
    }
    Check(viewKeys.Count >= 35, "p4 l10n: view literal keys discovered (" + viewKeys.Count + ")");
    foreach (string key in viewKeys)
    {
        Loc.SetLanguage(Loc.EnUs);
        string en = Loc.T(key);
        Check(en != key && en.Length > 0, $"p4 view en: key resolves to English: {key}");
        Check(!HasCjk(en), $"p4 view en: value has no CJK: {key}");
        Loc.SetLanguage(Loc.ZhCn);
        string zh = Loc.T(key);
        Check(zh != key && zh.Length > 0, $"p4 view zh: key resolves to Chinese: {key}");
    }

    // Spot-check the P4 copy the UI relies on for the read-only / draft-authoring
    // permission, the confirmation dialog and draft loading/empty/error states.
    Loc.SetLanguage(Loc.EnUs);
    Check(Loc.T("mcp_title") == "Connect Agent", "p4 en: mcp title copy");
    Check(Loc.T("mcp_access_readonly") == "Current access: Read only", "p4 en: readonly access copy");
    Check(Loc.T("mcp_access_draft") == "Current access: Draft authoring", "p4 en: draft access copy");
    Check(Loc.T("mcp_permission_draft").Contains("reconnect", StringComparison.Ordinal), "p4 en: draft permission mentions reconnect");
    Check(Loc.T("mcp_draft_confirm_title") == "Allow Agents to write review drafts?", "p4 en: draft confirm title");
    Check(Loc.T("mcp_draft_confirm_body").Contains("never executed", StringComparison.Ordinal) &&
          Loc.T("mcp_draft_confirm_body").Contains("returns to read-only", StringComparison.Ordinal),
        "p4 en: draft confirm body states no execution and returns to read-only");
    Check(Loc.T("mcp_draft_confirm_yes") == "Allow draft authoring" && Loc.T("mcp_cancel") == "Cancel",
        "p4 en: confirm/cancel button copy");
    Check(Loc.T("mcp_draft_err").StartsWith("Could not change draft authoring permission", StringComparison.Ordinal),
        "p4 en: draft failure keeps read-only message");
    Check(Loc.T("cg_section_preview") == "Preview" && Loc.T("cg_section_deployed") == "Deployed",
        "p4 en: two short section titles");
    Check(Loc.T("cg_drafts_loading") == "Loading preview…", "p4 en: draft loading copy");
    Check(Loc.T("cg_drafts_empty") == "No drafts yet", "p4 en: draft empty copy");
    Check(Loc.T("cg_drafts_error") == "Drafts are unavailable right now. Try again later.", "p4 en: draft error copy");
    Check(Loc.T("cg_entry_id_fmt") == "ID {0}" && Loc.T("cg_provider_line_fmt") == "{0} · {1}",
        "p4 en: short ID and provider line formats");
    Check(Loc.T("cg_draft_status_draft") == "Draft" && Loc.T("cg_draft_status_ready") == "Ready for review" &&
          Loc.T("cg_draft_status_unknown") == "Unknown state",
        "p4 en: draft status badge copy");
    Check(Loc.T("cg_tpl_slider_row") == "Slider row" && Loc.T("cg_tpl_slider_with_state") == "Slider with state" &&
          Loc.T("cg_tpl_action_tile") == "Action tile" && Loc.T("cg_tpl_split_tile") == "Split tile" &&
          Loc.T("cg_tpl_info_row") == "Info row" && Loc.T("cg_tpl_unknown") == "Unknown template",
        "preview en: localized template type names retained internally");
    Check(Loc.T("cg_unknown_id") == "Unknown ID" &&
          Loc.T("cg_preview_unsupported") == "Preview unavailable" &&
          Loc.T("cg_preview_no_controls") == "No controls available",
        "preview en: metadata labels and fail-closed copy");
    Check(Loc.T("cg_deploy_summary_fmt") == "Draft: {0} ({1})" &&
          Loc.T("cg_deploy_success_fmt") == "Deployed: {0} · revision {1}",
        "en: deploy summary and success notice omit template detail");
    Check(Loc.T("cg_manage_rollback_button") == "Roll back…" && Loc.T("cg_manage_retire_button") == "Retire…" &&
          Loc.T("cg_manage_retire_title") == "Retire deployment" &&
          Loc.T("cg_manage_retire_confirm") == "Retire" &&
          Loc.T("cg_manage_retire_body").Contains("Control Center", StringComparison.Ordinal) &&
          Loc.T("cg_manage_retire_body").Contains("not deleted", StringComparison.OrdinalIgnoreCase) &&
          Loc.T("cg_manage_rollback_desc_fmt").Contains("create revision {0}", StringComparison.Ordinal) &&
          Loc.T("cg_manage_rollback_desc_fmt").Contains("restore the layout", StringComparison.Ordinal),
        "en: deployment management copy");
    Check(Loc.T("cg_loading_title") == "Loading controls…" && Loc.T("cg_loading_detail") == "Connecting to the local control service.",
        "edge en: loading copy");
    Check(Loc.T("cg_error_title") == "Controls are unavailable" &&
          Loc.T("cg_error_detail") == "Make sure the control service is running, then retry.",
        "edge en: error copy");
    Check(Loc.T("cg_empty_title") == "No controls yet" && Loc.T("cg_empty_detail") == "Approved and deployed controls appear here.",
        "edge en: empty copy");
    Loc.SetLanguage(Loc.ZhCn);
    Check(Loc.T("mcp_access_readonly") == "当前权限：只读（Read only）", "p4 zh: readonly access copy unchanged");
    Check(Loc.T("mcp_draft_confirm_title") == "允许 Agent 写入待审草稿？", "p4 zh: draft confirm title unchanged");
    Check(Loc.T("cg_drafts_error") == "暂时无法读取草稿，请稍后重试。", "p4 zh: draft error copy");
    Check(Loc.T("cg_section_preview") == "预览" && Loc.T("cg_section_deployed") == "已部署",
        "p4 zh: two short section titles");
    Check(Loc.T("cg_drafts_loading") == "正在加载预览…" && Loc.T("cg_drafts_empty") == "暂无草稿",
        "p4 zh: short draft state copy");
    Check(Loc.T("cg_entry_id_fmt") == "ID {0}" && Loc.T("cg_provider_line_fmt") == "{0} · {1}",
        "p4 zh: short ID and provider line formats");
    Check(Loc.T("cg_tpl_slider_row") == "滑条行" && Loc.T("cg_tpl_slider_with_state") == "滑条与状态" &&
          Loc.T("cg_tpl_action_tile") == "操作磁贴" && Loc.T("cg_tpl_split_tile") == "分裂磁贴" &&
          Loc.T("cg_tpl_info_row") == "信息行" && Loc.T("cg_tpl_unknown") == "未知模板",
        "preview zh: localized template type names retained internally");
    Check(Loc.T("cg_unknown_id") == "未知 ID" &&
          Loc.T("cg_preview_unsupported") == "不支持预览" &&
          Loc.T("cg_preview_no_controls") == "无可用控件",
        "preview zh: metadata labels and fail-closed copy");
    Check(Loc.T("cg_deploy_summary_fmt") == "草稿：{0}（{1}）" &&
          Loc.T("cg_deploy_success_fmt") == "已部署：{0} · 第 {1} 版",
        "zh: deploy summary and success notice omit template detail");
    Check(Loc.T("cg_manage_retire_body").Contains("Control Center", StringComparison.Ordinal) &&
          Loc.T("cg_manage_retire_body").Contains("不会删除 Provider 本身或草稿", StringComparison.Ordinal) &&
          Loc.T("cg_manage_rollback_desc_fmt").Contains("将创建第 {0} 版并恢复第 {1} 版布局", StringComparison.Ordinal),
        "zh: deployment management copy");
    Check(Loc.T("cg_loading_title") == "正在加载控件…" && Loc.T("cg_empty_title") == "还没有控件" &&
          Loc.T("cg_error_title") == "暂时无法加载控件", "edge zh: loading/empty/error copy");
}

// ---------- 12. Edge UI copy audit: no hard-coded CJK, no literal visible text, blank About ----------
{
    string repoRoot = FindRepoRoot();
    string[] audited =
    {
        "SliderAreaPage.xaml", "SliderAreaPage.xaml.cs", "V4LiveViewBuilder.cs",
        "ControlPreviewModel.cs", "V4ReadOnlyRenderer.cs", "ControlDraftPreviewLoader.cs", "AboutPage.xaml",
        "AboutPage.xaml.cs", "McpPage.xaml", "McpPage.xaml.cs",
        "TilesPage.xaml.cs", "OverviewPage.xaml.cs", "CustomActionsPage.xaml.cs",
        "SettingsPage.xaml.cs",
    };
    bool HasCjkAny(string s) => s.Any(c => (c >= '\u3400' && c <= '\u9fff') ||
                                           (c >= '\u3000' && c <= '\u303f') ||
                                           (c >= '\uff00' && c <= '\uffef'));
    var literalAssignment = new Regex(
        @"\.(?:Text|Content|Title|Message|PrimaryButtonText|CloseButtonText|OnContent|OffContent)\s*=\s*""([^""]*)""",
        RegexOptions.CultureInvariant);
    var xamlLiteral = new Regex(
        @"\b(?:Text|Content|Title|Message|OnContent|OffContent)=""([^""]*)""",
        RegexOptions.CultureInvariant);
    foreach (string name in audited)
    {
        string path = Path.Combine(repoRoot, "src", "app-v3", "Views", name);
        Check(File.Exists(path), "edge l10n: source exists: " + name);
        if (!File.Exists(path)) continue;
        string src = File.ReadAllText(path);
        Check(!HasCjkAny(src), "edge l10n: no hard-coded CJK in " + name);
        if (!name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            foreach (Match m in literalAssignment.Matches(src))
            {
                Check(m.Groups[1].Value.Length == 0,
                    $"edge l10n: {name} literal visible text must be empty/localized: {m.Value}");
            }
        }
        else
        {
            foreach (Match m in xamlLiteral.Matches(src))
            {
                string value = m.Groups[1].Value;
                Check(value.Length == 0 || value.StartsWith("{", StringComparison.Ordinal),
                    $"edge l10n: {name} has static literal visible text: {m.Value}");
            }
        }
    }

    string renderer = File.ReadAllText(Path.Combine(repoRoot, "src", "app-v3", "Views", "V4ReadOnlyRenderer.cs"));
    Check(!Regex.IsMatch(renderer, @"NewText\(\s*"""), "edge l10n: renderer text never hard-coded");
    Check(!renderer.Contains("Microsoft.UI.Colors.", StringComparison.Ordinal) &&
          !renderer.Contains("new SolidColorBrush", StringComparison.Ordinal),
        "edge theme: renderer uses theme resources, not hard-coded light colors");

    string aboutXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "app-v3", "Views", "AboutPage.xaml"));
    string aboutCode = File.ReadAllText(Path.Combine(repoRoot, "src", "app-v3", "Views", "AboutPage.xaml.cs"));
    string aboutNoNs = aboutXaml
        .Replace("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "", StringComparison.Ordinal)
        .Replace("http://schemas.microsoft.com/winfx/2006/xaml", "", StringComparison.Ordinal);
    Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal),
        "edge about: empty root Grid remains");
    foreach (string forbidden in new[]
             {
                 "TextBlock", "Image", "Button", "Hyperlink", "WebView", "Text=", "Content=",
                 "Source=", "http", "Copyright", "License", "©",
             })
    {
        Check(!aboutNoNs.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
            "edge about: xaml has no " + forbidden);
    }
    foreach (string forbidden in new[]
             {
                 "Text =", "Content =", "Loc.", "L(", "http", "Copyright", "License", "©",
                 "GitHub", "Author", "Attribution",
             })
    {
        Check(!aboutCode.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
            "edge about: code-behind has no " + forbidden);
    }
}

// ---------- 13. Runtime theme-switch refresh contract ----------
{
    string repoRoot = FindRepoRoot();
    string ThemePath(params string[] parts) => Path.Combine(new[] { repoRoot }.Concat(parts).ToArray());
    string Slider = File.ReadAllText(ThemePath("src", "app-v3", "Views", "SliderAreaPage.xaml.cs"));
    string Tiles = File.ReadAllText(ThemePath("src", "app-v3", "Views", "TilesPage.xaml.cs"));
    string Overview = File.ReadAllText(ThemePath("src", "app-v3", "Views", "OverviewPage.xaml.cs"));
    string Actions = File.ReadAllText(ThemePath("src", "app-v3", "Views", "CustomActionsPage.xaml.cs"));
    string Renderer = File.ReadAllText(ThemePath("src", "app-v3", "Views", "V4ReadOnlyRenderer.cs"));

    Check(Slider.Contains("ActualThemeChanged += OnActualThemeChanged;", StringComparison.Ordinal) &&
          Slider.Contains("ActualThemeChanged -= OnActualThemeChanged;", StringComparison.Ordinal),
        "theme l10n: SliderAreaPage subscribes and unsubscribes ActualThemeChanged");
    Check(Slider.Contains("_renderedMode = null;", StringComparison.Ordinal) &&
          Slider.Contains("_renderedSignature = \"\";", StringComparison.Ordinal) &&
          Slider.Contains("RefreshThemedContent()", StringComparison.Ordinal) &&
          Slider.Contains("RenderDraftsState();", StringComparison.Ordinal),
        "theme l10n: SliderAreaPage clears rendered signature and rebuilds cards/drafts");
    Check(Tiles.Contains("ActualThemeChanged += TilesPage_ActualThemeChanged;", StringComparison.Ordinal) &&
          Tiles.Contains("ActualThemeChanged -= TilesPage_ActualThemeChanged;", StringComparison.Ordinal) &&
          Tiles.Contains("RenderTileList();", StringComparison.Ordinal),
        "theme l10n: TilesPage refreshes explicit-brush cards with theme lifecycle");
    Check(Overview.Contains("ActualThemeChanged += OverviewPage_ActualThemeChanged;", StringComparison.Ordinal) &&
          Overview.Contains("ActualThemeChanged -= OverviewPage_ActualThemeChanged;", StringComparison.Ordinal) &&
          Overview.Contains("RefreshStatus();", StringComparison.Ordinal),
        "theme l10n: OverviewPage refreshes preview and status colors with theme lifecycle");
    Check(Actions.Contains("ActualThemeChanged += CustomActionsPage_ActualThemeChanged;", StringComparison.Ordinal) &&
          Actions.Contains("ActualThemeChanged -= CustomActionsPage_ActualThemeChanged;", StringComparison.Ordinal) &&
          Actions.Contains("Populate();", StringComparison.Ordinal),
        "theme l10n: CustomActionsPage refreshes themed cards/icons with theme lifecycle");

    Check(!Regex.IsMatch(Renderer, @"static\s+(?:readonly\s+)?(?:Brush|SolidColorBrush)\??\s+\w+\s*[;=]") &&
          !Regex.IsMatch(Renderer, @"Dictionary\s*<[^>]*Brush") &&
          Renderer.Contains("Application.Current.Resources.TryGetValue(key, out object value)", StringComparison.Ordinal),
        "theme l10n: renderer resolves resources per rebuild and keeps no static Brush cache");

    string[] themeXaml =
    {
        "SliderAreaPage.xaml", "TilesPage.xaml", "OverviewPage.xaml", "CustomActionsPage.xaml",
        "SettingsPage.xaml", "McpPage.xaml", "AboutPage.xaml", "MainWindow.xaml",
    };
    foreach (string name in themeXaml)
    {
        string path = ThemePath("src", "app-v3", "Views", name);
        if (!File.Exists(path)) path = ThemePath("src", "app-v3", name);
        Check(File.Exists(path), "theme l10n: XAML exists: " + name);
        if (!File.Exists(path)) continue;
        string xaml = File.ReadAllText(path);
        Check(!Regex.IsMatch(xaml, @"#[0-9A-Fa-f]{6,8}\b"), "theme l10n: no hard-coded hex color in " + name);
        foreach (Match m in Regex.Matches(xaml, @"\b(?:Foreground|Background|BorderBrush|Fill|Stroke)=""([^""]*)"""))
        {
            string value = m.Groups[1].Value;
            Check(value.StartsWith("{", StringComparison.Ordinal) || value == "Transparent",
                $"theme l10n: {name} explicit color must use ThemeResource/binding/Transparent: {m.Value}");
        }
    }

    string aboutXaml = File.ReadAllText(ThemePath("src", "app-v3", "Views", "AboutPage.xaml"));
    string aboutCode = File.ReadAllText(ThemePath("src", "app-v3", "Views", "AboutPage.xaml.cs"));
    Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal) &&
          !aboutCode.Contains("ThemeBrush", StringComparison.Ordinal) &&
          !aboutCode.Contains("ActualTheme", StringComparison.Ordinal),
        "theme l10n: AboutPage remains blank and theme-neutral");
}

Console.WriteLine($"v4 P1 l10n: {checks - failures.Count}/{checks} checks passed");
if (failures.Count > 0)
{
    foreach (var f in failures) Console.WriteLine("FAIL: " + f);
    return 1;
}
return 0;

string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "src", "app-v3", "Services", "Loc.cs"))) return dir.FullName;
        dir = dir.Parent;
    }
    throw new Exception("repository root not found from " + AppContext.BaseDirectory);
}
