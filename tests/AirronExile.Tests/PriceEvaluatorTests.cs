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
        var thresholds = new FilterThresholds { JackpotInDivines = 1.0, JackpotExalted = 300.0 };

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
        Assert.Equal("T2: 1-5 DIV", result.TierLabel);
        Assert.Equal(1.0, result.EstimatedDivine);
        Assert.Equal(3.0, result.StackTotalDivine);
        Assert.Contains("Stack x3", result.PriceSubline);
        Assert.StartsWith("~b/o ", result.FastSellBuyoutNote);
        Assert.StartsWith("https://www.pathofexile.com/trade2/search/poe2/", result.TradeSearchUrl);
    }

    [Fact]
    public void PricesNormalChancingBaseAndIlvl82CraftingBaseAndLvl20UncutGem()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds();

        var chancing = new ParsedPoe2Item
        {
            ItemClass = "Amulets",
            Rarity = ItemRarity.Normal,
            Name = "Stellar Amulet",
            BaseType = "Stellar Amulet",
            ItemLevel = 75
        };
        var chanceRes = PriceEvaluator.Evaluate(chancing, snapshot, thresholds);
        Assert.Equal("CHANCING BASE", chanceRes.TierLabel);
        Assert.Contains("Astramentis", chanceRes.PriceSubline);

        var craftBase = new ParsedPoe2Item
        {
            ItemClass = "Wands",
            Rarity = ItemRarity.Normal,
            Name = "Siphoning Wand",
            BaseType = "Siphoning Wand",
            ItemLevel = 82
        };
        var craftRes = PriceEvaluator.Evaluate(craftBase, snapshot, thresholds);
        Assert.Equal("CRAFTING BASE", craftRes.TierLabel);

        var lvl20Gem = new ParsedPoe2Item
        {
            ItemClass = "Skill Gems",
            Rarity = ItemRarity.Gem,
            Name = "Uncut Spirit Gem",
            BaseType = "Uncut Spirit Gem",
            ItemLevel = 20
        };
        var gemRes = PriceEvaluator.Evaluate(lvl20Gem, snapshot, thresholds);
        Assert.Equal(SellTier.Jackpot, gemRes.Tier);
        Assert.Equal("~b/o 1 divine", gemRes.FastSellBuyoutNote);
    }

    [Fact]
    public void PricesUnidentifiedUniqueBySharedBaseMaxValue()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds();

        var unidUnique = new ParsedPoe2Item
        {
            ItemClass = "Belts",
            Rarity = ItemRarity.Unique,
            Name = "Utility Belt",
            BaseType = "Utility Belt",
            IsUnidentified = true
        };

        var res = PriceEvaluator.Evaluate(unidUnique, snapshot, thresholds);
        Assert.Equal(SellTier.Jackpot, res.Tier);
        Assert.Contains("Mageblood", res.PriceSubline);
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
    public void PricesIdentifiedUniqueMapFromLiveUniqueFeed()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        snapshot.Items.Add(new PricedItem
        {
            Name = "The Grand Project",
            BaseType = "Precursor Tablet",
            Category = "Unique (Map)",
            DivineValue = 5.87,
            ExaltedValue = 1900.0
        });

        var item = new ParsedPoe2Item
        {
            ItemClass = "Tablet",
            Rarity = ItemRarity.Unique,
            Name = "The Grand Project",
            BaseType = "Precursor Tablet"
        };

        var result = PriceEvaluator.Evaluate(item, snapshot, new FilterThresholds());
        Assert.Equal(SellTier.Jackpot, result.Tier);
        Assert.Equal(5.87, result.EstimatedDivine);
        Assert.StartsWith("~b/o ", result.FastSellBuyoutNote);
    }
}
}
