using System.Text;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public static class LootFilterGenerator
{
    public const string DefaultFilterFileName = "AirronExile_HighValue.filter";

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

    private static readonly string[] CoreChancingBases =
    [
        "Stellar Amulet",
        "Heavy Belt",
        "Utility Belt",
        "Sapphire Ring",
        "Emerald Ring",
        "Pearl Ring",
        "Amethyst Ring",
        "Gold Amulet",
        "Prismatic Ring"
    ];

    private static readonly string[] PrecursorTabletBases =
    [
        "Breach Tablet",
        "Delirium Tablet",
        "Expedition Tablet",
        "Ritual Tablet",
        "Overseer Tablet",
        "Irradiated Tablet",
        "Abyss Tablet",
        "Temple Tablet"
    ];

    private static readonly string[] MetaCraftingBaseClasses =
    [
        "Amulets", "Rings", "Belts",
        "Body Armours", "Boots", "Gloves", "Helmets",
        "Bows", "Crossbows", "Quarterstaves", "Spears", "Staves",
        "Wands", "Sceptres", "Foci", "Quivers", "Talismans"
    ];

    // PoE2 refuses to load the WHOLE filter when a `BaseType ==` value does not exactly match a
    // current base type ("Unable to parse parameter for BaseType rule: No base types found exactly
    // matching ..."). poe2scout still reports pre-1.0 base names for some uniques and tablets, so
    // every base name is normalized to its current in-game name (or dropped) before it is written.
    private static readonly Dictionary<string, string> BaseTypeRenames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Renamed in PoE2 1.0 (old name -> current name)
        ["Armoured Cap"] = "Plumed Cap",
        ["Armoured Vest"] = "Adorned Coat",
        ["Plated Raiment"] = "Scholar's Raiment",
        ["Wyrm Quarterstaff"] = "Aeonic Quarterstaff",
        ["Steeltoe Boots"] = "Studded Boots",
        ["Verisium Cuffs"] = "Kalguuran Cuffs",

        // poe2scout tablet labels -> in-game tablet base names
        ["Precursor Tablet"] = "Irradiated Tablet",
        ["Abyss Precursor Tablet"] = "Abyss Tablet",
        ["Breach Precursor Tablet"] = "Breach Tablet",
        ["Delirium Precursor Tablet"] = "Delirium Tablet",
        ["Expedition Precursor Tablet"] = "Expedition Tablet",
        ["Irradiated Precursor Tablet"] = "Irradiated Tablet",
        ["Overseer Precursor Tablet"] = "Overseer Tablet",
        ["Ritual Precursor Tablet"] = "Ritual Tablet",
        ["Temple Precursor Tablet"] = "Temple Tablet"
    };

    // Names that are not real PoE2 base types (item class names, removed items).
    private static readonly HashSet<string> InvalidBaseTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Tablet", // item class, not a base type
        // The four Chaotic Ritual omens were removed in PoE2 1.0
        "Omen of Chaotic Effectiveness",
        "Omen of Chaotic Monsters",
        "Omen of Chaotic Quantity",
        "Omen of Chaotic Rarity"
    };

    /// <summary>
    /// Returns the current in-game base type name for a price-feed name, or null when the name
    /// is not a valid PoE2 base type and must not be written to a `BaseType ==` rule.
    /// </summary>
    public static string? NormalizeBaseType(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string n = name.Trim();
        if (BaseTypeRenames.TryGetValue(n, out var renamed)) n = renamed;
        if (InvalidBaseTypes.Contains(n)) return null;
        if (n.Contains('"') || n.Any(char.IsControl)) return null;
        return n;
    }

    private static List<string> NormalizeBaseTypes(IEnumerable<string> names)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            string? n = NormalizeBaseType(raw);
            if (n != null && seen.Add(n)) result.Add(n);
        }
        return result;
    }

    public static FilterBuildResult Generate(
        EconomySnapshot snapshot,
        FilterStrictness strictness,
        FilterThresholds thresholds)
    {
        var sb = new StringBuilder(32_768);
        int blockCount = 0;

        // 6 active sell tiers for live Exchange items (Currency, Omens, Runes, Soul Cores, Fragments, Essences, Catalysts, Idols)
        var t1Exchange = new List<string>(); // 5+ Div
        var t2Exchange = new List<string>(); // 1-5 Div
        var t3Exchange = new List<string>(); // 50-250+ Ex
        var t4Exchange = new List<string>(); // 20-50 Ex
        var t5Exchange = new List<string>(); // 5-20 Ex
        var t6Exchange = new List<string>(); // 1-5 Ex

        foreach (var item in snapshot.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            if (!DirectBaseTypeCategories.Contains(item.Category)) continue;
            if (item.Name.Contains('(') || item.Name.Contains('"')) continue;

            if (item.DivineValue >= thresholds.Tier1JackpotDivines)
                t1Exchange.Add(item.Name);
            else if (item.DivineValue >= thresholds.JackpotInDivines || item.ExaltedValue >= thresholds.JackpotExalted)
                t2Exchange.Add(item.Name);
            else if (item.ExaltedValue >= thresholds.Tier3BigTicketExalted)
                t3Exchange.Add(item.Name);
            else if (item.ExaltedValue >= thresholds.HighValueExalted)
                t4Exchange.Add(item.Name);
            else if (item.ExaltedValue >= thresholds.ValuableExalted)
                t5Exchange.Add(item.Name);
            else if (item.ExaltedValue >= thresholds.WorthSellingExalted)
                t6Exchange.Add(item.Name);
        }

        // Guarantee iconic currencies
        EnsureContains(t1Exchange, "Mirror of Kalandra");
        EnsureContains(t1Exchange, "Hinekora's Lock");
        EnsureContains(t2Exchange, "Divine Orb");

        // Group ALL live Uniques by BaseType using MAX price on shared bases (chase-unique safe!)
        var uniqueBaseMax = new Dictionary<string, (double MaxDiv, double MaxEx, bool AnyChanceable)>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in snapshot.Items.Where(i => i.IsUnique && !string.IsNullOrWhiteSpace(i.BaseType)))
        {
            string? normalizedBt = NormalizeBaseType(u.BaseType);
            if (normalizedBt == null) continue;
            string bt = normalizedBt;

            if (!uniqueBaseMax.TryGetValue(bt, out var cur))
            {
                uniqueBaseMax[bt] = (u.DivineValue, u.ExaltedValue, u.IsChanceable);
            }
            else
            {
                uniqueBaseMax[bt] = (
                    Math.Max(cur.MaxDiv, u.DivineValue),
                    Math.Max(cur.MaxEx, u.ExaltedValue),
                    cur.AnyChanceable || u.IsChanceable);
            }
        }

        var t1UniqueBases = new List<string>();
        var t2UniqueBases = new List<string>();
        var t3UniqueBases = new List<string>();
        var t4UniqueBases = new List<string>();
        var t5UniqueBases = new List<string>();
        var t6UniqueBases = new List<string>();
        var chancingBases = new HashSet<string>(CoreChancingBases, StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in uniqueBaseMax)
        {
            string bt = kvp.Key;
            var (maxDiv, maxEx, anyChanceable) = kvp.Value;

            if (anyChanceable && maxDiv >= 1.0)
            {
                chancingBases.Add(bt);
            }

            if (maxDiv >= thresholds.Tier1JackpotDivines)
                t1UniqueBases.Add(bt);
            else if (maxDiv >= thresholds.JackpotInDivines || maxEx >= thresholds.JackpotExalted)
                t2UniqueBases.Add(bt);
            else if (maxEx >= thresholds.Tier3BigTicketExalted)
                t3UniqueBases.Add(bt);
            else if (maxEx >= thresholds.HighValueExalted)
                t4UniqueBases.Add(bt);
            else if (maxEx >= thresholds.ValuableExalted)
                t5UniqueBases.Add(bt);
            else if (maxEx >= thresholds.WorthSellingExalted)
                t6UniqueBases.Add(bt);
        }

        // Drop/rename any base names PoE2 no longer recognizes (one bad name fails the whole filter)
        t1Exchange = NormalizeBaseTypes(t1Exchange);
        t2Exchange = NormalizeBaseTypes(t2Exchange);
        t3Exchange = NormalizeBaseTypes(t3Exchange);
        t4Exchange = NormalizeBaseTypes(t4Exchange);
        t5Exchange = NormalizeBaseTypes(t5Exchange);
        t6Exchange = NormalizeBaseTypes(t6Exchange);
        var normalizedChancing = NormalizeBaseTypes(chancingBases);
        chancingBases.Clear();
        foreach (var cb in normalizedChancing) chancingBases.Add(cb);

        // Header comment (zero emojis, clean ASCII)
        sb.AppendLine("# ============================================================================");
        sb.AppendLine("# AirronExile v1.4.1 - 7-Tier Price-Bracket Loot Filter for Path of Exile 2");
        sb.AppendLine($"# League:      {snapshot.League}");
        sb.AppendLine($"# Strictness:  {strictness}");
        sb.AppendLine($"# Economy:     {snapshot.Source} (1 Divine = {snapshot.DivineToExaltedRate:0.#} Exalted)");
        sb.AppendLine("# Price Key:   T1 White/Red = 5+ Div | T2 Red = 1-5 Div | T3 Gold = 50+ Ex");
        sb.AppendLine("#              T4 Amber = 20-50 Ex   | T5 Teal = 5-20 Ex | T6 Purple = 1-5 Ex");
        sb.AppendLine("#              T7 Slate = Salvage/Bulk (<1 Ex)");
        sb.AppendLine($"# Generated:   {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine("# 100% GGG ToS-safe standard .filter file. Select in Options -> Game -> Item Filter.");
        sb.AppendLine("# ============================================================================");
        sb.AppendLine();

        // SECTION 1: QUEST & INSTANCE ITEMS
        sb.AppendLine("# [SECTION 1] Quest & Instance Local Items");
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Quest Items\" \"Instance Local Items\"",
            "SetFontSize 38",
            "SetTextColor 74 230 58 255",
            "SetBorderColor 74 230 58 255",
            "SetBackgroundColor 15 40 15 240",
            "PlayEffect Green");

        // SECTION 2: TIER 1 - 5+ DIV / JACKPOT (WHITE BG, RED TEXT & BORDER, RED BEAM, RED STAR, SOUND 6)
        sb.AppendLine("# [SECTION 2] TIER 1: 5+ DIV / JACKPOT");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t1Exchange, null,
            "SetFontSize 45",
            "SetTextColor 255 0 0 255",
            "SetBorderColor 255 0 0 255",
            "SetBackgroundColor 255 255 255 255",
            "PlayAlertSound 6 300",
            "PlayEffect Red",
            "MinimapIcon 0 Red Star");

        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t1UniqueBases, "Rarity Unique",
            "SetFontSize 45",
            "SetTextColor 255 0 0 255",
            "SetBorderColor 255 0 0 255",
            "SetBackgroundColor 255 255 255 255",
            "PlayAlertSound 6 300",
            "PlayEffect Red",
            "MinimapIcon 0 Red Star");

        // SECTION 3: TIER 2 - 1-5 DIV (BRIGHT RED BG, WHITE TEXT & BORDER, RED BEAM, RED STAR, SOUND 6)
        sb.AppendLine("# [SECTION 3] TIER 2: 1-5 DIV (Divine Orbs, Lvl 20 Uncut Gems, 1-5 Div Drops)");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t2Exchange, null,
            "SetFontSize 44",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 255 255 255 255",
            "SetBackgroundColor 210 20 20 255",
            "PlayAlertSound 6 300",
            "PlayEffect Red",
            "MinimapIcon 0 Red Star");

        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t2UniqueBases, "Rarity Unique",
            "SetFontSize 44",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 255 255 255 255",
            "SetBackgroundColor 210 20 20 255",
            "PlayAlertSound 6 300",
            "PlayEffect Red",
            "MinimapIcon 0 Red Star");

        // Level 20 Uncut Skill / Spirit Gems -> Tier 2 (1-5 Div)
        AppendBlock(sb, ref blockCount, "Show",
            "BaseType \"Uncut Skill Gem\" \"Uncut Spirit Gem\"",
            "ItemLevel >= 20",
            "SetFontSize 44",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 255 255 255 255",
            "SetBackgroundColor 210 20 20 255",
            "PlayAlertSound 6 300",
            "PlayEffect Red",
            "MinimapIcon 0 Red Star");

        // SECTION 4: TIER 3 - 50-250 EX (BRIGHT GOLD BG, BLACK TEXT, WHITE BORDER, ORANGE BEAM, ORANGE DIAMOND, SOUND 1)
        sb.AppendLine("# [SECTION 4] TIER 3: 50-250 EX (Big-Ticket Drops & Pinnacle Keys)");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t3Exchange, null,
            "SetFontSize 42",
            "SetTextColor 15 15 15 255",
            "SetBorderColor 255 255 255 255",
            "SetBackgroundColor 245 190 25 255",
            "PlayAlertSound 1 300",
            "PlayEffect Orange",
            "MinimapIcon 0 Orange Diamond");

        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t3UniqueBases, "Rarity Unique",
            "SetFontSize 42",
            "SetTextColor 15 15 15 255",
            "SetBorderColor 255 255 255 255",
            "SetBackgroundColor 245 190 25 255",
            "PlayAlertSound 1 300",
            "PlayEffect Orange",
            "MinimapIcon 0 Orange Diamond");

        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Pinnacle Keys\" \"Vault Keys\"",
            "SetFontSize 42",
            "SetTextColor 15 15 15 255",
            "SetBorderColor 255 255 255 255",
            "SetBackgroundColor 245 190 25 255",
            "PlayAlertSound 1 300",
            "PlayEffect Orange",
            "MinimapIcon 0 Orange Diamond");

        // SECTION 5: TIER 4 - 20-50 EX (DARK AMBER BG, BRIGHT GOLD TEXT & BORDER, ORANGE BEAM, SOUND 1)
        sb.AppendLine("# [SECTION 5] TIER 4: 20-50 EX (Mid-High Drops, Lvl 19 Uncut Gems, Omens & Logbooks)");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t4Exchange, null,
            "SetFontSize 40",
            "SetTextColor 255 215 80 255",
            "SetBorderColor 255 180 0 255",
            "SetBackgroundColor 58 34 0 250",
            "PlayAlertSound 1 260",
            "PlayEffect Orange",
            "MinimapIcon 1 Orange Diamond");

        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t4UniqueBases, "Rarity Unique",
            "SetFontSize 40",
            "SetTextColor 255 215 80 255",
            "SetBorderColor 255 180 0 255",
            "SetBackgroundColor 58 34 0 250",
            "PlayAlertSound 1 260",
            "PlayEffect Orange",
            "MinimapIcon 1 Orange Diamond");

        AppendBlock(sb, ref blockCount, "Show",
            "BaseType \"Uncut Skill Gem\" \"Uncut Spirit Gem\"",
            "ItemLevel == 19",
            "SetFontSize 40",
            "SetTextColor 255 215 80 255",
            "SetBorderColor 255 180 0 255",
            "SetBackgroundColor 58 34 0 250",
            "PlayAlertSound 1 260",
            "PlayEffect Orange",
            "MinimapIcon 1 Orange Diamond");

        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Omen\" \"Expedition Logbook\"",
            "SetFontSize 40",
            "SetTextColor 255 215 80 255",
            "SetBorderColor 255 180 0 255",
            "SetBackgroundColor 58 34 0 250",
            "PlayAlertSound 1 260",
            "PlayEffect Orange",
            "MinimapIcon 1 Orange Diamond");

        // SECTION 6: TIER 5 - 5-20 EX (DEEP TEAL BG, BRIGHT CYAN TEXT & BORDER, CYAN BEAM, CYAN CIRCLE, SOUND 2)
        sb.AppendLine("# [SECTION 6] TIER 5: 5-20 EX (Consistent Profit, Tier 4-5 Rares, T15+ Waystones, Chancing & iLvl 82+ Bases)");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t5Exchange, null,
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 0 215 235 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t5UniqueBases, "Rarity Unique",
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 0 215 235 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        // Precursor Tablets -> Tier 5
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, PrecursorTabletBases.ToList(), null,
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 0 215 235 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        // Waystones Tier 15+ -> Tier 5
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Waystones\"",
            "WaystoneTier >= 15",
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 0 215 235 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        // Level 18 Uncut Gems -> Tier 5
        AppendBlock(sb, ref blockCount, "Show",
            "BaseType \"Uncut Skill Gem\" \"Uncut Spirit Gem\" \"Uncut Support Gem\"",
            "ItemLevel >= 18",
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 0 215 235 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        // High-Tier Dropped Unidentified Rares (Tier 4 & Tier 5) -> Tier 5
        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Rare",
            "UnidentifiedItemTier >= 4",
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 255 230 90 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        // Time-Lost & Diamond Jewels -> Tier 5
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Jewels\"",
            "BaseType == \"Time-Lost Diamond\" \"Timeless Jewel\" \"Diamond\"",
            "SetFontSize 38",
            "SetTextColor 0 245 255 255",
            "SetBorderColor 0 215 235 255",
            "SetBackgroundColor 8 46 56 245",
            "PlayAlertSound 2 220",
            "PlayEffect Cyan",
            "MinimapIcon 1 Cyan Circle");

        // Valuable Normal Chancing Bases (Stellar Amulet, Heavy Belt, Sapphire Ring, etc.)
        sb.AppendLine("# [SECTION 6B] Valuable Chancing & Endgame Crafting Bases (5-20 Ex / Bulk)");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, chancingBases.ToList(), "Rarity Normal",
            "SetFontSize 37",
            "SetTextColor 255 255 255 255",
            "SetBorderColor 0 240 255 255",
            "SetBackgroundColor 12 62 72 245",
            "PlayAlertSound 2 200",
            "PlayEffect Cyan Temp",
            "MinimapIcon 1 Cyan Kite");

        // Endgame iLvl 82+ Crafting Bases & High-Quality / Multi-Socket Crafting Bases
        string craftClassLine = "Class == " + string.Join(" ", MetaCraftingBaseClasses.Select(c => $"\"{c}\""));
        AppendBlock(sb, ref blockCount, "Show",
            "ItemLevel >= 82",
            "Rarity <= Rare",
            craftClassLine,
            "SetFontSize 36",
            "SetTextColor 215 250 255 255",
            "SetBorderColor 0 210 230 255",
            "SetBackgroundColor 12 42 54 240",
            "PlayEffect Cyan Temp",
            "MinimapIcon 2 Cyan Kite");

        AppendBlock(sb, ref blockCount, "Show",
            "Quality >= 15",
            "ItemLevel >= 80",
            craftClassLine,
            "SetFontSize 36",
            "SetTextColor 215 250 255 255",
            "SetBorderColor 0 210 230 255",
            "SetBackgroundColor 12 42 54 240",
            "PlayEffect Cyan Temp");

        // SECTION 7: TIER 6 - 1-5 EX (DEEP PURPLE BG, LAVENDER TEXT & BORDER, PURPLE TEMP BEAM, PURPLE SQUARE, SOUND 3)
        sb.AppendLine("# [SECTION 7] TIER 6: 1-5 EX (Quick Flips, Tier 3 Rares, Rare Jewelry, T11-14 Waystones, Mid Currency)");
        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t6Exchange, null,
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 185 110 255 255",
            "SetBackgroundColor 42 16 66 240",
            "PlayAlertSound 3 180",
            "PlayEffect Purple Temp",
            "MinimapIcon 2 Purple Square");

        AppendChunkedBaseTypeBlocks(sb, ref blockCount, t6UniqueBases, "Rarity Unique",
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 185 110 255 255",
            "SetBackgroundColor 42 16 66 240",
            "PlayAlertSound 3 180",
            "PlayEffect Purple Temp",
            "MinimapIcon 2 Purple Square");

        // Unique Waystones below T15: always shown with unique styling on every strictness,
        // placed before the unlisted-unique catch-all (which hides on Uber Strict) and before the lower Waystone rules.
        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Unique",
            "Class == \"Waystones\"",
            "SetFontSize 35",
            "SetTextColor 255 185 110 255",
            "SetBorderColor 195 105 30 255",
            "SetBackgroundColor 52 24 8 235",
            "PlayAlertSound 3 180",
            "PlayEffect Orange Temp",
            "MinimapIcon 2 Brown Star");

        // Catch-all for any unlisted Uniques (so you never miss a newly added unique!)
        string lowUniqueAction = strictness == FilterStrictness.UberStrict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, lowUniqueAction,
            "Rarity Unique",
            "SetFontSize 34",
            "SetTextColor 255 185 110 255",
            "SetBorderColor 195 105 30 255",
            "SetBackgroundColor 52 24 8 235",
            "PlayAlertSound 3 160",
            "MinimapIcon 2 Brown Star");

        // Tier 3 Unidentified Rares -> Tier 6
        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Rare",
            "UnidentifiedItemTier >= 3",
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 245 215 80 255",
            "SetBackgroundColor 42 16 66 240",
            "PlayEffect Purple Temp",
            "MinimapIcon 2 Purple Square");

        // Rare Jewelry (Rings, Amulets, Belts) -> Tier 6
        AppendBlock(sb, ref blockCount, "Show",
            "Rarity Rare",
            "Class == \"Amulets\" \"Rings\" \"Belts\"",
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 245 215 80 255",
            "SetBackgroundColor 42 16 66 240",
            "PlayEffect Purple Temp",
            "MinimapIcon 2 Purple Square");

        // Waystones Tier 11-14 -> Tier 6
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Waystones\"",
            "WaystoneTier >= 11",
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 185 110 255 255",
            "SetBackgroundColor 42 16 66 240",
            "PlayAlertSound 3 160",
            "PlayEffect Purple Temp",
            "MinimapIcon 2 Purple Square");

        // Standard Jewels -> Tier 6
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Jewels\"",
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 185 110 255 255",
            "SetBackgroundColor 42 16 66 240",
            "MinimapIcon 2 Purple Hexagon");

        // Liquid Mid Currency (always visible even if below 1 Ex on some days)
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Stackable Currency\"",
            "BaseType == \"Exalted Orb\" \"Chaos Orb\" \"Vaal Orb\" \"Orb of Alchemy\" \"Regal Orb\" \"Gemcutter's Prism\" \"Glassblower's Bauble\" \"Artificer's Orb\" \"Lesser Jeweller's Orb\" \"Greater Jeweller's Orb\" \"Perfect Jeweller's Orb\"",
            "SetFontSize 35",
            "SetTextColor 225 180 255 255",
            "SetBorderColor 185 110 255 255",
            "SetBackgroundColor 42 16 66 240",
            "PlayAlertSound 3 160",
            "MinimapIcon 2 Purple Square");

        // SECTION 8: TIER 7 - SALVAGE / BULK (<1 EX) & PROGRESSIVE STRICTNESS HIDING
        sb.AppendLine("# [SECTION 8] TIER 7: SALVAGE / BULK (<1 EX) & Strictness Rules");

        // Waystones T6-10: always shown and marked on every strictness level
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Waystones\"",
            "WaystoneTier >= 6",
            "SetFontSize 33",
            "SetTextColor 175 210 255 255",
            "SetBorderColor 80 150 255 255",
            "SetBackgroundColor 14 26 48 235",
            "PlayAlertSound 4 200",
            "PlayEffect Blue Temp",
            "MinimapIcon 2 Blue Square");

        // Waystones T1-5 (and any Waystone): always shown and marked on every strictness level
        AppendBlock(sb, ref blockCount, "Show",
            "Class == \"Waystones\"",
            "SetFontSize 32",
            "SetTextColor 235 240 250 255",
            "SetBorderColor 215 225 240 255",
            "SetBackgroundColor 22 26 36 235",
            "PlayAlertSound 4 150",
            "PlayEffect White Temp",
            "MinimapIcon 2 White Square");

        // Lower Skill & Support Gems
        string lowGemAction = strictness >= FilterStrictness.Strict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, lowGemAction,
            "Class == \"Skill Gems\" \"Support Gems\"",
            "SetFontSize 30",
            "SetTextColor 120 210 205 230",
            "SetBorderColor 55 130 130 200",
            "SetBackgroundColor 16 32 36 220");

        // Remaining Augments (Runes / Soul Cores) & Charms
        string augmentAction = strictness >= FilterStrictness.Strict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, augmentAction,
            "Class == \"Augment\"",
            "SetFontSize 30",
            "SetTextColor 175 210 235 230",
            "SetBorderColor 85 135 175 200",
            "SetBackgroundColor 20 30 42 220");

        string charmAction = strictness >= FilterStrictness.Strict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, charmAction,
            "Class == \"Charms\"",
            "SetFontSize 28",
            "SetTextColor 185 210 185 220",
            "SetBackgroundColor 20 30 22 210");

        // Remaining low bulk currency
        string lowCurrAction = strictness >= FilterStrictness.Strict ? "Hide" : "Show";
        AppendBlock(sb, ref blockCount, lowCurrAction,
            "Class == \"Stackable Currency\"",
            "SetFontSize 29",
            "SetTextColor 205 190 155 225",
            "SetBorderColor 125 110 80 190",
            "SetBackgroundColor 26 24 18 215");

        // Gold Coins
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
            "SetFontSize 30",
            "SetTextColor 245 215 110 245",
            "SetBorderColor 165 135 45 200",
            "SetBackgroundColor 32 26 10 215");

        AppendBlock(sb, ref blockCount, "Hide",
            "Class == \"Coin\"",
            "SetFontSize 22");

        // Tier 2 Unidentified Rares & Salvage Gear (Sockets >= 2 or Quality >= 10%)
        if (strictness <= FilterStrictness.SemiStrict)
        {
            AppendBlock(sb, ref blockCount, "Show",
                "Rarity Rare",
                "UnidentifiedItemTier >= 2",
                "SetFontSize 32",
                "SetTextColor 240 225 145 240",
                "SetBorderColor 165 145 60 215",
                "SetBackgroundColor 30 26 14 220");

            AppendBlock(sb, ref blockCount, "Show",
                "Sockets >= 2",
                "SetFontSize 30",
                "SetTextColor 195 215 245 235",
                "SetBorderColor 105 145 205 210",
                "SetBackgroundColor 18 26 38 220");

            AppendBlock(sb, ref blockCount, "Show",
                "Quality >= 10",
                craftClassLine,
                "SetFontSize 30",
                "SetTextColor 195 215 245 235",
                "SetBorderColor 105 145 205 210",
                "SetBackgroundColor 18 26 38 220");
        }

        // Standard Endgame Rares on Regular/Semi-Strict
        if (strictness <= FilterStrictness.SemiStrict)
        {
            int rareMinIlvl = strictness == FilterStrictness.Regular ? 1 : 70;
            AppendBlock(sb, ref blockCount, "Show",
                "Rarity Rare",
                $"ItemLevel >= {rareMinIlvl}",
                craftClassLine,
                "SetFontSize 31",
                "SetTextColor 235 220 130 230",
                "SetBorderColor 150 130 50 200",
                "SetBackgroundColor 28 24 12 215");
        }

        // Catch-all for low-value clutter
        string clutterAction = strictness == FilterStrictness.Regular ? "Show" : "Hide";
        AppendBlock(sb, ref blockCount, clutterAction,
            "Rarity <= Rare",
            "SetFontSize 22",
            "SetTextColor 160 160 165 180",
            "SetBackgroundColor 14 14 18 175");

        return new FilterBuildResult
        {
            FilterContent = sb.ToString(),
            Tier1Count = t1Exchange.Count + t1UniqueBases.Count,
            Tier2Count = t2Exchange.Count + t2UniqueBases.Count,
            Tier3Count = t3Exchange.Count + t3UniqueBases.Count,
            Tier4Count = t4Exchange.Count + t4UniqueBases.Count,
            Tier5Count = t5Exchange.Count + t5UniqueBases.Count,
            Tier6Count = t6Exchange.Count + t6UniqueBases.Count,
            UniqueBasesTieredCount = uniqueBaseMax.Count,
            ChancingBasesCount = chancingBases.Count,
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
        string? extraCondition,
        params string[] styleLines)
    {
        if (names.Count == 0) return;

        const int chunkSize = 25;
        var distinct = NormalizeBaseTypes(names).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0) return;

        for (int i = 0; i < distinct.Count; i += chunkSize)
        {
            var chunk = distinct.Skip(i).Take(chunkSize);
            string baseTypes = string.Join(" ", chunk.Select(n => $"\"{n}\""));
            var lines = new List<string>(styleLines.Length + 2);
            if (!string.IsNullOrWhiteSpace(extraCondition))
            {
                lines.Add(extraCondition);
            }
            lines.Add($"BaseType == {baseTypes}");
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
