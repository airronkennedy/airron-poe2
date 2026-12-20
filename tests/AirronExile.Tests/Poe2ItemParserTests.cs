using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class Poe2ItemParserTests
{
    [Fact]
    public void ParsesCurrencyWithStackSize()
    {
        const string text = """
            Item Class: Stackable Currency
            Rarity: Currency
            Divine Orb
            --------
            Stack Size: 4/20
            --------
            Randomises the values of the random modifiers on an item
            """;

        bool ok = Poe2ItemParser.TryParse(text, out var item);

        Assert.True(ok);
        Assert.Equal("Stackable Currency", item.ItemClass);
        Assert.Equal(ItemRarity.Currency, item.Rarity);
        Assert.Equal("Divine Orb", item.Name);
        Assert.Equal(4, item.StackSize);
    }

    [Fact]
    public void ParsesUniqueItemWithCorruptedFlag()
    {
        const string text = """
            Item Class: Amulets
            Rarity: Unique
            Astramentis
            Stellar Amulet
            --------
            Item Level: 81
            --------
            +100 to all Attributes
            --------
            Corrupted
            """;

        bool ok = Poe2ItemParser.TryParse(text, out var item);

        Assert.True(ok);
        Assert.Equal(ItemRarity.Unique, item.Rarity);
        Assert.Equal("Astramentis", item.Name);
        Assert.Equal("Stellar Amulet", item.BaseType);
        Assert.Equal(81, item.ItemLevel);
        Assert.True(item.IsCorrupted);
        Assert.Contains("+100 to all Attributes", item.ModLines);
    }

    [Fact]
    public void ParsesRareWeaponAndComputesDps()
    {
        const string text = """
            Item Class: Quarterstaves
            Rarity: Rare
            Storm Pillar
            Gothic Quarterstaff
            --------
            Physical Damage: 200-400
            Elemental Damage: 50-150
            Attacks per Second: 1.50
            --------
            Item Level: 82
            --------
            +4 to Level of all Melee Skills
            20% increased Attack Speed
            """;

        bool ok = Poe2ItemParser.TryParse(text, out var item);

        Assert.True(ok);
        Assert.Equal(ItemRarity.Rare, item.Rarity);
        Assert.Equal("Storm Pillar", item.Name);
        Assert.Equal("Gothic Quarterstaff", item.BaseType);
        Assert.Equal(450.0, item.PhysicalDps);
        Assert.Equal(150.0, item.ElementalDps);
        Assert.Equal(600.0, item.TotalDps);
    }

    [Fact]
    public void ParsesWaystoneTier()
    {
        const string text = """
            Item Class: Waystones
            Rarity: Rare
            Blighted Path
            Waystone (Tier 15)
            --------
            Waystone Tier: 15
            --------
            Item Level: 80
            """;

        bool ok = Poe2ItemParser.TryParse(text, out var item);

        Assert.True(ok);
        Assert.Equal(15, item.WaystoneTier);
    }

    [Fact]
    public void RejectsNonPoe2ClipboardText()
    {
        Assert.False(Poe2ItemParser.TryParse("Hello world, just normal text.", out _));
        Assert.False(Poe2ItemParser.TryParse("", out _));
    }
}
