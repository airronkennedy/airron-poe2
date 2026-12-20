using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class PriceEvaluatorTests
{
    [Fact]
    public void EvaluatesDivineOrbAsJackpotWithStackTotal()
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
        Assert.StartsWith("https://www.pathofexile.com/trade2/search/poe2/", result.TradeSearchUrl);
    }

    [Fact]
    public void HighlightsHighValueRareBoots()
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
        Assert.Contains(result.Highlights, h => h.Category == "Movement Speed");
        Assert.Contains(result.Highlights, h => h.Category == "Life");
        Assert.Contains(result.Highlights, h => h.Category == "Tri-Res");
    }

    [Fact]
    public void FormatsDivineAndExaltedPricesCleanly()
    {
        Assert.Equal("2.5 Div (625 Ex)", PricedItem.FormatPrice(2.5, 625.0));
        Assert.Equal("15.5 Ex (0.062 Div)", PricedItem.FormatPrice(0.062, 15.5));
        Assert.Equal("0.5 Ex", PricedItem.FormatPrice(0.002, 0.5));
    }
}
