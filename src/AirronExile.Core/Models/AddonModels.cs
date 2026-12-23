using System.Text.Json.Serialization;

namespace AirronExile.Core.Models;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AddonManifest))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(EconomySnapshot))]
[JsonSerializable(typeof(List<LeagueInfo>))]
public sealed partial class AirronExileJsonContext : JsonSerializerContext
{
}

public sealed class AddonManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("updatedAt")]
    public string UpdatedAt { get; set; } = string.Empty;

    [JsonPropertyName("addons")]
    public List<AddonEntry> Addons { get; set; } = new();
}

public sealed class AddonEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.3.0";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "builtin";

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("tosSafeNote")]
    public string TosSafeNote { get; set; } = "GGG ToS-safe (external/filter only)";
}

public sealed class CustomAddonRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "filter";

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class AppSettings
{
    [JsonPropertyName("selectedLeague")]
    public string SelectedLeague { get; set; } = "Conquerors of Wraeclast";

    [JsonPropertyName("poe2FilterDirectory")]
    public string Poe2FilterDirectory { get; set; } = string.Empty;

    [JsonPropertyName("poe2ExecutablePath")]
    public string Poe2ExecutablePath { get; set; } = string.Empty;

    [JsonPropertyName("strictness")]
    public FilterStrictness Strictness { get; set; } = FilterStrictness.SemiStrict;

    [JsonPropertyName("thresholds")]
    public FilterThresholds Thresholds { get; set; } = new();

    [JsonPropertyName("overlayEnabled")]
    public bool OverlayEnabled { get; set; } = true;

    [JsonPropertyName("autoClipboardWatch")]
    public bool AutoClipboardWatch { get; set; } = true;

    [JsonPropertyName("autoUpdateOnStartup")]
    public bool AutoUpdateOnStartup { get; set; } = true;

    [JsonPropertyName("autoTrade2Check")]
    public bool AutoTrade2Check { get; set; } = true;

    [JsonPropertyName("showLegendBar")]
    public bool ShowLegendBar { get; set; } = false;

    [JsonPropertyName("overlayAutoHideSeconds")]
    public int OverlayAutoHideSeconds { get; set; } = 8;

    [JsonPropertyName("hotkeyModifiers")]
    public string HotkeyModifiers { get; set; } = "Ctrl";

    [JsonPropertyName("hotkeyKey")]
    public string HotkeyKey { get; set; } = "D";

    [JsonPropertyName("minimizeToTray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("enabledAddons")]
    public Dictionary<string, bool> EnabledAddons { get; set; } = new()
    {
        ["airronexile-highvalue-filter"] = true,
        ["airronexile-price-overlay"] = true,
        ["neversink-poe2-filter"] = false
    };

    [JsonPropertyName("autoRefreshPricesEnabled")]
    public bool AutoRefreshPricesEnabled { get; set; } = true;

    [JsonPropertyName("autoRefreshIntervalMinutes")]
    public int AutoRefreshIntervalMinutes { get; set; } = 120;

    [JsonPropertyName("autoRebuildFilterOnRefresh")]
    public bool AutoRebuildFilterOnRefresh { get; set; } = true;

    [JsonPropertyName("showSpikeAlerts")]
    public bool ShowSpikeAlerts { get; set; } = true;

    [JsonPropertyName("customAddons")]
    public List<CustomAddonRecord> CustomAddons { get; set; } = new();
}
