using System.Text.RegularExpressions;
using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class LootFilterGeneratorTests
{
    private static readonly HashSet<string> AllowedEffects = new(StringComparer.Ordinal)
    {
        "Red", "Green", "Blue", "Brown", "White", "Yellow", "Cyan", "Grey", "Orange", "Pink", "Purple"
    };

    private static readonly HashSet<string> AllowedShapes = new(StringComparer.Ordinal)
    {
        "Circle", "Diamond", "Hexagon", "Square", "Star", "Triangle", "Cross", "Moon", "Raindrop", "Kite", "Pentagon", "UpsideDownHouse"
    };

    [Theory]
    [InlineData(FilterStrictness.Regular)]
    [InlineData(FilterStrictness.SemiStrict)]
    [InlineData(FilterStrictness.Strict)]
    [InlineData(FilterStrictness.UberStrict)]
    public void GeneratesValid7TierPoe2FilterWithZeroEmojis(FilterStrictness strictness)
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds();

        var result = LootFilterGenerator.Generate(snapshot, strictness, thresholds);

        Assert.NotEmpty(result.FilterContent);
        Assert.True(result.Tier1Count >= 2);
        Assert.True(result.Tier2Count >= 1);
        Assert.True(result.UniqueBasesTieredCount >= 8);
        Assert.True(result.ChancingBasesCount >= 9);
        Assert.True(result.TotalRuleBlocks >= 22);

        // Verify key 7-tier & PoE2-specific sections exist
        Assert.Contains("Mirror of Kalandra", result.FilterContent);
        Assert.Contains("Divine Orb", result.FilterContent);
        Assert.Contains("UnidentifiedItemTier >= 4", result.FilterContent);
        Assert.Contains("UnidentifiedItemTier >= 3", result.FilterContent);
        Assert.Contains("BaseType \"Uncut Skill Gem\" \"Uncut Spirit Gem\"", result.FilterContent);
        Assert.Contains("ItemLevel >= 20", result.FilterContent);
        Assert.Contains("ItemLevel >= 82", result.FilterContent);
        Assert.Contains("Stellar Amulet", result.FilterContent);
        Assert.Contains("Class == \"Waystones\"", result.FilterContent);
        Assert.Contains("Class == \"Pinnacle Keys\" \"Vault Keys\"", result.FilterContent);

        // Verify zero emojis
        Assert.False(result.FilterContent.Any(char.IsSurrogate));

        foreach (string rawLine in result.FilterContent.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("PlayEffect ", StringComparison.Ordinal))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Assert.True(parts.Length is 2 or 3);
                Assert.Contains(parts[1], AllowedEffects);
                if (parts.Length == 3) Assert.Equal("Temp", parts[2]);
            }
            else if (line.StartsWith("MinimapIcon ", StringComparison.Ordinal))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(4, parts.Length);
                Assert.Contains(parts[1], new[] { "0", "1", "2" });
                Assert.Contains(parts[2], AllowedEffects);
                Assert.Contains(parts[3], AllowedShapes);
            }
            else if (line.StartsWith("PlayAlertSound ", StringComparison.Ordinal))
            {
                var m = Regex.Match(line, @"^PlayAlertSound\s+([1-6])\s+(\d+)$");
                Assert.True(m.Success, $"Invalid PlayAlertSound line: {line}");
            }
        }
    }

    [Fact]
    public void SharedUniqueBaseUsesHighestValueChaseTier()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        // Add a cheap 1-Ex unique sharing "Utility Belt" with Mageblood (450 Div)
        snapshot.Items.Add(new PricedItem
        {
            Name = "Cheap Utility Belt",
            BaseType = "Utility Belt",
            Category = "Unique (Accessory)",
            DivineValue = 0.003,
            ExaltedValue = 1.0
        });

        var result = LootFilterGenerator.Generate(snapshot, FilterStrictness.SemiStrict, new FilterThresholds());

        // Utility Belt must appear under TIER 1 (5+ DIV), not demoted to TIER 6
        int t1Idx = result.FilterContent.IndexOf("# [SECTION 2] TIER 1: 5+ DIV", StringComparison.Ordinal);
        int t2Idx = result.FilterContent.IndexOf("# [SECTION 3] TIER 2: 1-5 DIV", StringComparison.Ordinal);
        string t1Section = result.FilterContent[t1Idx..t2Idx];
        Assert.Contains("Utility Belt", t1Section);
    }

    [Fact]
    public void UniqueMapBasesAreTieredByLivePrice()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        snapshot.Items.Add(new PricedItem
        {
            Name = "The Grand Project",
            BaseType = "Precursor Tablet",
            Category = "Unique (Map)",
            DivineValue = 5.8,
            ExaltedValue = 1899.0
        });
        snapshot.Items.Add(new PricedItem
        {
            Name = "Clear Skies",
            BaseType = "Delirium Precursor Tablet",
            Category = "Unique (Map)",
            DivineValue = 0.03,
            ExaltedValue = 10.0
        });
        snapshot.Items.Add(new PricedItem
        {
            Name = "Clear Skies",
            BaseType = "Delirium Tablet",
            Category = "Unique (Map)",
            DivineValue = 0.03,
            ExaltedValue = 10.0
        });

        var result = LootFilterGenerator.Generate(snapshot, FilterStrictness.SemiStrict, new FilterThresholds());

        int t1Idx = result.FilterContent.IndexOf("# [SECTION 2] TIER 1: 5+ DIV", StringComparison.Ordinal);
        int t2Idx = result.FilterContent.IndexOf("# [SECTION 3] TIER 2: 1-5 DIV", StringComparison.Ordinal);
        // poe2scout's "Precursor Tablet" labels are written as the real in-game tablet base names
        Assert.Contains("Irradiated Tablet", result.FilterContent[t1Idx..t2Idx]);
        Assert.Contains("Rarity Unique", result.FilterContent[t1Idx..t2Idx]);
        Assert.DoesNotContain("Precursor Tablet", result.FilterContent);
        Assert.Contains("Delirium Tablet", result.FilterContent);
    }
}
