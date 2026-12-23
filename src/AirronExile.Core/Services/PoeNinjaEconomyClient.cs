using System.Text.Json;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public sealed class PoeNinjaEconomyClient
{
    private const string IndexStateUrl = "https://poe.ninja/poe2/api/data/index-state";
    private const string ExchangeOverviewUrlTemplate = "https://poe.ninja/poe2/api/economy/exchange/current/overview?league={0}&type={1}";
    private const string Poe2ScoutUniqueUrlTemplate = "https://api.poe2scout.com/poe2/Leagues/{0}/Uniques/ByCategory?category={1}&page={2}&perPage=100&referenceCurrency=exalted";

    private static readonly string[] ActiveExchangeCategories =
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

    private static readonly string[] UniqueCategories =
    [
        "accessory",
        "weapon",
        "armour",
        "flask",
        "jewel",
        "sanctum",
        "map"
    ];

    // poe2scout labels unique tablet bases "X Precursor Tablet"; NeverSink's PoE2 filter
    // uses the in-game base names "X Tablet". Emit both so unique tablets match either way.
    // LootFilterGenerator maps any remaining "X Precursor Tablet" labels to "X Tablet" before writing.
    private static readonly Dictionary<string, string> TabletBaseAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Abyss Precursor Tablet"] = "Abyss Tablet",
        ["Breach Precursor Tablet"] = "Breach Tablet",
        ["Delirium Precursor Tablet"] = "Delirium Tablet",
        ["Expedition Precursor Tablet"] = "Expedition Tablet",
        ["Irradiated Precursor Tablet"] = "Irradiated Tablet",
        ["Overseer Precursor Tablet"] = "Overseer Tablet",
        ["Ritual Precursor Tablet"] = "Ritual Tablet",
        ["Temple Precursor Tablet"] = "Temple Tablet"
    };

    private readonly HttpClient _http;

    public PoeNinjaEconomyClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? CreateDefaultHttpClient();
    }

    public static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AirronExile/1.2 (+https://github.com/airronkennedy/airron-poe2)");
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
        var exchangeTasks = ActiveExchangeCategories.Select(async category =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await FetchExchangeCategoryAsync(targetLeague, category, ct);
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

        var exchangeResults = await Task.WhenAll(exchangeTasks);

        foreach (var result in exchangeResults)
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

        if (divToEx <= 0) divToEx = 300.0;
        if (divToChaos <= 0) divToChaos = 22.0;

        EnsureBenchmarkItem(allItems, "divine", "Divine Orb", "Currency", 1.0, divToEx, divToChaos);
        EnsureBenchmarkItem(allItems, "exalted", "Exalted Orb", "Currency", 1.0 / divToEx, 1.0, divToChaos / divToEx);
        EnsureBenchmarkItem(allItems, "chaos", "Chaos Orb", "Currency", 1.0 / divToChaos, divToEx / divToChaos, 1.0);

        // Fetch live PoE2 Uniques from api.poe2scout.com across all 6 categories
        int liveUniques = 0;
        try
        {
            var liveUniqueList = await FetchAllLiveUniquesAsync(targetLeague, divToEx, divToChaos, ct);
            foreach (var u in liveUniqueList)
            {
                if (!u.Id.EndsWith("-alias", StringComparison.Ordinal)) liveUniques++;
                string key = $"unique:{u.Name}";
                if (!allItems.ContainsKey(u.Name))
                {
                    allItems[u.Name] = u;
                }
                else if (!allItems.ContainsKey(key))
                {
                    allItems[key] = u;
                }
            }
        }
        catch
        {
            // Fall through to curated fallback uniques below
        }

        // Fill any missing curated iconic chase uniques if poe2scout missed them or was unreachable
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

        string sourceLabel = liveUniques > 0
            ? $"poe.ninja + poe2scout ({liveUniques} live uniques)"
            : "poe.ninja (PoE2 Live)";

        return new EconomySnapshot
        {
            League = targetLeague,
            Source = sourceLabel,
            SyncedAtUtc = DateTimeOffset.UtcNow,
            DivineToExaltedRate = divToEx,
            DivineToChaosRate = divToChaos,
            LiveUniqueCount = liveUniques,
            IsFallback = false,
            Items = sorted
        };
    }

    private async Task<List<PricedItem>> FetchAllLiveUniquesAsync(
        string league,
        double divToEx,
        double divToChaos,
        CancellationToken ct)
    {
        var results = new List<PricedItem>();
        using var gate = new SemaphoreSlim(3, 3);

        var catTasks = UniqueCategories.Select(async cat =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await FetchUniqueCategoryAllPagesAsync(league, cat, divToEx, divToChaos, ct);
            }
            catch
            {
                return new List<PricedItem>();
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        var catLists = await Task.WhenAll(catTasks);
        foreach (var list in catLists)
        {
            results.AddRange(list);
        }
        return results;
    }

    private async Task<List<PricedItem>> FetchUniqueCategoryAllPagesAsync(
        string league,
        string category,
        double divToEx,
        double divToChaos,
        CancellationToken ct)
    {
        var items = new List<PricedItem>();
        int page = 1;
        int totalPages = 1;

        while (page <= totalPages && page <= 15)
        {
            string url = string.Format(Poe2ScoutUniqueUrlTemplate, Uri.EscapeDataString(league), Uri.EscapeDataString(category), page);
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) break;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            if (root.TryGetProperty("Pages", out var pagesProp) && pagesProp.TryGetInt32(out int p))
            {
                totalPages = p;
            }

            if (root.TryGetProperty("Items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    string name = el.TryGetProperty("Name", out var nP) ? nP.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    // ItemMetadata.base_type is the unique's real base; "Type" can be stale after base renames
                    // (e.g. Runeseeker's Call: Type "Runic Fork", base_type "Runemastered Runic Fork").
                    string baseType = "";
                    if (el.TryGetProperty("ItemMetadata", out var metaFirst) &&
                        metaFirst.ValueKind == JsonValueKind.Object &&
                        metaFirst.TryGetProperty("base_type", out var btFirst))
                    {
                        baseType = btFirst.GetString() ?? "";
                    }
                    if (string.IsNullOrWhiteSpace(baseType))
                    {
                        baseType = el.TryGetProperty("Type", out var tP) ? tP.GetString() ?? "" : "";
                    }
                    if (string.IsNullOrWhiteSpace(baseType) &&
                        el.TryGetProperty("ItemMetadata", out var meta) &&
                        meta.ValueKind == JsonValueKind.Object &&
                        meta.TryGetProperty("base_type", out var btP))
                    {
                        baseType = btP.GetString() ?? "";
                    }

                    double exPrice = 0;
                    if (el.TryGetProperty("CurrentPrice", out var cpP) && cpP.ValueKind == JsonValueKind.Number)
                    {
                        cpP.TryGetDouble(out exPrice);
                    }
                    if (exPrice <= 0) continue;

                    bool isChanceable = el.TryGetProperty("IsChanceable", out var chP) && chP.ValueKind == JsonValueKind.True;
                    double divVal = exPrice / divToEx;

                    items.Add(new PricedItem
                    {
                        Id = $"unique-{name.ToLowerInvariant().Replace(" ", "-")}",
                        Name = name,
                        BaseType = baseType,
                        Category = $"Unique ({Capitalize(category)})",
                        DivineValue = divVal,
                        ExaltedValue = exPrice,
                        ChaosValue = divVal * divToChaos,
                        IsChanceable = isChanceable,
                        IsEstimatedFallback = false
                    });

                    if (TabletBaseAliases.TryGetValue(baseType.Trim(), out var aliasBase))
                    {
                        items.Add(new PricedItem
                        {
                            Id = $"unique-{name.ToLowerInvariant().Replace(" ", "-")}-alias",
                            Name = name,
                            BaseType = aliasBase,
                            Category = $"Unique ({Capitalize(category)})",
                            DivineValue = divVal,
                            ExaltedValue = exPrice,
                            ChaosValue = divVal * divToChaos,
                            IsChanceable = isChanceable,
                            IsEstimatedFallback = false
                        });
                    }
                    else if (string.Equals(baseType.Trim(), "Precursor Tablet", StringComparison.OrdinalIgnoreCase))
                    {
                        // Generic unique Precursor Tablet: also cover the plain "Tablet" base name.
                        items.Add(new PricedItem
                        {
                            Id = $"unique-{name.ToLowerInvariant().Replace(" ", "-")}-alias",
                            Name = name,
                            BaseType = "Tablet",
                            Category = $"Unique ({Capitalize(category)})",
                            DivineValue = divVal,
                            ExaltedValue = exPrice,
                            ChaosValue = divVal * divToChaos,
                            IsChanceable = isChanceable,
                            IsEstimatedFallback = false
                        });
                    }
                }
            }

            page++;
        }

        return items;
    }

    private async Task<CategoryResult?> FetchExchangeCategoryAsync(string league, string category, CancellationToken ct)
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

        double effectiveExRate = exRate > 0 ? exRate : 300.0;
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
                    BaseType = meta.Name,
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
                BaseType = name,
                Category = category,
                DivineValue = divVal,
                ExaltedValue = exVal,
                ChaosValue = chaosVal
            };
        }
    }

    private static string Capitalize(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static List<LeagueInfo> GetDefaultLeagues() =>
    [
        new() { Name = "Conquerors of Wraeclast", DisplayName = "Conquerors of Wraeclast", Indexed = true },
        new() { Name = "HC Conquerors of Wraeclast", DisplayName = "HC Conquerors of Wraeclast", Hardcore = true },
        new() { Name = "Standard", DisplayName = "Standard" },
        new() { Name = "Hardcore", DisplayName = "Hardcore", Hardcore = true }
    ];

    public static EconomySnapshot CreateFallbackSnapshot(string league)
    {
        const double divToEx = 300.0;
        const double divToChaos = 22.0;

        var items = new List<PricedItem>
        {
            FallbackItem("Mirror of Kalandra", "Mirror of Kalandra", "Currency", 1200.0, divToEx, divToChaos),
            FallbackItem("Hinekora's Lock", "Hinekora's Lock", "Currency", 300.0, divToEx, divToChaos),
            FallbackItem("Perfect Exalted Orb", "Perfect Exalted Orb", "Currency", 2.0, divToEx, divToChaos),
            FallbackItem("Fracturing Orb", "Fracturing Orb", "Currency", 1.7, divToEx, divToChaos),
            FallbackItem("Perfect Chaos Orb", "Perfect Chaos Orb", "Currency", 1.6, divToEx, divToChaos),
            FallbackItem("Divine Orb", "Divine Orb", "Currency", 1.0, divToEx, divToChaos),
            FallbackItem("Perfect Jeweller's Orb", "Perfect Jeweller's Orb", "Currency", 0.65, divToEx, divToChaos),
            FallbackItem("Orb of Annulment", "Orb of Annulment", "Currency", 0.16, divToEx, divToChaos),
            FallbackItem("Orb of Chance", "Orb of Chance", "Currency", 0.08, divToEx, divToChaos),
            FallbackItem("Greater Jeweller's Orb", "Greater Jeweller's Orb", "Currency", 0.06, divToEx, divToChaos),
            FallbackItem("Chaos Orb", "Chaos Orb", "Currency", 1.0 / divToChaos, divToEx, divToChaos),
            FallbackItem("Gemcutter's Prism", "Gemcutter's Prism", "Currency", 0.03, divToEx, divToChaos),
            FallbackItem("Vaal Orb", "Vaal Orb", "Currency", 0.015, divToEx, divToChaos),
            FallbackItem("Exalted Orb", "Exalted Orb", "Currency", 1.0 / divToEx, divToEx, divToChaos),
            FallbackItem("An Audience with the King", "An Audience with the King", "Fragments", 4.5, divToEx, divToChaos),
            FallbackItem("Omen of Whittling", "Omen of Whittling", "Ritual", 12.0, divToEx, divToChaos),
            FallbackItem("Omen of Sinistral Erasure", "Omen of Sinistral Erasure", "Ritual", 8.0, divToEx, divToChaos),
            FallbackItem("Omen of Dextral Erasure", "Omen of Dextral Erasure", "Ritual", 8.0, divToEx, divToChaos),
            FallbackItem("Omen of Sinistral Annulment", "Omen of Sinistral Annulment", "Ritual", 6.0, divToEx, divToChaos),
            FallbackItem("Omen of Dextral Annulment", "Omen of Dextral Annulment", "Ritual", 6.0, divToEx, divToChaos),
            FallbackItem("Soul Core of Azcapa", "Soul Core of Azcapa", "SoulCores", 1.2, divToEx, divToChaos),
            FallbackItem("Soul Core of Citaqualotl", "Soul Core of Citaqualotl", "SoulCores", 0.4, divToEx, divToChaos)
        };

        items.AddRange(GetCuratedHighValueUniques(divToEx, divToChaos));

        return new EconomySnapshot
        {
            League = league,
            Source = "Bundled PoE2 Fallback Table (Offline)",
            SyncedAtUtc = DateTimeOffset.UtcNow,
            DivineToExaltedRate = divToEx,
            DivineToChaosRate = divToChaos,
            LiveUniqueCount = 0,
            IsFallback = true,
            Items = items.OrderByDescending(i => i.DivineValue).ToList()
        };
    }

    private static List<PricedItem> GetCuratedHighValueUniques(double divToEx, double divToChaos) =>
    [
        FallbackItem("Mageblood", "Utility Belt", "Unique (Accessory)", 450.0, divToEx, divToChaos, false),
        FallbackItem("Temporalis", "Silk Robe", "Unique (Armour)", 180.0, divToEx, divToChaos, false),
        FallbackItem("Astramentis", "Stellar Amulet", "Unique (Accessory)", 120.0, divToEx, divToChaos, true),
        FallbackItem("Dream Fragments", "Sapphire Ring", "Unique (Accessory)", 65.0, divToEx, divToChaos, true),
        FallbackItem("Headhunter", "Heavy Belt", "Unique (Accessory)", 50.0, divToEx, divToChaos, true),
        FallbackItem("Kalandra's Touch", "Ring", "Unique (Accessory)", 45.0, divToEx, divToChaos, false),
        FallbackItem("Original Sin", "Amethyst Ring", "Unique (Accessory)", 40.0, divToEx, divToChaos, false),
        FallbackItem("Ingenuity", "Utility Belt", "Unique (Accessory)", 18.0, divToEx, divToChaos, false),
        FallbackItem("Against the Darkness", "Time-Lost Diamond", "Unique (Jewel)", 12.0, divToEx, divToChaos, false),
        FallbackItem("Controlled Metamorphosis", "Diamond", "Unique (Jewel)", 8.0, divToEx, divToChaos, false),
        FallbackItem("Morior Invictus", "Grand Regalia", "Unique (Armour)", 6.0, divToEx, divToChaos, false),
        FallbackItem("Hand of Wisdom and Action", "Furtive Wraps", "Unique (Armour)", 4.0, divToEx, divToChaos, false),
        FallbackItem("Melting Maelstrom", "Ultimate Mana Flask", "Unique (Flask)", 3.5, divToEx, divToChaos, false),
        FallbackItem("The Adorned", "Diamond", "Unique (Jewel)", 10.0, divToEx, divToChaos, false),
        FallbackItem("Rite of Passage", "Golden Charm", "Unique (Flask)", 5.0, divToEx, divToChaos, false)
    ];

    private static PricedItem FallbackItem(
        string name,
        string baseType,
        string category,
        double divVal,
        double divToEx,
        double divToChaos,
        bool isChanceable = false) =>
        new()
        {
            Id = name.ToLowerInvariant().Replace(" ", "-"),
            Name = name,
            BaseType = baseType,
            Category = category,
            DivineValue = divVal,
            ExaltedValue = divVal * divToEx,
            ChaosValue = divVal * divToChaos,
            IsChanceable = isChanceable,
            IsEstimatedFallback = true
        };

    private sealed record CategoryResult(List<PricedItem> Items, double DivineToExalted, double DivineToChaos);
}
