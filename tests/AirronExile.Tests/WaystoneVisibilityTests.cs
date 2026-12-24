using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class WaystoneVisibilityTests
{
    private sealed record Block(string Action, List<string> Lines);

    private static List<Block> ParseBlocks(string content)
    {
        var blocks = new List<Block>();
        Block? current = null;
        foreach (string raw in content.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line is "Show" or "Hide")
            {
                current = new Block(line, new List<string>());
                blocks.Add(current);
                continue;
            }
            current?.Lines.Add(line);
        }
        return blocks;
    }

    private static bool TargetsWaystones(Block b) =>
        b.Lines.Any(l => l.StartsWith("Class", StringComparison.Ordinal) && l.Contains("\"Waystones\"", StringComparison.Ordinal));

    private static readonly FilterStrictness[] AllStrictness =
    {
        FilterStrictness.Regular, FilterStrictness.SemiStrict, FilterStrictness.Strict, FilterStrictness.UberStrict
    };

    [Fact]
    public void NoHideBlockTargetsWaystonesOnAnyStrictness()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        foreach (var strictness in AllStrictness)
        {
            var blocks = ParseBlocks(LootFilterGenerator.Generate(snapshot, strictness, new FilterThresholds()).FilterContent);
            var hidden = blocks.Where(b => b.Action == "Hide" && TargetsWaystones(b)).ToList();
            Assert.True(hidden.Count == 0, $"{strictness}: a Hide block targets Waystones");

            // Blocks that could match a non-unique Waystone without naming the class must not hide them either.
            // The unlisted-unique catch-all (Hide on Uber Strict) only matches uniques, which the unique Waystone rule above it already shows.
            int catchAll = blocks.FindIndex(b => TargetsWaystones(b) && !b.Lines.Any(l => l.StartsWith("WaystoneTier", StringComparison.Ordinal) || l.StartsWith("Rarity", StringComparison.Ordinal)));
            Assert.True(catchAll >= 0, $"{strictness}: missing Waystone catch-all");
            for (int i = 0; i < catchAll; i++)
            {
                var b = blocks[i];
                if (b.Action != "Hide") continue;
                bool restricted = b.Lines.Any(l => l.StartsWith("Class", StringComparison.Ordinal) || l.StartsWith("BaseType", StringComparison.Ordinal) || l == "Rarity Unique");
                Assert.True(restricted, $"{strictness}: generic Hide block before the Waystone catch-all: {string.Join(" | ", b.Lines)}");
            }
        }
    }

    [Theory]
    [InlineData("WaystoneTier >= 15")]
    [InlineData("WaystoneTier >= 11")]
    [InlineData("WaystoneTier >= 6")]
    [InlineData("catchall")]
    [InlineData("unique")]
    public void EveryWaystoneRuleIsShownAndMarkedOnEveryStrictness(string kind)
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        foreach (var strictness in AllStrictness)
        {
            var blocks = ParseBlocks(LootFilterGenerator.Generate(snapshot, strictness, new FilterThresholds()).FilterContent)
                .Where(TargetsWaystones).ToList();

            Block? match = kind switch
            {
                "catchall" => blocks.FirstOrDefault(b => !b.Lines.Any(l => l.StartsWith("WaystoneTier", StringComparison.Ordinal) || l.StartsWith("Rarity", StringComparison.Ordinal))),
                "unique" => blocks.FirstOrDefault(b => b.Lines.Contains("Rarity Unique")),
                _ => blocks.FirstOrDefault(b => b.Lines.Contains(kind) && !b.Lines.Any(l => l.StartsWith("Rarity", StringComparison.Ordinal)))
            };

            Assert.True(match != null, $"{strictness}: missing Waystone rule {kind}");
            Assert.Equal("Show", match!.Action);
            foreach (string action in new[] { "SetBorderColor ", "MinimapIcon ", "PlayEffect ", "PlayAlertSound " })
            {
                Assert.True(match.Lines.Any(l => l.StartsWith(action, StringComparison.Ordinal)), $"{strictness}: Waystone rule {kind} is missing {action.Trim()}");
            }
        }
    }

    [Fact]
    public void UniqueWaystoneRuleComesBeforeUnlistedUniqueCatchAll()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        var blocks = ParseBlocks(LootFilterGenerator.Generate(snapshot, FilterStrictness.UberStrict, new FilterThresholds()).FilterContent);
        int uniqueWaystone = blocks.FindIndex(b => TargetsWaystones(b) && b.Lines.Contains("Rarity Unique"));
        int uniqueCatchAll = blocks.FindIndex(b => b.Lines.Count > 0 && b.Lines[0] == "Rarity Unique" && !b.Lines.Any(l => l.StartsWith("BaseType", StringComparison.Ordinal) || l.StartsWith("Class", StringComparison.Ordinal)));
        Assert.True(uniqueWaystone >= 0);
        Assert.True(uniqueCatchAll >= 0);
        Assert.True(uniqueWaystone < uniqueCatchAll);
    }
}
