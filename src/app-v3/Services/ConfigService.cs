using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using WinControlBar.App.Models;

namespace WinControlBar.App.Services;

public sealed class ConfigService
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinControlBar");

    private readonly string _dataDir;
    private string ConfigPath => Path.Combine(_dataDir, "config.json");
    private string BackupPath => Path.Combine(_dataDir, "config.json.bak");
    public static readonly string DiscoveredPath = Path.Combine(DataDir, "discovered_tiles.json");
    public static readonly string HookLogPath = Path.Combine(DataDir, "hook.log");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public AppConfig Current { get; private set; } = new();
    public event Action? ConfigChanged;
    public string? LastLoadError { get; private set; }
    public string? LastSaveError { get; private set; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenEventW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEvent(IntPtr hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint EVENT_MODIFY_STATE = 0x0002;

    public static readonly List<KnownTileInfo> BuiltInCatalog = new()
    {
        new() { Id = "Microsoft.QuickAction.WiFi", Title = "WLAN", Glyph = "\uE701", Description = "无线网络连接与切换" },
        new() { Id = "Microsoft.QuickAction.Bluetooth", Title = "蓝牙", Glyph = "\uE702", Description = "蓝牙开关与设备列表" },
        new() { Id = "Microsoft.QuickAction.AirplaneMode", Title = "飞行模式", Glyph = "\uE709", Description = "台式机通常用不到的无线总开关" },
        new() { Id = "Microsoft.QuickAction.MobileHotspot", Title = "移动热点", Glyph = "\uE704", Description = "共享当前网络连接" },
        new() { Id = "Microsoft.QuickAction.PowerBattery", Title = "节电模式 / 电源", Glyph = "\uE83F", Description = "电源与电池模式" },
        new() { Id = "Microsoft.QuickAction.BlueLightReduction", Title = "夜间模式", Glyph = "\uE708", Description = "护眼色温调节" },
        new() { Id = "Microsoft.QuickAction.Accessibility", Title = "辅助功能", Glyph = "\uE776", Description = "放大镜、讲述人等辅助选项" },
        new() { Id = "Microsoft.QuickAction.LiveCaptions", Title = "实时字幕", Glyph = "\uE7F0", Description = "系统音频实时字幕" },
        new() { Id = "Microsoft.QuickAction.ProjectL2", Title = "投影", Glyph = "\uE7F4", Description = "多屏扩展与复制模式" },
        new() { Id = "Microsoft.QuickAction.Cast", Title = "投放", Glyph = "\uEC15", Description = "无线投屏到外部显示器" },
        new() { Id = "Microsoft.QuickAction.NearShare", Title = "就近共享", Glyph = "\uE72D", Description = "局域网快速传文件" },
        new() { Id = "Microsoft.QuickAction.RotationLock", Title = "旋转锁定", Glyph = "\uE755", Description = "二合一/平板屏幕方向锁定" },
        new() { Id = "Microsoft.QuickAction.Vpn", Title = "VPN", Glyph = "\uE705", Description = "系统 VPN 快捷入口" }
    };

    public ConfigService(string? dataDirOverride = null)
    {
        _dataDir = string.IsNullOrWhiteSpace(dataDirOverride) ? DataDir : Path.GetFullPath(dataDirOverride);
        Directory.CreateDirectory(_dataDir);
        Load();
    }

    public void Load()
    {
        LastLoadError = null;
        LastSaveError = null;
        if (!File.Exists(ConfigPath))
        {
            Current = new AppConfig();
            // Create an initial file, but a failed initial save is reported, not thrown
            // from the UI constructor.
            Save(notifyHook: false);
            return;
        }
        try
        {
            var parsed = TryReadValid(ConfigPath);
            if (parsed != null)
            {
                Current = parsed;
                return;
            }
            // Keep the damaged main file untouched for diagnosis. Recover from
            // the last known-good atomic backup, otherwise use defaults.
            var backup = TryReadValid(BackupPath);
            Current = backup ?? new AppConfig();
            LastLoadError = backup != null
                ? "config.json 无法解析，已从 config.json.bak 恢复；诊断文件未覆盖。"
                : "config.json 无法解析且没有有效备份，本会话使用默认配置；原文件未覆盖。";
        }
        catch (Exception ex)
        {
            Current = new AppConfig();
            LastLoadError = "读取配置失败：" + ex.GetType().Name + "；本会话使用默认配置。";
        }
    }

    private static AppConfig? TryReadValid(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;
            var parsed = JsonSerializer.Deserialize<AppConfig>(json);
            if (parsed == null) return null;
            if (parsed.CustomActions == null || parsed.TileOrder == null || parsed.HiddenTileIds == null) return null;
            return parsed;
        }
        catch
        {
            return null;
        }
    }

    private static void MoveReplaceWithRetry(string source, string destination)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 19)
            {
                // Windows replacement can briefly fail while a reader opened the
                // old file without FILE_SHARE_DELETE. The old file remains whole;
                // retry the same atomic rename without truncating it.
                Thread.Sleep(5);
            }
        }
    }

    public bool Save(bool notifyHook = true)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(_dataDir);
            var json = JsonSerializer.Serialize(Current, JsonOpts);
            tmp = ConfigPath + ".tmp-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8];
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }
            // Back up only a currently valid main file; never overwrite a good
            // backup with damaged/half-written bytes.
            if (File.Exists(ConfigPath))
            {
                var currentValid = TryReadValid(ConfigPath) != null;
                if (currentValid)
                {
                    var btmp = BackupPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
                    try
                    {
                        File.Copy(ConfigPath, btmp, overwrite: true);
                        MoveReplaceWithRetry(btmp, BackupPath);
                    }
                    finally
                    {
                        try { if (File.Exists(btmp)) File.Delete(btmp); } catch { }
                    }
                }
            }
            // Same-volume rename replace: readers see old or new complete file,
            // never a truncated write.
            MoveReplaceWithRetry(tmp, ConfigPath);
            tmp = null;
            LastSaveError = null;
            if (notifyHook) SignalHookReload();
            ConfigChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            LastSaveError = "保存配置失败（" + ex.GetType().Name + "）；当前磁盘配置可能仍是上一版。";
            return false;
        }
        finally
        {
            if (tmp != null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    public bool ResetDefaults()
    {
        var previous = Current;
        // Factory defaults follow a concrete persisted language: the App resets
        // to the OS default language, and default action titles are generated
        // for that same language so the first frame after the reset is coherent.
        string defaultLanguage = Loc.DetectDefaultLanguage();
        Current = new AppConfig
        {
            Language = defaultLanguage,
            CustomActions = AppConfig.CreateDefaultCustomActions(defaultLanguage)
        };
        if (Save(notifyHook: true)) return true;
        Current = previous;
        return false;
    }

    public void SignalHookReload()
    {
        IntPtr h = OpenEventW(EVENT_MODIFY_STATE, false, "Local\\WinControlBar_ReloadEvent");
        if (h != IntPtr.Zero)
        {
            SetEvent(h);
            CloseHandle(h);
        }
    }

    public List<KnownTileInfo> GetMergedTiles(string? discoveredPathOverride = null)
    {
        string discoveredPath = discoveredPathOverride ?? DiscoveredPath;
        var map = BuiltInCatalog.ToDictionary(t => t.Id, t => t, StringComparer.OrdinalIgnoreCase);
        var result = new List<KnownTileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (File.Exists(discoveredPath))
            {
                var json = File.ReadAllText(discoveredPath);
                var discovered = JsonSerializer.Deserialize<List<DiscoveredTile>>(json);
                if (discovered != null && discovered.Count > 0)
                {
                    foreach (var d in discovered.OrderBy(x => x.Index))
                    {
                        if (string.IsNullOrWhiteSpace(d.Id) || !seen.Add(d.Id)) continue;
                        if (map.TryGetValue(d.Id, out var known))
                        {
                            result.Add(new KnownTileInfo
                            {
                                Id = d.Id,
                                Title = Loc.IsZh
                                    ? (string.IsNullOrWhiteSpace(d.Title) ? known.Title : d.Title)
                                    : Loc.TileTitle(d.Id, string.IsNullOrWhiteSpace(d.Title) ? known.Title : d.Title),
                                Glyph = known.Glyph,
                                Description = Loc.TileDesc(d.Id, known.Description)
                            });
                        }
                        else
                        {
                            // Discovered-only quick actions still go through the
                            // same localization map (e.g. EnergySaverAcOnly);
                            // unknown ids keep the system title and generic note.
                            string discoveredTitle = string.IsNullOrWhiteSpace(d.Title) ? d.Id : d.Title;
                            result.Add(new KnownTileInfo
                            {
                                Id = d.Id,
                                Title = Loc.TileTitle(d.Id, discoveredTitle),
                                Glyph = "\uE713",
                                Description = Loc.TileDesc(d.Id, Loc.T("tl_discovered_desc"))
                            });
                        }
                    }
                    return ApplySavedOrder(result);
                }
            }
        }
        catch { }

        return ApplySavedOrder(BuiltInCatalog.Select(t => new KnownTileInfo
        {
            Id = t.Id,
            Title = Loc.IsZh ? t.Title : Loc.TileTitle(t.Id, t.Title),
            Glyph = t.Glyph,
            Description = Loc.TileDesc(t.Id, t.Description)
        }).ToList());
    }

    private List<KnownTileInfo> ApplySavedOrder(List<KnownTileInfo> list)
    {
        if (Current.TileOrder == null || Current.TileOrder.Count == 0) return list;
        var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Current.TileOrder.Count; i++)
        {
            if (!orderMap.ContainsKey(Current.TileOrder[i])) orderMap[Current.TileOrder[i]] = i;
        }
        return list
            .Select((item, idx) => (item, idx))
            .OrderBy(x => orderMap.TryGetValue(x.item.Id, out int rank) ? rank : 10000 + x.idx)
            .Select(x => x.item)
            .ToList();
    }
}
