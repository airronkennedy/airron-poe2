using System.Security.Cryptography;
using System.Text.Json;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public sealed class AddonSyncService
{
    public const string RepoOwner = "airronkennedy";
    public const string RepoName = "airron-poe2";
    public const string ManifestUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/addons-latest/manifest.json";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string NeverSinkSemiStrictUrl = "https://raw.githubusercontent.com/NeverSinkDev/NeverSink-PoE2litefilter/main/NeverSink's%20filter%202%20-%202-SEMI-STRICT.filter";
    public const string NeverSinkFileName = "NeverSink_PoE2_SemiStrict.filter";

    private readonly HttpClient _http;

    public AddonSyncService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? PoeNinjaEconomyClient.CreateDefaultHttpClient();
    }

    public async Task<AddonManifest> FetchManifestAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(ManifestUrl, ct);
            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize(json, AirronExileJsonContext.Default.AddonManifest);
            if (parsed != null && parsed.Addons.Count > 0)
            {
                return parsed;
            }
        }
        catch
        {
            // Fall back to default built-in manifest
        }

        return CreateDefaultManifest();
    }

    public async Task<(bool UpdateAvailable, string LatestTag, string DownloadUrl, string ExeDownloadUrl)> CheckAppUpdateAsync(
        string currentVersion,
        CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode) return (false, currentVersion, string.Empty, string.Empty);

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            string htmlUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(tag)) return (false, currentVersion, htmlUrl, string.Empty);

            string exeUrl = string.Empty;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    if (string.Equals(assetName, "AirronExile.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "";
                    }
                }
            }

            string cleanLatest = tag.TrimStart('v', 'V');
            string cleanCurrent = currentVersion.TrimStart('v', 'V');

            if (Version.TryParse(cleanLatest, out var latestVer) &&
                Version.TryParse(cleanCurrent, out var curVer) &&
                latestVer > curVer)
            {
                return (true, tag, htmlUrl, exeUrl);
            }

            return (false, tag, htmlUrl, exeUrl);
        }
        catch
        {
            return (false, currentVersion, string.Empty, string.Empty);
        }
    }

    public async Task<string> SyncNeverSinkFilterAsync(string filterDirectory, CancellationToken ct = default)
    {
        Directory.CreateDirectory(filterDirectory);
        string destPath = Path.Combine(filterDirectory, NeverSinkFileName);
        string content = await _http.GetStringAsync(NeverSinkSemiStrictUrl, ct);
        await File.WriteAllTextAsync(destPath, content, ct);
        return destPath;
    }

    public static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        byte[] hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static AddonManifest CreateDefaultManifest() => new()
    {
        SchemaVersion = 1,
        UpdatedAt = DateTimeOffset.UtcNow.ToString("O"),
        Addons =
        [
            new AddonEntry
            {
                Id = "airronexile-highvalue-filter",
                Name = "AirronExile 7-Tier Price-Bracket Loot Filter",
                Description = "Deep live-economy PoE2 .filter powered by poe.ninja + poe2scout (500+ live uniques, currencies, omens, runes, soul cores, tiered rares, uncut gems, chancing & iLvl 82+ crafting bases).",
                Version = "1.2.2",
                Kind = "builtin",
                FileName = LootFilterGenerator.DefaultFilterFileName,
                DownloadUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/addons-latest/{LootFilterGenerator.DefaultFilterFileName}",
                TosSafeNote = "Standard GGG .filter file in Documents/My Games/Path of Exile 2"
            },
            new AddonEntry
            {
                Id = "airronexile-price-overlay",
                Name = "AirronExile Non-Activating Price Overlay & F8 Legend Bar",
                Description = "Hover any item in PoE2 and press Ctrl+C (auto-clipboard) or Ctrl+D for instant live pricing (all uniques, currencies, chancing & crafting bases, tiered rares) + toggleable F8 Mini Color-to-Price Bar.",
                Version = "1.2.2",
                Kind = "builtin",
                TosSafeNote = "External non-activating clipboard overlay (no memory reading or DLL injection)"
            },
            new AddonEntry
            {
                Id = "neversink-poe2-filter",
                Name = "NeverSink PoE2 Filter Sync",
                Description = "One-click download of NeverSink's official PoE2 Semi-Strict filter directly into your PoE2 filter folder.",
                Version = "latest",
                Kind = "filter",
                FileName = NeverSinkFileName,
                DownloadUrl = NeverSinkSemiStrictUrl,
                TosSafeNote = "Official NeverSink-PoE2litefilter .filter file"
            }
        ]
    };
}
