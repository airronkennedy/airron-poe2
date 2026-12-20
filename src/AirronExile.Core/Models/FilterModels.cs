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
    [JsonPropertyName("jackpotExalted")]
    public double JackpotExalted { get; set; } = 250.0;

    [JsonPropertyName("highValueExalted")]
    public double HighValueExalted { get; set; } = 20.0;

    [JsonPropertyName("valuableExalted")]
    public double ValuableExalted { get; set; } = 5.0;

    [JsonPropertyName("worthSellingExalted")]
    public double WorthSellingExalted { get; set; } = 1.0;

    [JsonPropertyName("jackpotInDivines")]
    public double JackpotInDivines { get; set; } = 1.0;
}

public sealed class FilterBuildResult
{
    public string FilterContent { get; set; } = string.Empty;
    public int JackpotCount { get; set; }
    public int HighValueCount { get; set; }
    public int ValuableCount { get; set; }
    public int WorthSellingCount { get; set; }
    public int TotalRuleBlocks { get; set; }
    public string League { get; set; } = string.Empty;
    public FilterStrictness Strictness { get; set; }
}
