using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class Poe2FilterSyntaxValidatorTests
{
    private static HashSet<string> KnownBaseTypes() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "poe2-known-basetypes.txt"))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    private static EconomySnapshot SnapshotWithStalePoe2ScoutNames()
    {
        var snapshot = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        // Names exactly as poe2scout / poe.ninja reported them on 2026-12-23 (pre-1.0 or non-base labels)
        (string Name, string Base, double Div, double Ex)[] stale =
        [
            ("Alpha's Howl", "Armoured Cap", 0.15, 46),
            ("Hyrri's Ire", "Armoured Vest", 0.04, 11),
            ("Vis Mortis", "Plated Raiment", 0.003, 1),
            ("Thunderstep", "Steeltoe Boots", 0.04, 12),
            ("The Prisoner's Manacles", "Verisium Cuffs", 0.003, 1),
            ("Collapsing Horizon", "Wyrm Quarterstaff", 0.07, 23),
            ("The Grand Project", "Precursor Tablet", 8.0, 2450),
            ("Unforeseen Consequences", "Abyss Precursor Tablet", 0.5, 153),
            ("Freedom of Faith", "Ritual Precursor Tablet", 0.1, 35),
            ("Clear Skies", "Delirium Precursor Tablet", 0.03, 11),
            ("Season of the Hunt", "Overseer Precursor Tablet", 0.03, 9),
            ("Wraeclast Besieged", "Breach Precursor Tablet", 0.006, 2),
            ("Tablet Alias", "Tablet", 6.0, 1800),
        ];
        foreach (var (name, b, div, ex) in stale)
        {
            snapshot.Items.Add(new PricedItem
            {
                Name = name,
                BaseType = b,
                Category = "Unique (Test)",
                DivineValue = div,
                ExaltedValue = ex,
                IsChanceable = true
            });
        }

        foreach (var omen in new[] { "Omen of Chaotic Effectiveness", "Omen of Chaotic Monsters", "Omen of Chaotic Quantity", "Omen of Chaotic Rarity" })
        {
            snapshot.Items.Add(new PricedItem
            {
                Name = omen,
                BaseType = omen,
                Category = "Ritual",
                DivineValue = 10,
                ExaltedValue = 3000
            });
        }
        return snapshot;
    }

    [Theory]
    [InlineData(FilterStrictness.Regular)]
    [InlineData(FilterStrictness.SemiStrict)]
    [InlineData(FilterStrictness.Strict)]
    [InlineData(FilterStrictness.UberStrict)]
    public void GeneratedFilterPassesPoe2SyntaxValidationForEveryStrictness(FilterStrictness strictness)
    {
        var known = KnownBaseTypes();
        foreach (var snapshot in new[] { PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast"), SnapshotWithStalePoe2ScoutNames() })
        {
            var result = LootFilterGenerator.Generate(snapshot, strictness, new FilterThresholds());
            var errors = Poe2FilterSyntaxValidator.Validate(result.FilterContent, known);
            Assert.True(errors.Count == 0, string.Join("\n", errors));

            // Stale / non-base names must never be written
            foreach (var bad in new[] { "\"Precursor Tablet\"", "Abyss Precursor Tablet", "\"Tablet\"", "Armoured Cap", "Armoured Vest", "Plated Raiment", "Steeltoe Boots", "Verisium Cuffs", "Wyrm Quarterstaff", "Omen of Chaotic" })
            {
                Assert.DoesNotContain(bad, result.FilterContent);
            }
            Assert.Contains("v1.3.2", result.FilterContent);
        }
    }

    [Fact]
    public void RenamedAndTabletBasesAreWrittenWithCurrentNames()
    {
        var result = LootFilterGenerator.Generate(SnapshotWithStalePoe2ScoutNames(), FilterStrictness.SemiStrict, new FilterThresholds());
        foreach (var good in new[] { "Plumed Cap", "Adorned Coat", "Scholar's Raiment", "Studded Boots", "Kalguuran Cuffs", "Aeonic Quarterstaff", "Irradiated Tablet", "Abyss Tablet", "Ritual Tablet", "Delirium Tablet", "Overseer Tablet", "Breach Tablet" })
        {
            Assert.Contains($"\"{good}\"", result.FilterContent);
        }
    }

    [Fact]
    public void ValidatorFlagsUnknownExactBaseTypeAndBadValues()
    {
        string bad = "Show\n    BaseType == \"Precursor Tablet\"\n    SetFontSize 60\n    MinimapIcon 3 Red Star\n    Class == \"Shields\"\n";
        var errors = Poe2FilterSyntaxValidator.Validate(bad, KnownBaseTypes());
        Assert.Contains(errors, e => e.Contains("Precursor Tablet"));
        Assert.Contains(errors, e => e.Contains("SetFontSize"));
        Assert.Contains(errors, e => e.Contains("MinimapIcon"));
        Assert.Contains(errors, e => e.Contains("Shields"));
    }

    [Fact]
    public void LiveFilterFromEnvironmentPassesValidationIfPresent()
    {
        string? path = Environment.GetEnvironmentVariable("AIRRON_LIVE_FILTER");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var errors = Poe2FilterSyntaxValidator.Validate(File.ReadAllText(path), KnownBaseTypes());
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }
}
