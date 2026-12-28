using System.Text.Json;
using System.Text.Json.Serialization;
using WinControlBar.App.Services;

namespace WinControlBar.App.Models;

public sealed class CustomActionItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    [JsonPropertyName("title")]
    public string Title { get; set; } = "自定义按钮";

    // Stable key ("screenshot" / "lock" / "screenoff" / "taskmgr") while this
    // action is still a factory default whose title follows the UI language.
    // Absent or null means the title belongs to the user and is never translated.
    [JsonPropertyName("defaultTitleKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultTitleKey { get; set; }

    [JsonPropertyName("glyph")]
    public string Glyph { get; set; } = "\uE722";

    [JsonPropertyName("iconDarkPath")]
    public string IconDarkPath { get; set; } = "";

    [JsonPropertyName("iconLightPath")]
    public string IconLightPath { get; set; } = "";

    [JsonPropertyName("actionType")]
    public string ActionType { get; set; } = "builtin";

    [JsonPropertyName("target")]
    public string Target { get; set; } = "screenshot";

    [JsonPropertyName("placement")]
    public string Placement { get; set; } = "tile";

    [JsonPropertyName("closeBeforeExecute")]
    public bool CloseBeforeExecute { get; set; } = false;

    [JsonPropertyName("runAsAdmin")]
    public bool RunAsAdmin { get; set; } = false;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class AppConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("language")]
    public string Language { get; set; } = "";

    [JsonPropertyName("hidePager")]
    public bool HidePager { get; set; } = false;

    [JsonPropertyName("maxVisibleRows")]
    public int MaxVisibleRows { get; set; } = 3;

    [JsonPropertyName("brightnessMode")]
    public string BrightnessMode { get; set; } = "off";

    [JsonPropertyName("tileOrder")]
    public List<string> TileOrder { get; set; } = new();

    [JsonPropertyName("minimizeToTray")]
    // Thin App lifecycle: closing the window exits by default. Only an explicit
    // legacy "keep running in background" choice opts into tray residency.
    public bool MinimizeToTray { get; set; } = false;

    [JsonPropertyName("showTrayIcon")]
    public bool ShowTrayIcon { get; set; } = false;

    // User preference for the native Hub's per-user sign-in startup. The Hub CLI
    // is invoked only after an explicit start / toggle, never by this model.
    [JsonPropertyName("hubAutoStart")]
    public bool HubAutoStart { get; set; } = true;

    [JsonPropertyName("rememberScrollPosition")]
    public bool RememberScrollPosition { get; set; } = false;

    // Operator-local visibility only. Missing fields in older configs default
    // to true; providers/Hub never write these values.
    [JsonPropertyName("v2ProviderRowsEnabled")]
    public bool V2ProviderRowsEnabled { get; set; } = true;

    [JsonPropertyName("v2ProviderTilesEnabled")]
    public bool V2ProviderTilesEnabled { get; set; } = true;

    [JsonPropertyName("hiddenTileIds")]
    public List<string> HiddenTileIds { get; set; } = new()
    {
        "Microsoft.QuickAction.AirplaneMode",
        "Microsoft.QuickAction.MobileHotspot",
        "Microsoft.QuickAction.LiveCaptions"
    };

    [JsonPropertyName("customActions")]
    public List<CustomActionItem> CustomActions { get; set; } = CreateDefaultCustomActions();

    // Preserve fields written by newer/older builds instead of silently
    // dropping them on the next save.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static List<CustomActionItem> CreateDefaultCustomActions(string? language = null) => new()
    {
        new CustomActionItem
        {
            Id = "screenshot",
            Title = Loc.DefaultActionTitle("screenshot", language),
            DefaultTitleKey = "screenshot",
            Glyph = "\uE722",
            ActionType = "builtin",
            Target = "screenshot",
            Placement = "tile",
            CloseBeforeExecute = true,
            Enabled = true
        },
        new CustomActionItem
        {
            Id = "lock",
            Title = Loc.DefaultActionTitle("lock", language),
            DefaultTitleKey = "lock",
            Glyph = "\uE72E",
            ActionType = "builtin",
            Target = "lock",
            Placement = "tile",
            CloseBeforeExecute = false,
            Enabled = true
        },
        new CustomActionItem
        {
            Id = "screenoff",
            Title = Loc.DefaultActionTitle("screenoff", language),
            DefaultTitleKey = "screenoff",
            Glyph = "\uE7F4",
            ActionType = "builtin",
            Target = "screenoff",
            Placement = "tile",
            CloseBeforeExecute = true,
            Enabled = false
        },
        new CustomActionItem
        {
            Id = "taskmgr",
            Title = Loc.DefaultActionTitle("taskmgr", language),
            DefaultTitleKey = "taskmgr",
            Glyph = "\uE9D9",
            ActionType = "builtin",
            Target = "taskmgr",
            Placement = "footer",
            Enabled = true
        }
    };
}

public sealed class DiscoveredTile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("index")]
    public int Index { get; set; }
}

public sealed class KnownTileInfo
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "\uE713";
    public string Description { get; init; } = "";
}
