using System.Text.Json.Serialization;

namespace AirronExile.Core.Models;

public enum SellTier
{
    LowValue = 0,
    Sellable = 1,
    HighValue = 2,
    Jackpot = 3
}

public sealed class LeagueInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("hardcore")]
    public bool Hardcore { get; set; }

    [JsonPropertyName("indexed")]
    public bool Indexed { get; set; }

    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;
}

public sealed class PricedItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("baseType")]
    public string BaseType { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = string.Empty;

    [JsonPropertyName("divineValue")]
    public double DivineValue { get; set; }

    [JsonPropertyName("exaltedValue")]
    public double ExaltedValue { get; set; }

    [JsonPropertyName("chaosValue")]
    public double ChaosValue { get; set; }

    [JsonPropertyName("volumeDivine")]
    public double VolumeDivine { get; set; }

    [JsonPropertyName("changePercent7d")]
    public double? ChangePercent7d { get; set; }

    [JsonPropertyName("isChanceable")]
    public bool IsChanceable { get; set; }

    [JsonPropertyName("isEstimatedFallback")]
    public bool IsEstimatedFallback { get; set; }

    [JsonIgnore]
    public bool IsUnique => Category.StartsWith("Unique", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string FormattedPrice => FormatPrice(DivineValue, ExaltedValue);

    [JsonIgnore]
    public string PriceBracketLabel => GetPriceBracketLabel(DivineValue, ExaltedValue);

    [JsonIgnore]
    public string TrendLabel
    {
        get
        {
            if (!ChangePercent7d.HasValue) return "STABLE";
            if (ChangePercent7d.Value >= 10.0) return $"RISING (+{ChangePercent7d.Value:0.#}%)";
            if (ChangePercent7d.Value <= -10.0) return $"DIPPING ({ChangePercent7d.Value:0.#}%)";
            return $"STABLE ({ChangePercent7d.Value:+0.#;-0.#;0}%)";
        }
    }

    [JsonIgnore]
    public string FastSellNote => Services.PriceEvaluator.FormatBuyoutNote(DivineValue * 0.92, ExaltedValue * 0.92);

    public static string GetPriceBracketLabel(double divineValue, double exaltedValue)
    {
        if (divineValue >= 5.0) return "T1: 5+ Div";
        if (divineValue >= 1.0) return "T2: 1-5 Div";
        if (exaltedValue >= 50.0) return "T3: 50+ Ex";
        if (exaltedValue >= 20.0) return "T4: 20-50 Ex";
        if (exaltedValue >= 5.0) return "T5: 5-20 Ex";
        if (exaltedValue >= 1.0) return "T6: 1-5 Ex";
        return "T7: <1 Ex";
    }

    public static string FormatPrice(double divineValue, double exaltedValue)
    {
        if (divineValue >= 1.0)
        {
            return $"{divineValue:0.##} Div ({exaltedValue:0.#} Ex)";
        }
        if (exaltedValue >= 1.0)
        {
            return $"{exaltedValue:0.#} Ex ({divineValue:0.###} Div)";
        }
        if (exaltedValue > 0.0)
        {
            return $"{exaltedValue:0.##} Ex";
        }
        return "< 0.1 Ex";
    }
}

public sealed class EconomySnapshot
{
    [JsonPropertyName("league")]
    public string League { get; set; } = "Conquerors of Wraeclast";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "poe.ninja + poe2scout (PoE2 Live)";

    [JsonPropertyName("syncedAtUtc")]
    public DateTimeOffset SyncedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("divineToExaltedRate")]
    public double DivineToExaltedRate { get; set; } = 300.0;

    [JsonPropertyName("divineToChaosRate")]
    public double DivineToChaosRate { get; set; } = 22.0;

    [JsonPropertyName("liveUniqueCount")]
    public int LiveUniqueCount { get; set; }

    [JsonPropertyName("isFallback")]
    public bool IsFallback { get; set; }

    [JsonPropertyName("items")]
    public List<PricedItem> Items { get; set; } = new();

    public PricedItem? FindByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim();

        PricedItem? exact = Items.FirstOrDefault(i =>
            string.Equals(i.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        return Items.FirstOrDefault(i =>
            trimmed.Contains(i.Name, StringComparison.OrdinalIgnoreCase) && i.Name.Length >= 6);
    }

    public List<PricedItem> FindUniquesByBaseType(string baseType)
    {
        if (string.IsNullOrWhiteSpace(baseType)) return new List<PricedItem>();
        string trimmed = baseType.Trim();
        return Items
            .Where(i => i.IsUnique && string.Equals(i.BaseType, trimmed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.ExaltedValue)
            .ToList();
    }
}
