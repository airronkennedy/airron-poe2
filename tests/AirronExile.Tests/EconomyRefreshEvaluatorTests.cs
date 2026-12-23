using System.Text.Json;
using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class EconomyRefreshEvaluatorTests
{
    private static PricedItem Item(string name, double ex, string category = "Currency", bool estimated = false) => new()
    {
        Id = name.ToLowerInvariant().Replace(' ', '-'),
        Name = name,
        Category = category,
        ExaltedValue = ex,
        DivineValue = ex / 300.0,
        IsEstimatedFallback = estimated
    };

    private static EconomySnapshot Snap(double rate, params PricedItem[] items) => new()
    {
        League = "Conquerors of Wraeclast",
        DivineToExaltedRate = rate,
        IsFallback = false,
        Items = items.ToList()
    };

    [Fact]
    public void SpikesAreIgnoredOnFirstLoadWithNoPriorSnapshot()
    {
        var current = Snap(300, Item("Divine Orb", 300), Item("Mirror of Kalandra", 400000));
        Assert.Empty(EconomyRefreshEvaluator.DetectPriceMoves(null, current));
    }

    [Fact]
    public void SpikesIgnoreFallbackSnapshotsAndLeagueChanges()
    {
        var prev = Snap(300, Item("Mirror of Kalandra", 300000));
        var cur = Snap(300, Item("Mirror of Kalandra", 100000));
        cur.IsFallback = true;
        Assert.Empty(EconomyRefreshEvaluator.DetectPriceMoves(prev, cur));

        cur = Snap(300, Item("Mirror of Kalandra", 100000));
        cur.League = "Standard";
        Assert.Empty(EconomyRefreshEvaluator.DetectPriceMoves(prev, cur));
    }

    [Fact]
    public void SmallOrNoisyMovesAreIgnored()
    {
        var prev = Snap(300,
            Item("Headhunter", 1000, "UniqueAccessory"),
            Item("Chaos Orb", 14),
            Item("Orb of Annulment", 45));
        var cur = Snap(312, // +4% divine rate
            Item("Headhunter", 1150, "UniqueAccessory"), // +15%
            Item("Chaos Orb", 20),                        // +43% but only +6 Ex
            Item("Orb of Annulment", 53));                // +18%

        var moves = EconomyRefreshEvaluator.DetectPriceMoves(prev, cur);
        Assert.DoesNotContain(moves, m => m.Name == "Headhunter");
        Assert.DoesNotContain(moves, m => m.Name == "Orb of Annulment");
        Assert.DoesNotContain(moves, m => m.IsDivineRate);
    }

    [Fact]
    public void BigPercentMoveOnCheapItemIsIgnoredWhenExaltedChangeIsSmall()
    {
        var prev = Snap(300, Item("Chaos Orb", 10));
        var cur = Snap(300, Item("Chaos Orb", 18)); // +80% but only +8 Ex
        Assert.Empty(EconomyRefreshEvaluator.DetectPriceMoves(prev, cur));
    }

    [Fact]
    public void RealItemSpikeAndDropAreDetected()
    {
        var prev = Snap(300,
            Item("Headhunter", 1000, "UniqueAccessory"),
            Item("Temporalis", 20000, "UniqueBody"),
            Item("Mirror of Kalandra", 400000));
        var cur = Snap(300,
            Item("Headhunter", 1300, "UniqueAccessory"), // +30%, +300 Ex
            Item("Temporalis", 14000, "UniqueBody"),     // -30%
            Item("Mirror of Kalandra", 410000));         // +2.5%

        var moves = EconomyRefreshEvaluator.DetectPriceMoves(prev, cur);
        Assert.Equal(2, moves.Count);
        Assert.Contains(moves, m => m.Name == "Headhunter" && m.ChangePercent > 29 && m.ChangePercent < 31);
        Assert.Contains(moves, m => m.Name == "Temporalis" && m.ChangePercent < -29);
        Assert.DoesNotContain(moves, m => m.Name == "Mirror of Kalandra");
    }

    [Fact]
    public void DivineRateShiftOf15PercentOrMoreIsDetected()
    {
        var prev = Snap(303, Item("Divine Orb", 303));
        var cur = Snap(352, Item("Divine Orb", 352)); // +16.2%

        var moves = EconomyRefreshEvaluator.DetectPriceMoves(prev, cur);
        var rate = Assert.Single(moves);
        Assert.True(rate.IsDivineRate);
        Assert.Equal("Divine Orb: 303 -> 352 Ex (+16.2%)", rate.Format());

        // Just under 15% is not reported
        var small = EconomyRefreshEvaluator.DetectPriceMoves(Snap(300, Item("Divine Orb", 300)), Snap(340, Item("Divine Orb", 340)));
        Assert.Empty(small);
    }

    [Fact]
    public void EstimatedFallbackItemsAreNotTreatedAsMoves()
    {
        var prev = Snap(300, Item("Astramentis", 100, "UniqueAmulet"));
        var cur = Snap(300, Item("Astramentis", 900, "UniqueAmulet", estimated: true));
        Assert.Empty(EconomyRefreshEvaluator.DetectPriceMoves(prev, cur));
    }

    [Fact]
    public void OutputIsCappedAndSortedByBiggestChange()
    {
        var prevItems = new List<PricedItem>();
        var curItems = new List<PricedItem>();
        for (int i = 0; i < 8; i++)
        {
            prevItems.Add(Item($"Unique {i}", 100, "Unique"));
            curItems.Add(Item($"Unique {i}", 100 + 30 + i * 10, "Unique")); // +30% .. +100%
        }
        var moves = EconomyRefreshEvaluator.DetectPriceMoves(Snap(300, prevItems.ToArray()), Snap(300, curItems.ToArray()));
        Assert.Equal(EconomyRefreshEvaluator.DefaultMaxMoves, moves.Count);
        Assert.Equal("Unique 7", moves[0].Name);
        for (int i = 1; i < moves.Count; i++)
        {
            Assert.True(Math.Abs(moves[i - 1].ChangePercent) >= Math.Abs(moves[i].ChangePercent));
        }

        Assert.Equal(3, EconomyRefreshEvaluator.DetectPriceMoves(Snap(300, prevItems.ToArray()), Snap(300, curItems.ToArray()), 3).Count);
    }

    [Fact]
    public void FilterDiffIgnoresGeneratedTimestampLineAndLineEndings()
    {
        string a = "# AirronExile v1.4.0\n# League: X\n# Generated:   2026-12-23 10:00:00 UTC\nShow\n    BaseType == \"Divine Orb\"\n";
        string b = "# AirronExile v1.4.0\r\n# League: X\r\n# Generated:   2026-12-23 12:00:00 UTC\r\nShow\r\n    BaseType == \"Divine Orb\"\r\n";
        Assert.False(EconomyRefreshEvaluator.FilterContentChanged(a, b));
        Assert.Equal(EconomyRefreshEvaluator.ComputeFilterHash(a), EconomyRefreshEvaluator.ComputeFilterHash(b));
    }

    [Fact]
    public void FilterDiffDetectsRealRuleChanges()
    {
        string a = "# Generated:   2026-12-23 10:00:00 UTC\nShow\n    BaseType == \"Divine Orb\"\n";
        string b = "# Generated:   2026-12-23 10:00:00 UTC\nHide\n    BaseType == \"Divine Orb\"\n";
        Assert.True(EconomyRefreshEvaluator.FilterContentChanged(a, b));
        Assert.NotEqual(EconomyRefreshEvaluator.ComputeFilterHash(a), EconomyRefreshEvaluator.ComputeFilterHash(b));
    }

    [Fact]
    public void RegeneratedFilterWithSamePricesIsUnchangedButTierChangeIsDetected()
    {
        var snap = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
        string first = LootFilterGenerator.Generate(snap, FilterStrictness.SemiStrict, new FilterThresholds()).FilterContent;
        string second = LootFilterGenerator.Generate(snap, FilterStrictness.SemiStrict, new FilterThresholds()).FilterContent;
        Assert.False(EconomyRefreshEvaluator.FilterContentChanged(first, second));

        string strict = LootFilterGenerator.Generate(snap, FilterStrictness.UberStrict, new FilterThresholds()).FilterContent;
        Assert.True(EconomyRefreshEvaluator.FilterContentChanged(first, strict));
    }

    [Theory]
    [InlineData(0, 120)]
    [InlineData(-5, 120)]
    [InlineData(30, 30)]
    [InlineData(60, 60)]
    [InlineData(120, 120)]
    [InlineData(180, 180)]
    [InlineData(360, 360)]
    [InlineData(45, 30)]
    [InlineData(100, 120)]
    [InlineData(1000, 360)]
    public void IntervalIsClampedToAllowedOptions(int input, int expected)
    {
        Assert.Equal(expected, EconomyRefreshEvaluator.ClampIntervalMinutes(input));
    }

    [Fact]
    public void NextRefreshUsesClampedInterval()
    {
        var last = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(last.AddMinutes(120), EconomyRefreshEvaluator.NextRefreshDue(last, 0));
        Assert.Equal(last.AddMinutes(30), EconomyRefreshEvaluator.NextRefreshDue(last, 30));
        Assert.False(EconomyRefreshEvaluator.IsRefreshDue(last, last.AddMinutes(119), 120));
        Assert.True(EconomyRefreshEvaluator.IsRefreshDue(last, last.AddMinutes(120), 120));
        Assert.Equal("2h", EconomyRefreshEvaluator.FormatIntervalLabel(120));
        Assert.Equal("30m", EconomyRefreshEvaluator.FormatIntervalLabel(30));
    }

    [Fact]
    public void OlderSettingsJsonGetsAutoRefreshDefaults()
    {
        const string oldJson = "{\"selectedLeague\":\"Standard\",\"strictness\":1,\"overlayEnabled\":true,\"minimizeToTray\":false}";
        var loaded = JsonSerializer.Deserialize(oldJson, AirronExileJsonContext.Default.AppSettings);
        Assert.NotNull(loaded);
        Assert.True(loaded!.AutoRefreshPricesEnabled);
        Assert.Equal(120, loaded.AutoRefreshIntervalMinutes);
        Assert.True(loaded.AutoRebuildFilterOnRefresh);
        Assert.True(loaded.ShowSpikeAlerts);
        Assert.False(loaded.MinimizeToTray);
    }

    [Fact]
    public void AutoRefreshSettingsRoundTrip()
    {
        var s = new AppSettings
        {
            AutoRefreshPricesEnabled = false,
            AutoRefreshIntervalMinutes = 360,
            AutoRebuildFilterOnRefresh = false,
            ShowSpikeAlerts = false
        };
        string json = JsonSerializer.Serialize(s, AirronExileJsonContext.Default.AppSettings);
        var back = JsonSerializer.Deserialize(json, AirronExileJsonContext.Default.AppSettings)!;
        Assert.False(back.AutoRefreshPricesEnabled);
        Assert.Equal(360, back.AutoRefreshIntervalMinutes);
        Assert.False(back.AutoRebuildFilterOnRefresh);
        Assert.False(back.ShowSpikeAlerts);
    }

    [Fact]
    public void AtomicWriteReplacesFileAndLeavesNoTempFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "airron-refresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "AirronExile_HighValue.filter");
            File.WriteAllText(path, "old");
            Assert.True(EconomyRefreshEvaluator.TryWriteFileAtomic(path, "new content", out string err), err);
            Assert.Equal("new content", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(dir));

            string missing = Path.Combine(dir, "nope", "x.filter");
            Assert.False(EconomyRefreshEvaluator.TryWriteFileAtomic(missing, "x", out _));
            Assert.False(File.Exists(missing));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
