using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class PriceEvaluatorTests
{
    [Fact]
    public void EvaluatesDivineOrbAsJackpotWithStackTotalAndFastSellNote()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds { JackpotInDivines = 1.0, JackpotExalted = 250.0 };

        var item = new ParsedPoe2Item
        {
            ItemClass = "Stackable Currency",
            Rarity = ItemRarity.Currency,
            Name = "Divine Orb",
            BaseType = "Divine Orb",
            StackSize = 3
        };

        var result = PriceEvaluator.Evaluate(item, snapshot, thresholds);

        Assert.Equal(SellTier.Jackpot, result.Tier);
        Assert.Equal("JACKPOT", result.TierLabel);
        Assert.Equal(1.0, result.EstimatedDivine);
        Assert.Equal(3.0, result.StackTotalDivine);
        Assert.Contains("Stack x3", result.PriceSubline);
        Assert.StartsWith("~b/o ", result.FastSellBuyoutNote);
        Assert.StartsWith("https://www.pathofexile.com/trade2/search/poe2/", result.TradeSearchUrl);
    }

    [Fact]
    public void HighlightsHighValueRareBootsWithTrade2ActionAdvice()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds();

        var item = new ParsedPoe2Item
        {
            ItemClass = "Boots",
            Rarity = ItemRarity.Rare,
            Name = "Tempest Stride",
            BaseType = "Sekhema Sandals",
            ItemLevel = 82,
            ModLines =
            [
                "35% increased Movement Speed",
                "+130 to maximum Life",
                "+42% to Fire Resistance",
                "+40% to Cold Resistance",
                "+38% to Lightning Resistance"
            ]
        };

        var result = PriceEvaluator.Evaluate(item, snapshot, thresholds);

        Assert.Equal(SellTier.Jackpot, result.Tier);
        Assert.Equal("PRICE CHECK ON TRADE2 (HIGH POTENTIAL)", result.ActionAdviceBadge);
        Assert.Contains(result.Highlights, h => h.Category == "Movement Speed");
        Assert.Contains(result.Highlights, h => h.Category == "Life");
        Assert.Contains(result.Highlights, h => h.Category == "Tri-Res");
    }

    [Fact]
    public void AdvisesDumpTabForMidTierRareAndVendorForWeakRare()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds();

        var midRare = new ParsedPoe2Item
        {
            ItemClass = "Rings",
            Rarity = ItemRarity.Rare,
            Name = "Solid Band",
            BaseType = "Ruby Ring",
            ModLines = ["+85 to maximum Life", "+35% to Fire Resistance", "+32% to Cold Resistance"]
        };

        var midResult = PriceEvaluator.Evaluate(midRare, snapshot, thresholds);
        Assert.Equal(SellTier.Sellable, midResult.Tier);
        Assert.Equal("LIST IN DUMP TAB (5-15 EX)", midResult.ActionAdviceBadge);
        Assert.Equal("~b/o 10 exalted", midResult.FastSellBuyoutNote);

        var weakRare = new ParsedPoe2Item
        {
            ItemClass = "Gloves",
            Rarity = ItemRarity.Rare,
            Name = "Broken Grip",
            BaseType = "Suede Bracers",
            ModLines = ["+12 to maximum Life", "+8% to Fire Resistance"]
        };

        var weakResult = PriceEvaluator.Evaluate(weakRare, snapshot, thresholds);
        Assert.Equal(SellTier.LowValue, weakResult.Tier);
        Assert.Equal("LIKELY VENDOR / DISENCHANT", weakResult.ActionAdviceBadge);
    }

    [Fact]
    public void FormatsBuyoutNotesAndConvertsCurrencyAccurately()
    {
        Assert.Equal("~b/o 1.5 divine", PriceEvaluator.FormatBuyoutNote(1.52, 380.0));
        Assert.Equal("~b/o 18 exalted", PriceEvaluator.FormatBuyoutNote(0.072, 18.4));
        Assert.Equal("~b/o 1 exalted", PriceEvaluator.FormatBuyoutNote(0.001, 0.2));

        var conv = PriceEvaluator.ConvertCurrency(2.0, "Divine Orb", 250.0, 20.0);
        Assert.Equal(2.0, conv.Divines, 3);
        Assert.Equal(500.0, conv.Exalted, 1);
        Assert.Equal(40.0, conv.Chaos, 1);
        Assert.Equal("~b/o 1.8 divine", conv.FastSellNote);
    }

    [Fact]
    public void FormatsDivineAndExaltedPricesCleanly()
    {
        Assert.Equal("2.5 Div (625 Ex)", PricedItem.FormatPrice(2.5, 625.0));
        Assert.Equal("15.5 Ex (0.062 Div)", PricedItem.FormatPrice(0.062, 15.5));
        Assert.Equal("0.5 Ex", PricedItem.FormatPrice(0.002, 0.5));
    }
}
