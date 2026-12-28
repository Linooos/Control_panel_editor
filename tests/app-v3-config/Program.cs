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
string TempDir()
{
    var p = Path.Combine(Path.GetTempPath(), "wcb-v3-config-" + Guid.NewGuid().ToString("N")[..10]);
    Directory.CreateDirectory(p);
    return p;
}
JsonDocument ReadJson(string path) => JsonDocument.Parse(File.ReadAllText(path));

// 1. Fresh install defaults + flags persisted.
{
    var dir = TempDir();
    try
    {
        var svc = new ConfigService(dir);
        Check(File.Exists(Path.Combine(dir, "config.json")), "fresh: creates config");
        Check(svc.LastLoadError == null && svc.LastSaveError == null, "fresh: no errors");
        Check(!svc.Current.MinimizeToTray, "fresh: minimizeToTray defaults off (non-resident App)");
        Check(!svc.Current.ShowTrayIcon, "fresh: showTrayIcon defaults off");
        Check(svc.Current.HubAutoStart, "fresh: hubAutoStart defaults on");
        Check(svc.Current.V2ProviderRowsEnabled && svc.Current.V2ProviderTilesEnabled, "fresh: v2 switches default true");
        using (var freshDoc = ReadJson(Path.Combine(dir, "config.json")))
        {
            Check(!freshDoc.RootElement.GetProperty("minimizeToTray").GetBoolean(), "fresh: minimizeToTray persisted false");
            Check(!freshDoc.RootElement.GetProperty("showTrayIcon").GetBoolean(), "fresh: showTrayIcon persisted false");
            Check(freshDoc.RootElement.GetProperty("hubAutoStart").GetBoolean(), "fresh: hubAutoStart persisted true");
        }
        svc.Current.V2ProviderRowsEnabled = false;
        svc.Current.V2ProviderTilesEnabled = false;
        Check(svc.Save(), "fresh: save succeeds");
        var reread = new ConfigService(dir);
        Check(!reread.Current.V2ProviderRowsEnabled && !reread.Current.V2ProviderTilesEnabled, "fresh: switches survive restart");
        File.Delete(Path.Combine(dir, "config.json.bak"));
    }
    finally { Directory.Delete(dir, true); }
}

// 2. Legacy/unknown fields, customActions and tileOrder survive save.
{
    var dir = TempDir();
    try
    {
        var raw = """
        {
          "enabled": true,
          "language": "zh-CN",
          "tileOrder": ["Microsoft.QuickAction.WiFi", "future.tile"],
          "futureTopLevel": {"keep": 17},
          "customActions": [
            {"id":"mine","title":"Mine","glyph":"\\uE777","actionType":"builtin","target":"screenshot","placement":"tile","enabled":true,"futureActionField":[1,2]}
          ]
        }
        """;
        File.WriteAllText(Path.Combine(dir, "config.json"), raw);
        var svc = new ConfigService(dir);
        Check(svc.LastLoadError == null, "legacy: loads old config without error");
        Check(svc.Current.V2ProviderRowsEnabled && svc.Current.V2ProviderTilesEnabled, "legacy: missing v2 flags default true");
        Check(!svc.Current.MinimizeToTray, "legacy: missing minimizeToTray defaults off");
        Check(!svc.Current.ShowTrayIcon, "legacy: missing showTrayIcon defaults off");
        Check(svc.Current.HubAutoStart, "legacy: missing hubAutoStart defaults on");
        Check(svc.Current.CustomActions.Count == 1 && svc.Current.CustomActions[0].Id == "mine", "legacy: customActions preserved");
        Check(svc.Current.TileOrder.SequenceEqual(new[] { "Microsoft.QuickAction.WiFi", "future.tile" }), "legacy: tileOrder preserved");
        svc.Current.MaxVisibleRows = 5;
        Check(svc.Save(), "legacy: save succeeds");
        using var doc = ReadJson(Path.Combine(dir, "config.json"));
        Check(doc.RootElement.TryGetProperty("futureTopLevel", out var ft) && ft.GetProperty("keep").GetInt32() == 17, "unknown: top-level preserved");
        Check(doc.RootElement.GetProperty("customActions")[0].TryGetProperty("futureActionField", out _), "unknown: nested action field preserved");
        Check(doc.RootElement.GetProperty("tileOrder")[1].GetString() == "future.tile", "tileOrder after save");
        Check(doc.RootElement.GetProperty("maxVisibleRows").GetInt32() == 5, "changed known field written");
    }
    finally { Directory.Delete(dir, true); }
}

// 2b. Explicit legacy tray residency choice is preserved.
{
    var dir = TempDir();
    try
    {
        const string raw = """
        {
          "minimizeToTray": true,
          "showTrayIcon": true,
          "hubAutoStart": false
        }
        """;
        File.WriteAllText(Path.Combine(dir, "config.json"), raw);
        var svc = new ConfigService(dir);
        Check(svc.LastLoadError == null, "explicit-tray: loads without error");
        Check(svc.Current.MinimizeToTray, "explicit-tray: explicit true preserved");
        Check(svc.Current.ShowTrayIcon, "explicit-tray: explicit tray icon true preserved");
        Check(!svc.Current.HubAutoStart, "explicit-tray: explicit hubAutoStart false preserved");
        Check(svc.Save(notifyHook: false), "explicit-tray: save succeeds");
        var reread = new ConfigService(dir);
        Check(reread.Current.MinimizeToTray && reread.Current.ShowTrayIcon, "explicit-tray: opt-in survives reload");
        Check(!reread.Current.HubAutoStart, "explicit-tray: hubAutoStart false survives reload");
    }
    finally { Directory.Delete(dir, true); }
}

// 3. Corrupt main recovers from .bak without overwriting evidence.
{
    var dir = TempDir();
    try
    {
        var svc = new ConfigService(dir);
        svc.Current.MaxVisibleRows = 4;
        Check(svc.Save(), "recover: initial save");
        svc.Current.MaxVisibleRows = 6;
        Check(svc.Save(), "recover: second save makes backup of previous");
        Check(ReadJson(Path.Combine(dir, "config.json.bak")).RootElement.GetProperty("maxVisibleRows").GetInt32() == 4, "recover: backup is previous valid");
        const string damage = "{ definitely-half-written";
        File.WriteAllText(Path.Combine(dir, "config.json"), damage);
        var recovered = new ConfigService(dir);
        Check(recovered.LastLoadError != null, "recover: reports readable error");
        Check(recovered.Current.MaxVisibleRows == 4, "recover: uses last good backup");
        Check(File.ReadAllText(Path.Combine(dir, "config.json")) == damage, "recover: damaged main preserved, no silent overwrite");
    }
    finally { Directory.Delete(dir, true); }
}

// 4. Corrupt main without backup uses defaults in memory, leaves source intact.
{
    var dir = TempDir();
    try
    {
        const string damage = "";
        File.WriteAllText(Path.Combine(dir, "config.json"), damage);
        var svc = new ConfigService(dir);
        Check(svc.LastLoadError != null, "no-backup: reports error");
        Check(svc.Current.V2ProviderRowsEnabled && svc.Current.Enabled, "no-backup: defaults in memory");
        Check(File.ReadAllText(Path.Combine(dir, "config.json")) == damage, "no-backup: source not overwritten on load");
    }
    finally { Directory.Delete(dir, true); }
}

// 5. Save failure returns false, reports error, preserves current main file.
{
    var dir = TempDir();
    try
    {
        var svc = new ConfigService(dir);
        Check(svc.Save(), "failure: initialize main");
        // A directory where the backup file should be makes backup promotion fail.
        File.Delete(Path.Combine(dir, "config.json.bak"));
        Directory.CreateDirectory(Path.Combine(dir, "config.json.bak"));
        svc.Current.Enabled = false;
        var ok = svc.Save();
        Check(!ok, "failure: returns false");
        Check(!string.IsNullOrEmpty(svc.LastSaveError), "failure: reports error");
        using var doc = ReadJson(Path.Combine(dir, "config.json"));
        Check(doc.RootElement.GetProperty("enabled").GetBoolean() == true, "failure: main remains previous complete value");
        Check(!Directory.EnumerateFiles(dir, "config.json.tmp-*").Any(), "failure: no temp file leak");
    }
    finally { Directory.Delete(dir, true); }
}

// 6. Many saves never expose half JSON to a concurrent reader.
{
    var dir = TempDir();
    try
    {
        var svc = new ConfigService(dir);
        var path = Path.Combine(dir, "config.json");
        var stop = false;
        int reads = 0, bad = 0;
        var reader = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                bool readOk = false;
                Exception? lastIo = null;
                for (int attempt = 0; attempt < 5 && !readOk; attempt++)
                {
                    try
                    {
                        using var d = ReadJson(path);
                        if (!d.RootElement.TryGetProperty("maxVisibleRows", out _)) Interlocked.Increment(ref bad);
                        readOk = true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        lastIo = ex;
                        Thread.Sleep(2);
                    }
                    catch { Interlocked.Increment(ref bad); readOk = true; }
                }
                if (!readOk && lastIo != null) Interlocked.Increment(ref bad);
                Interlocked.Increment(ref reads);
            }
        });
        reader.Start();
        for (int i = 0; i < 100; i++)
        {
            svc.Current.MaxVisibleRows = 1 + (i % 6);
            if (!svc.Save(notifyHook: false)) { bad++; break; }
        }
        Volatile.Write(ref stop, true);
        reader.Join();
        Check(bad == 0 && reads > 0, $"concurrent: {reads} reads, {bad} partial/errors");
    }
    finally { Directory.Delete(dir, true); }
}

Console.WriteLine($"v3 config durability: {checks - failures.Count}/{checks} checks passed");
if (failures.Count > 0)
{
    foreach (var f in failures) Console.WriteLine("FAIL: " + f);
    return 1;
}
return 0;
