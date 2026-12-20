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
    public void GeneratesValidPoe2FilterWithZeroEmojis(FilterStrictness strictness)
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var thresholds = new FilterThresholds();

        var result = LootFilterGenerator.Generate(snapshot, strictness, thresholds);

        Assert.NotEmpty(result.FilterContent);
        Assert.True(result.JackpotCount >= 3);
        Assert.True(result.TotalRuleBlocks >= 15);
        Assert.Contains("Divine Orb", result.FilterContent);
        Assert.Contains("Mirror of Kalandra", result.FilterContent);
        Assert.Contains("Class == "Waystones"", result.FilterContent);
        Assert.Contains("Class == "Pinnacle Keys" "Vault Keys"", result.FilterContent);

        // Verify zero surrogate-pair emojis
        Assert.False(result.FilterContent.Any(char.IsSurrogate));

        // Validate every PlayEffect, MinimapIcon, and PlayAlertSound line
        foreach (string rawLine in result.FilterContent.Split('
'))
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
                var m = Regex.Match(line, @"^PlayAlertSounds+([1-6])s+(d+)$");
                Assert.True(m.Success, $"Invalid PlayAlertSound line: {line}");
            }
        }
    }
}
