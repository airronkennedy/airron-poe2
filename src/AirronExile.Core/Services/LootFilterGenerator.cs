using System.Text;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public static class LootFilterGenerator
{
    public const string DefaultFilterFileName = "AirronExile_HighValue.filter";

    // Categories whose item names correspond directly to valid PoE2 BaseType names
    private static readonly HashSet<string> DirectBaseTypeCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Currency",
        "Fragments",
        "Runes",
        "SoulCores",
        "Essences",
        "Ritual",
        "Expedition",
        "Delirium",
        "Breach",
        "Abyss",
        "Idols"
    };

    public static FilterBuildResult Generate(
        EconomySnapshot snapshot,
        FilterStrictness strictness,
        FilterThresholds thresholds)
    {
        var sb = new StringBuilder(16_384);
        int blockCount = 0;

        var jackpotItems = new List<string>();
        var highValueItems = new List<string>();
        var valuableItems = new List<string>();
        var worthSellingItems = new List<string>();

        foreach (var item in snapshot.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            if (!DirectBaseTypeCategories.Contains(item.Category)) continue;
            // Skip level-suffixed names or quotes that would break BaseType matching
            if (item.Name.Contains('(') || item.Name.Contains('"')) continue;

            if (item.DivineValue >= thresholds.JackpotInDivines || item.ExaltedValue >= thresholds.JackpotExalted)
            {
                jackpotItems.Add(item.Name);
            }
            else if (item.ExaltedValue >= thresholds.HighValueExalted)
            {
                highValueItems.Add(item.Name);
            }
            else if (item.ExaltedValue >= thresholds.ValuableExalted)
            {
                valuableItems.Add(item.Name);
            }
            else if (item.ExaltedValue >= thresholds.WorthSellingExalted)
            {
                worthSellingItems.Add(item.Name);
            }
        }

        // Always guarantee top iconic currencies in Jackpot even on custom thresholds
        EnsureContains(jackpotItems, "Mirror of Kalandra");
        EnsureContains(jackpotItems, "Hinekora's Lock");
        EnsureContains(jackpotItems, "Divine Orb");

        // Header comment (zero emojis, clean ASCII)
        sb.AppendLine("# ============================================================================");
        sb.AppendLine("# AirronExile High-Value Loot Filter for Path of Exile 2");
        sb.AppendLine($"# League:      {snapshot.League}");
        sb.AppendLine($"# Strictness:  {strictness}");
        sb.AppendLine($"# Economy:     {snapshot.Source} (1 Divine = {snapshot.DivineToExaltedRate:0.#} Exalted)");
        sb.AppendLine($"# Thresholds:  Jackpot >= {thresholds.JackpotInDivines:0.##} Div / {thresholds.JackpotExalted:0.#} Ex | High >= {thresholds.HighValueExalted:0.#} Ex | Valuable >= {thresholds.ValuableExalted:0.#} Ex | Sellable >= {thresholds.WorthSellingExalted:0.#} Ex");
        sb.AppendLine($"# Generated:   {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine("# 100% GGG ToS-safe standard .filter file. Select in Options -> Game -> Item Filter.");
        sb.AppendLine("# ============================================================================");
        sb.AppendLine();

        // SECTION 1: QUEST & INSTANCE ITEMS (NEVER HIDE)
        sb.AppendLine("# [SECTION 1] Quest & Instance Local Items");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Quest Items\" \"Instance Local Items\"",
            "SetFontSize 38",
            "SetTextColor 74 230 58 255",
            "SetBorderColor 74 230 58 255",
            "SetBackgroundColor 15 40 15 240",
            "PlayEffect Green");

        // SECTION 2: LIVE ECONOMY HIGH-VALUE DROPS
        sb.AppendLine("# [SECTION 2] Live Economy - Tier 1: JACKPOT");
        if (jackpotItems.Count > 0)
        {
            AppendChunkedBaseTypeBlocks(sb, ref blockCount, jackpotItems,
                "SetFontSize 45",
                "SetTextColor 255 0 0 255",
                "SetBorderColor 255 0 0 255",
                "SetBackgroundColor 255 255 255 255",
                "PlayAlertSound 6 300",
                "PlayEffect Red",
                "MinimapIcon 0 Red Star");
        }

        sb.AppendLine("# [SECTION 3] Live Economy - Tier 2: HIGH VALUE");
        if (highValueItems.Count > 0)
        {
            AppendChunkedBaseTypeBlocks(sb, ref blockCount, highValueItems,
                "SetFontSize 42",
                "SetTextColor 255 215 80 255",
                "SetBorderColor 255 180 0 255",
                "SetBackgroundColor 55 32 0 250",
                "PlayAlertSound 1 300",
                "PlayEffect Orange",
                "MinimapIcon 0 Orange Diamond");
        }

        sb.AppendLine("# [SECTION 4] Live Economy - Tier 3: VALUABLE");
        if (valuableItems.Count > 0)
        {
            AppendChunkedBaseTypeBlocks(sb, ref blockCount, valuableItems,
                "SetFontSize 38",
                "SetTextColor 0 240 255 255",
                "SetBorderColor 0 210 230 255",
                "SetBackgroundColor 8 42 52 245",
                "PlayAlertSound 2 240",
                "PlayEffect Cyan",
                "MinimapIcon 1 Cyan Circle");
        }

        sb.AppendLine("# [SECTION 5] Live Economy - Tier 4: WORTH SELLING");
        if (worthSellingItems.Count > 0)
        {
            AppendChunkedBaseTypeBlocks(sb, ref blockCount, worthSellingItems,
                "SetFontSize 35",
                "SetTextColor 225 180 255 255",
                "SetBorderColor 185 110 255 255",
                "SetBackgroundColor 40 16 62 240",
                "PlayAlertSound 3 180",
                "PlayEffect Purple Temp",
                "MinimapIcon 2 Purple Square");
        }

        // SECTION 6: PINNACLE KEYS, VAULT KEYS, OMENS, EXPEDITION LOGBOOKS
        sb.AppendLine("# [SECTION 6] Pinnacle Keys, Vault Keys, Omens & Logbooks");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Pinnacle Keys\" \"Vault Keys\"",
            "SetFontSize 44",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 255 60 60 255",
            "SetBackgroundColor 150 15 15 255",
            "PlayAlertSound 6 300",
            "PlayEffect Red",
            "MinimapIcon 0 Red Star");

        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Omen\" \"Expedition Logbook\"",
            "SetFontSize 40",
            "SetTextColor 255 215 80 255",
            "SetBorderColor 255 170 0 255",
            "SetBackgroundColor 50 28 0 245",
            "PlayAlertSound 1 260",
            "PlayEffect Orange",
            "MinimapIcon 1 Orange Diamond");

        // SECTION 7: UNIQUES (ALWAYS HIGHLIGHT SO YOU NEVER MISS A CHASE UNIQUE)
        sb.AppendLine("# [SECTION 7] Unique Items");
        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Unique",
            "Class == \"Amulets\" \"Belts\" \"Rings\" \"Jewels\" \"Charms\"",
            "SetFontSize 44",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 255 128 0 255",
            "SetBackgroundColor 175 70 0 255",
            "PlayAlertSound 6 300",
            "PlayEffect Orange",
            "MinimapIcon 0 Orange Star");

        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Unique",
            "SetFontSize 40",
            "SetTextColor 255 180 100 255",
            "SetBorderColor 210 110 25 255",
            "SetBackgroundColor 60 25 5 245",
            "PlayAlertSound 3 240",
            "PlayEffect Brown",
            "MinimapIcon 1 Brown Star");

        // SECTION 8: WAYSTONES
        sb.AppendLine("# [SECTION 8] Waystones");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Waystones\"",
            "WaystoneTier >= 15",
            "SetFontSize 42",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 255 70 70 255",
            "SetBackgroundColor 130 20 20 250",
            "PlayAlertSound 1 280",
            "PlayEffect Red",
            "MinimapIcon 0 Red Square");

        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Waystones\"",
            "WaystoneTier >= 11",
            "SetFontSize 38",
            "SetTextColor 255 225 120 255",
            "SetBorderColor 235 180 40 255",
            "SetBackgroundColor 55 40 10 240",
            "PlayAlertSound 2 200",
            "PlayEffect Yellow",
            "MinimapIcon 1 Yellow Square");

        string lowWaystoneAction = strictness >= FilterStrictness.UberStrict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, lowWaystoneAction,
            "Class == \"Waystones\"",
            "SetFontSize 32",
            "SetTextColor 220 220 220 240",
            "SetBorderColor 160 160 160 220",
            "SetBackgroundColor 25 25 30 225");

        // SECTION 9: UNCUT GEMS & HIGH-LEVEL SKILL/SUPPORT GEMS
        sb.AppendLine("# [SECTION 9] Skill Gems & Support Gems");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Skill Gems\" \"Support Gems\"",
            "ItemLevel >= 19",
            "SetFontSize 42",
            "SetTextColor 0 255 230 255",
            "SetBorderColor 0 230 210 255",
            "SetBackgroundColor 10 55 55 250",
            "PlayAlertSound 2 260",
            "PlayEffect Cyan",
            "MinimapIcon 0 Cyan Triangle");

        string midGemAction = strictness >= FilterStrictness.UberStrict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, midGemAction,
            "Class == \"Skill Gems\" \"Support Gems\"",
            "SetFontSize 34",
            "SetTextColor 80 220 210 255",
            "SetBorderColor 40 160 155 230",
            "SetBackgroundColor 15 35 38 230");

        // SECTION 10: JEWELS, AUGMENTS (RUNES / SOUL CORES), CHARMS
        sb.AppendLine("# [SECTION 10] Jewels, Augments & Charms");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Jewels\"",
            "SetFontSize 38",
            "SetTextColor 130 245 255 255",
            "SetBorderColor 60 210 235 255",
            "SetBackgroundColor 15 45 55 245",
            "PlayAlertSound 2 200",
            "PlayEffect Cyan Temp",
            "MinimapIcon 1 Cyan Hexagon");

        string augmentAction = strictness >= FilterStrictness.UberStrict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, augmentAction,
            "Class == \"Augment\"",
            "SetFontSize 34",
            "SetTextColor 180 230 255 255",
            "SetBorderColor 90 175 230 240",
            "SetBackgroundColor 18 35 50 235");

        string charmAction = strictness >= FilterStrictness.Strict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, charmAction,
            "Class == \"Charms\"",
            "SetFontSize 30",
            "SetTextColor 200 225 200 235",
            "SetBorderColor 110 160 110 210",
            "SetBackgroundColor 20 35 20 220");

        // SECTION 11: REMAINING STACKABLE CURRENCY
        sb.AppendLine("# [SECTION 11] Remaining Stackable Currency");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Stackable Currency\"",
            "BaseType == \"Exalted Orb\" \"Chaos Orb\" \"Vaal Orb\" \"Orb of Alchemy\" \"Regal Orb\" \"Gemcutter's Prism\" \"Glassblower's Bauble\" \"Artificer's Orb\" \"Lesser Jeweller's Orb\" \"Greater Jeweller's Orb\" \"Perfect Jeweller's Orb\"",
            "SetFontSize 36",
            "SetTextColor 255 220 140 255",
            "SetBorderColor 220 175 80 255",
            "SetBackgroundColor 42 32 14 240",
            "PlayAlertSound 3 160",
            "MinimapIcon 2 Yellow Circle");

        string lowCurrAction = strictness >= FilterStrictness.Strict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, lowCurrAction,
            "Class == \"Stackable Currency\"",
            "SetFontSize 30",
            "SetTextColor 210 190 150 230",
            "SetBorderColor 140 120 85 200",
            "SetBackgroundColor 28 24 18 220");

        // SECTION 12: GOLD COINS
        sb.AppendLine("# [SECTION 12] Gold");
        int minGold = strictness switch
        {
            FilterStrictness.Regular => 100,
            FilterStrictness.SemiStrict => 300,
            FilterStrictness.Strict => 750,
            _ => 1500
        };
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Coin\"",
            $"StackSize >= {minGold}",
            "SetFontSize 32",
            "SetTextColor 245 215 110 255",
            "SetBorderColor 180 145 45 210",
            "SetBackgroundColor 35 28 10 215");

        AppendBlock(sb, ref blockCount, "Hide",
            "Class == \"Coin\"",
            "SetFontSize 24");

        // SECTION 13: HIGH-VALUE RARE ACCESSORIES & ENDGAME RARES
        sb.AppendLine("# [SECTION 13] Rare Jewelry & Gear");
        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Rare",
            "Class == \"Amulets\" \"Rings\" \"Belts\"",
            "SetFontSize 38",
            "SetTextColor 255 245 110 255",
            "SetBorderColor 245 210 60 255",
            "SetBackgroundColor 45 38 10 245",
            "PlayEffect Yellow Temp",
            "MinimapIcon 2 Yellow Diamond");

        int rareMinIlvl = strictness switch
        {
            FilterStrictness.Regular => 1,
            FilterStrictness.SemiStrict => 65,
            FilterStrictness.Strict => 75,
            _ => 81
        };

        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Rare",
            $"ItemLevel >= {rareMinIlvl}",
            "Class == \"Boots\" \"Gloves\" \"Helmets\" \"Body Armours\" \"Bows\" \"Crossbows\" \"Quarterstaves\" \"Spears\" \"Staves\" \"Wands\" \"Sceptres\" \"Foci\" \"Quivers\" \"Daggers\" \"One Hand Maces\" \"Two Hand Maces\" \"One Hand Swords\" \"Two Hand Swords\" \"Bucklers\" \"Crest Shields\" \"Targes\" \"Tower Shields\" \"Talismans\"",
            "SetFontSize 34",
            "SetTextColor 255 240 130 255",
            "SetBorderColor 190 165 55 235",
            "SetBackgroundColor 32 28 12 230");

        // SECTION 14: SOCKETS / QUALITY SALVAGE GEAR (REGULAR & SEMI-STRICT)
        if (strictness <= FilterStrictness.SemiStrict)
        {
            sb.AppendLine("# [SECTION 14] Salvageable Socketed / Quality Gear");
            AppendBlock(sb, ref blockCount, "Show",
                "Sockets >= 2",
                "SetFontSize 30",
                "SetTextColor 200 220 255 240",
                "SetBorderColor 120 165 230 220",
                "SetBackgroundColor 18 26 42 225");

            AppendBlock(sb, ref blockCount, "Show",
                "Quality >= 10",
                "Class == \"Body Armours\" \"Boots\" \"Gloves\" \"Helmets\" \"Bows\" \"Crossbows\" \"Quarterstaves\" \"Spears\" \"Staves\" \"Wands\" \"Sceptres\" \"Foci\" \"One Hand Maces\" \"Two Hand Maces\"",
                "SetFontSize 30",
                "SetTextColor 200 220 255 240",
                "SetBorderColor 120 165 230 220",
                "SetBackgroundColor 18 26 42 225");
        }

        // SECTION 15: CATCH-ALL FOR LOW-VALUE CLUTTER
        sb.AppendLine("# [SECTION 15] Low-Value Clutter Catch-All");
        string clutterAction = strictness == FilterStrictness.Regular ? "Show" : "Hide";
        AppendBlock(sb, ref blockCount, clutterAction,
            "Rarity <= Rare",
            "SetFontSize 24",
            "SetTextColor 170 170 170 190",
            "SetBackgroundColor 15 15 18 180");

        return new FilterBuildResult
        {
            FilterContent = sb.ToString(),
            JackpotCount = jackpotItems.Count,
            HighValueCount = highValueItems.Count,
            ValuableCount = valuableItems.Count,
            WorthSellingCount = worthSellingItems.Count,
            TotalRuleBlocks = blockCount,
            League = snapshot.League,
            Strictness = strictness
        };
    }

    private static void EnsureContains(List<string> list, string name)
    {
        if (!list.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(name);
        }
    }

    private static void AppendChunkedBaseTypeBlocks(
        StringBuilder sb,
        ref int blockCount,
        List<string> names,
        params string[] styleLines)
    {
        const int chunkSize = 25;
        var distinct = names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

        for (int i = 0; i < distinct.Count; i += chunkSize)
        {
            var chunk = distinct.Skip(i).Take(chunkSize);
            string baseTypes = string.Join(" ", chunk.Select(n => $"\"{n}\""));
            var lines = new List<string>(styleLines.Length + 1)
            {
                $"BaseType == {baseTypes}"
            };
            lines.AddRange(styleLines);
            AppendBlock(sb, ref blockCount, "Show", lines.ToArray());
        }
    }

    private static void AppendBlock(StringBuilder sb, ref int blockCount, string action, params string[] lines)
    {
        blockCount++;
        sb.AppendLine(action);
        foreach (string line in lines)
        {
            sb.Append("    ");
            sb.AppendLine(line);
        }
        sb.AppendLine();
    }
}
