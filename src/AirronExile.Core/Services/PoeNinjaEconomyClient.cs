using System.Text.Json;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public sealed class PoeNinjaEconomyClient
{
    private const string IndexStateUrl = "https://poe.ninja/poe2/api/data/index-state";
    private const string ExchangeOverviewUrlTemplate = "https://poe.ninja/poe2/api/economy/exchange/current/overview?league={0}&type={1}";

    private static readonly string[] ActiveCategories =
    [
        "Currency",
        "Fragments",
        "Runes",
        "SoulCores",
        "Essences",
        "Ritual",
        "Expedition",
        "Delirium",
        "Breach",
        "Abyss",
        "UncutGems",
        "LineageSupportGems",
        "Idols"
    ];

    private readonly HttpClient _http;

    public PoeNinjaEconomyClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? CreateDefaultHttpClient();
    }

    public static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AirronExile/1.0 (+https://github.com/airronkennedy/airron-poe2)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    public async Task<List<LeagueInfo>> FetchLeaguesAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(IndexStateUrl, ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var leagues = new List<LeagueInfo>();
            if (doc.RootElement.TryGetProperty("economyLeagues", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    string name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    leagues.Add(new LeagueInfo
                    {
                        Name = name,
                        DisplayName = el.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? name : name,
                        Url = el.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                        Hardcore = el.TryGetProperty("hardcore", out var hc) && hc.ValueKind == JsonValueKind.True,
                        Indexed = el.TryGetProperty("indexed", out var ix) && ix.ValueKind == JsonValueKind.True
                    });
                }
            }

            if (leagues.Count > 0) return leagues;
        }
        catch
        {
            // Fall through to default leagues list
        }

        return GetDefaultLeagues();
    }

    public async Task<EconomySnapshot> FetchEconomyAsync(string league, CancellationToken ct = default)
    {
        string targetLeague = string.IsNullOrWhiteSpace(league) ? "Conquerors of Wraeclast" : league.Trim();
        var allItems = new Dictionary<string, PricedItem>(StringComparer.OrdinalIgnoreCase);
        double divToEx = 0;
        double divToChaos = 0;
        int succeededCategories = 0;

        using var gate = new SemaphoreSlim(4, 4);
        var tasks = ActiveCategories.Select(async category =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await FetchCategoryAsync(targetLeague, category, ct);
            }
            catch
            {
                return null;
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);

        foreach (var result in results)
        {
            if (result is null) continue;
            succeededCategories++;
            if (result.DivineToExalted > 0 && divToEx <= 0) divToEx = result.DivineToExalted;
            if (result.DivineToChaos > 0 && divToChaos <= 0) divToChaos = result.DivineToChaos;

            foreach (var item in result.Items)
            {
                if (!allItems.ContainsKey(item.Name) || item.DivineValue > allItems[item.Name].DivineValue)
                {
                    allItems[item.Name] = item;
                }
            }
        }

        if (succeededCategories == 0 || allItems.Count == 0)
        {
            return CreateFallbackSnapshot(targetLeague);
        }

        if (divToEx <= 0) divToEx = 250.0;
        if (divToChaos <= 0) divToChaos = 22.0;

        // Ensure core benchmark currencies exist with accurate rates
        EnsureBenchmarkItem(allItems, "divine", "Divine Orb", "Currency", 1.0, divToEx, divToChaos);
        EnsureBenchmarkItem(allItems, "exalted", "Exalted Orb", "Currency", 1.0 / divToEx, 1.0, divToChaos / divToEx);
        EnsureBenchmarkItem(allItems, "chaos", "Chaos Orb", "Currency", 1.0 / divToChaos, divToEx / divToChaos, 1.0);

        // Merge curated high-value PoE2 chase uniques (marked as estimated fallback if not in exchange API)
        foreach (var unique in GetCuratedHighValueUniques(divToEx, divToChaos))
        {
            if (!allItems.ContainsKey(unique.Name))
            {
                allItems[unique.Name] = unique;
            }
        }

        var sorted = allItems.Values
            .OrderByDescending(i => i.DivineValue)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new EconomySnapshot
        {
            League = targetLeague,
            Source = "poe.ninja (PoE2 Live)",
            SyncedAtUtc = DateTimeOffset.UtcNow,
            DivineToExaltedRate = divToEx,
            DivineToChaosRate = divToChaos,
            IsFallback = false,
            Items = sorted
        };
    }

    private async Task<CategoryResult?> FetchCategoryAsync(string league, string category, CancellationToken ct)
    {
        string url = string.Format(ExchangeOverviewUrlTemplate, Uri.EscapeDataString(league), Uri.EscapeDataString(category));
        using var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        double exRate = 0;
        double chaosRate = 0;
        if (root.TryGetProperty("core", out var core) && core.TryGetProperty("rates", out var rates))
        {
            if (rates.TryGetProperty("exalted", out var exProp) && exProp.TryGetDouble(out var exVal))
                exRate = exVal;
            if (rates.TryGetProperty("chaos", out var chProp) && chProp.TryGetDouble(out var chVal))
                chaosRate = chVal;
        }

        double effectiveExRate = exRate > 0 ? exRate : 250.0;
        double effectiveChaosRate = chaosRate > 0 ? chaosRate : 22.0;

        var metaById = new Dictionary<string, (string Name, string Cat)>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("items", out var itemsArr) && itemsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in itemsArr.EnumerateArray())
            {
                string id = it.TryGetProperty("id", out var idP) ? idP.GetString() ?? "" : "";
                string name = it.TryGetProperty("name", out var nmP) ? nmP.GetString() ?? "" : "";
                string cat = it.TryGetProperty("category", out var cP) ? cP.GetString() ?? category : category;
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                {
                    metaById[id] = (name, cat);
                }
            }
        }

        var items = new List<PricedItem>();
        if (root.TryGetProperty("lines", out var linesArr) && linesArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in linesArr.EnumerateArray())
            {
                string id = line.TryGetProperty("id", out var idP) ? idP.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(id)) continue;

                if (!metaById.TryGetValue(id, out var meta)) continue;
                double divVal = line.TryGetProperty("primaryValue", out var pv) && pv.TryGetDouble(out var d) ? d : 0;
                double vol = line.TryGetProperty("volumePrimaryValue", out var vv) && vv.TryGetDouble(out var v) ? v : 0;
                double? change = null;
                if (line.TryGetProperty("sparkline", out var sp) &&
                    sp.ValueKind == JsonValueKind.Object &&
                    sp.TryGetProperty("totalChange", out var tc) &&
                    tc.TryGetDouble(out var tcVal))
                {
                    change = tcVal;
                }

                items.Add(new PricedItem
                {
                    Id = id,
                    Name = meta.Name,
                    Category = meta.Cat,
                    DivineValue = divVal,
                    ExaltedValue = divVal * effectiveExRate,
                    ChaosValue = divVal * effectiveChaosRate,
                    VolumeDivine = vol,
                    ChangePercent7d = change,
                    IsEstimatedFallback = false
                });
            }
        }

        return new CategoryResult(items, exRate, chaosRate);
    }

    private static void EnsureBenchmarkItem(
        Dictionary<string, PricedItem> map,
        string id,
        string name,
        string category,
        double divVal,
        double exVal,
        double chaosVal)
    {
        if (!map.ContainsKey(name))
        {
            map[name] = new PricedItem
            {
                Id = id,
                Name = name,
                Category = category,
                DivineValue = divVal,
                ExaltedValue = exVal,
                ChaosValue = chaosVal
            };
        }
    }

    public static List<LeagueInfo> GetDefaultLeagues() =>
    [
        new() { Name = "Conquerors of Wraeclast", DisplayName = "Conquerors of Wraeclast", Indexed = true },
        new() { Name = "HC Conquerors of Wraeclast", DisplayName = "HC Conquerors of Wraeclast", Hardcore = true },
        new() { Name = "Standard", DisplayName = "Standard" },
        new() { Name = "Hardcore", DisplayName = "Hardcore", Hardcore = true }
    ];

    public static EconomySnapshot CreateFallbackSnapshot(string league)
    {
        const double divToEx = 250.0;
        const double divToChaos = 22.0;

        var items = new List<PricedItem>
        {
            FallbackItem("Mirror of Kalandra", "Currency", 1200.0, divToEx, divToChaos),
            FallbackItem("Hinekora's Lock", "Currency", 300.0, divToEx, divToChaos),
            FallbackItem("Perfect Exalted Orb", "Currency", 2.0, divToEx, divToChaos),
            FallbackItem("Fracturing Orb", "Currency", 1.7, divToEx, divToChaos),
            FallbackItem("Perfect Chaos Orb", "Currency", 1.6, divToEx, divToChaos),
            FallbackItem("Divine Orb", "Currency", 1.0, divToEx, divToChaos),
            FallbackItem("Perfect Jeweller's Orb", "Currency", 0.65, divToEx, divToChaos),
            FallbackItem("Orb of Annulment", "Currency", 0.16, divToEx, divToChaos),
            FallbackItem("Orb of Chance", "Currency", 0.08, divToEx, divToChaos),
            FallbackItem("Greater Jeweller's Orb", "Currency", 0.06, divToEx, divToChaos),
            FallbackItem("Chaos Orb", "Currency", 1.0 / divToChaos, divToEx, divToChaos),
            FallbackItem("Gemcutter's Prism", "Currency", 0.03, divToEx, divToChaos),
            FallbackItem("Vaal Orb", "Currency", 0.015, divToEx, divToChaos),
            FallbackItem("Exalted Orb", "Currency", 1.0 / divToEx, divToEx, divToChaos),
            FallbackItem("An Audience with the King", "Fragments", 4.5, divToEx, divToChaos),
            FallbackItem("Omen of Whittling", "Ritual", 12.0, divToEx, divToChaos),
            FallbackItem("Omen of Sinistral Erasure", "Ritual", 8.0, divToEx, divToChaos),
            FallbackItem("Omen of Dextral Erasure", "Ritual", 8.0, divToEx, divToChaos),
            FallbackItem("Omen of Sinistral Annulment", "Ritual", 6.0, divToEx, divToChaos),
            FallbackItem("Omen of Dextral Annulment", "Ritual", 6.0, divToEx, divToChaos),
            FallbackItem("Soul Core of Azcapa", "SoulCores", 1.2, divToEx, divToChaos),
            FallbackItem("Soul Core of Citaqualotl", "SoulCores", 0.4, divToEx, divToChaos)
        };

        items.AddRange(GetCuratedHighValueUniques(divToEx, divToChaos));

        return new EconomySnapshot
        {
            League = league,
            Source = "Bundled PoE2 Fallback Table (Offline)",
            SyncedAtUtc = DateTimeOffset.UtcNow,
            DivineToExaltedRate = divToEx,
            DivineToChaosRate = divToChaos,
            IsFallback = true,
            Items = items.OrderByDescending(i => i.DivineValue).ToList()
        };
    }

    private static List<PricedItem> GetCuratedHighValueUniques(double divToEx, double divToChaos) =>
    [
        FallbackItem("Temporalis", "Unique", 180.0, divToEx, divToChaos),
        FallbackItem("Astramentis", "Unique", 120.0, divToEx, divToChaos),
        FallbackItem("Dream Fragments", "Unique", 65.0, divToEx, divToChaos),
        FallbackItem("Headhunter", "Unique", 50.0, divToEx, divToChaos),
        FallbackItem("Kalandra's Touch", "Unique", 45.0, divToEx, divToChaos),
        FallbackItem("Original Sin", "Unique", 40.0, divToEx, divToChaos),
        FallbackItem("Ingenuity", "Unique", 18.0, divToEx, divToChaos),
        FallbackItem("Against the Darkness", "Unique", 12.0, divToEx, divToChaos),
        FallbackItem("Controlled Metamorphosis", "Unique", 8.0, divToEx, divToChaos),
        FallbackItem("Morior Invictus", "Unique", 6.0, divToEx, divToChaos),
        FallbackItem("Hand of Wisdom and Action", "Unique", 4.0, divToEx, divToChaos),
        FallbackItem("Melting Maelstrom", "Unique", 3.5, divToEx, divToChaos),
        FallbackItem("The Adorned", "Unique", 10.0, divToEx, divToChaos),
        FallbackItem("Rite of Passage", "Unique", 5.0, divToEx, divToChaos)
    ];

    private static PricedItem FallbackItem(string name, string category, double divVal, double divToEx, double divToChaos) =>
        new()
        {
            Id = name.ToLowerInvariant().Replace(" ", "-"),
            Name = name,
            Category = category,
            DivineValue = divVal,
            ExaltedValue = divVal * divToEx,
            ChaosValue = divVal * divToChaos,
            IsEstimatedFallback = true
        };

    private sealed record CategoryResult(List<PricedItem> Items, double DivineToExalted, double DivineToChaos);
}
