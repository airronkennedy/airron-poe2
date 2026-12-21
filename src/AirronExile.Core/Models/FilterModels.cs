using System.Text.Json.Serialization;

namespace AirronExile.Core.Models;

public enum FilterStrictness
{
    Regular = 0,
    SemiStrict = 1,
    Strict = 2,
    UberStrict = 3
}

public sealed class FilterThresholds
{
    [JsonPropertyName("tier1JackpotDivines")]
    public double Tier1JackpotDivines { get; set; } = 5.0;

    [JsonPropertyName("jackpotInDivines")]
    public double JackpotInDivines { get; set; } = 1.0;

    [JsonPropertyName("jackpotExalted")]
    public double JackpotExalted { get; set; } = 300.0;

    [JsonPropertyName("tier3BigTicketExalted")]
    public double Tier3BigTicketExalted { get; set; } = 50.0;

    [JsonPropertyName("highValueExalted")]
    public double HighValueExalted { get; set; } = 20.0;

    [JsonPropertyName("valuableExalted")]
    public double ValuableExalted { get; set; } = 5.0;

    [JsonPropertyName("worthSellingExalted")]
    public double WorthSellingExalted { get; set; } = 1.0;
}

public sealed class FilterBuildResult
{
    public string FilterContent { get; set; } = string.Empty;
    public int Tier1Count { get; set; }
    public int Tier2Count { get; set; }
    public int Tier3Count { get; set; }
    public int Tier4Count { get; set; }
    public int Tier5Count { get; set; }
    public int Tier6Count { get; set; }
    public int UniqueBasesTieredCount { get; set; }
    public int ChancingBasesCount { get; set; }
    public int TotalRuleBlocks { get; set; }
    public string League { get; set; } = string.Empty;
    public FilterStrictness Strictness { get; set; }

    // Backward-compatible summary properties
    public int JackpotCount => Tier1Count + Tier2Count;
    public int HighValueCount => Tier3Count + Tier4Count;
    public int ValuableCount => Tier5Count;
    public int WorthSellingCount => Tier6Count;
}
