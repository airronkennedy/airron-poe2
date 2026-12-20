namespace AirronExile.Core.Models;

public enum ItemRarity
{
    Unknown,
    Normal,
    Magic,
    Rare,
    Unique,
    Currency,
    Gem
}

public sealed class ParsedPoe2Item
{
    public string RawText { get; set; } = string.Empty;
    public string ItemClass { get; set; } = string.Empty;
    public ItemRarity Rarity { get; set; } = ItemRarity.Unknown;
    public string Name { get; set; } = string.Empty;
    public string BaseType { get; set; } = string.Empty;
    public int? ItemLevel { get; set; }
    public int? WaystoneTier { get; set; }
    public int? GemLevel { get; set; }
    public int? Quality { get; set; }
    public int? StackSize { get; set; }
    public int? Sockets { get; set; }
    public bool IsCorrupted { get; set; }
    public bool IsUnidentified { get; set; }
    public double? PhysicalDps { get; set; }
    public double? ElementalDps { get; set; }
    public double? TotalDps { get; set; }
    public List<string> ModLines { get; set; } = new();

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(Name) || string.Equals(Name, BaseType, StringComparison.OrdinalIgnoreCase)
            ? BaseType
            : $"{Name} ({BaseType})";

    public string LookupKey =>
        Rarity is ItemRarity.Unique or ItemRarity.Currency or ItemRarity.Gem
            ? (string.IsNullOrWhiteSpace(Name) ? BaseType : Name)
            : BaseType;
}

public sealed class RareModHighlight
{
    public string Category { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public int Score { get; set; }
}

public sealed class PriceCheckResult
{
    public ParsedPoe2Item Item { get; set; } = new();
    public SellTier Tier { get; set; } = SellTier.LowValue;
    public string TierLabel { get; set; } = "LOW VALUE";
    public string ActionAdviceBadge { get; set; } = string.Empty;
    public string PriceHeadline { get; set; } = "No direct price";
    public string PriceSubline { get; set; } = string.Empty;
    public string MarketPriceText { get; set; } = string.Empty;
    public string FastSellPriceText { get; set; } = string.Empty;
    public string FastSellBuyoutNote { get; set; } = string.Empty;
    public double? EstimatedExalted { get; set; }
    public double? EstimatedDivine { get; set; }
    public double? StackTotalExalted { get; set; }
    public double? StackTotalDivine { get; set; }
    public string DataSource { get; set; } = string.Empty;
    public string SellAdvice { get; set; } = string.Empty;
    public string TradeSearchUrl { get; set; } = string.Empty;
    public List<RareModHighlight> Highlights { get; set; } = new();
}

public sealed class SessionLootEntry
{
    public string TimeText { get; set; } = string.Empty;
    public string ItemTitle { get; set; } = string.Empty;
    public string TierLabel { get; set; } = string.Empty;
    public string PriceSummary { get; set; } = string.Empty;
    public string FastSellNote { get; set; } = string.Empty;
    public double ExaltedValue { get; set; }
    public double DivineValue { get; set; }
}
