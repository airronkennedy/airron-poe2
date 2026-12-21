using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public static partial class PriceEvaluator
{
    public const double FastSellDiscountFactor = 0.92;

    private static readonly HashSet<string> CoreChancingBases = new(StringComparer.OrdinalIgnoreCase)
    {
        "Stellar Amulet",
        "Heavy Belt",
        "Utility Belt",
        "Sapphire Ring",
        "Emerald Ring",
        "Pearl Ring",
        "Amethyst Ring",
        "Gold Amulet",
        "Prismatic Ring"
    };

    [GeneratedRegex(@"\+?(\d+)\s+to\s+maximum\s+Life", RegexOptions.IgnoreCase)]
    private static partial Regex MaxLifeRegex();

    [GeneratedRegex(@"\+?(\d+)\s+to\s+maximum\s+Energy\s+Shield", RegexOptions.IgnoreCase)]
    private static partial Regex MaxEsRegex();

    [GeneratedRegex(@"(\d+)%\s+increased\s+Energy\s+Shield", RegexOptions.IgnoreCase)]
    private static partial Regex IncreasedEsRegex();

    [GeneratedRegex(@"\+?(\d+)%\s+to\s+(Fire|Cold|Lightning|Chaos|all\s+Elemental)\s+Resistance", RegexOptions.IgnoreCase)]
    private static partial Regex ResistanceRegex();

    [GeneratedRegex(@"(\d+)%\s+increased\s+Movement\s+Speed", RegexOptions.IgnoreCase)]
    private static partial Regex MoveSpeedRegex();

    [GeneratedRegex(@"\+(\d+)\s+to\s+Level\s+of\s+all\s+(.+?)\s*Skills", RegexOptions.IgnoreCase)]
    private static partial Regex PlusSkillLevelRegex();

    [GeneratedRegex(@"\+?(\d+)\s+to\s+Spirit", RegexOptions.IgnoreCase)]
    private static partial Regex SpiritRegex();

    [GeneratedRegex(@"(\d+)%\s+increased\s+Rarity\s+of\s+Items\s+found", RegexOptions.IgnoreCase)]
    private static partial Regex ItemRarityRegex();

    [GeneratedRegex(@"(\d+)%\s+increased\s+(Attack|Cast)\s+Speed", RegexOptions.IgnoreCase)]
    private static partial Regex SpeedModRegex();

    [GeneratedRegex(@"(\d+)%\s+increased\s+Critical\s+(Hit\s+Chance|Damage\s+Bonus)", RegexOptions.IgnoreCase)]
    private static partial Regex CritModRegex();

    [GeneratedRegex(@"\+?(\d+)\s+to\s+(all\s+Attributes|Strength|Dexterity|Intelligence)", RegexOptions.IgnoreCase)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"\(Tier\s+(\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex RareTierSuffixRegex();

    public static PriceCheckResult Evaluate(
        ParsedPoe2Item item,
        EconomySnapshot snapshot,
        FilterThresholds thresholds)
    {
        string tradeUrl = BuildTradeSearchUrl(item, snapshot.League);

        // 1. Uncut Gems by exact level (ItemLevel or GemLevel)
        if (item.BaseType.StartsWith("Uncut ", StringComparison.OrdinalIgnoreCase) ||
            item.Name.StartsWith("Uncut ", StringComparison.OrdinalIgnoreCase))
        {
            int? gemLvl = item.GemLevel ?? item.ItemLevel;
            string gemName = string.IsNullOrWhiteSpace(item.Name) ? item.BaseType : item.Name;
            if (gemLvl.HasValue)
            {
                var leveledGem = snapshot.FindByName($"{gemName} (Level {gemLvl.Value})");
                if (leveledGem != null)
                {
                    return BuildDirectPriceResult(item, leveledGem, snapshot, thresholds, tradeUrl);
                }

                if (gemLvl.Value >= 20)
                {
                    return new PriceCheckResult
                    {
                        Item = item,
                        Tier = SellTier.Jackpot,
                        TierLabel = "T2: 1-5 DIV",
                        ActionAdviceBadge = "FAST SELL: ~b/o 1 divine",
                        PriceHeadline = "Level 20 Uncut Gem (High Demand)",
                        PriceSubline = "Top endgame gem level — sells fast on Currency Exchange",
                        MarketPriceText = "1+ Div (Check Exchange)",
                        FastSellPriceText = "1+ Div",
                        FastSellBuyoutNote = "~b/o 1 divine",
                        DataSource = "PoE2 Uncut Gem Tiering",
                        SellAdvice = "Sell on the Currency Exchange immediately for instant Divine/Exalted Orbs.",
                        TradeSearchUrl = tradeUrl
                    };
                }
                if (gemLvl.Value == 19)
                {
                    return new PriceCheckResult
                    {
                        Item = item,
                        Tier = SellTier.HighValue,
                        TierLabel = "T4: 20-50 EX",
                        ActionAdviceBadge = "FAST SELL: ~b/o 20 exalted",
                        PriceHeadline = "Level 19 Uncut Gem",
                        PriceSubline = "Strong endgame demand on Currency Exchange",
                        MarketPriceText = "20-50 Ex (Check Exchange)",
                        FastSellPriceText = "20 Ex",
                        FastSellBuyoutNote = "~b/o 20 exalted",
                        DataSource = "PoE2 Uncut Gem Tiering",
                        SellAdvice = "List on Currency Exchange for quick Exalted Orbs.",
                        TradeSearchUrl = tradeUrl
                    };
                }
            }
        }

        // 2. Unidentified Unique or Unique shared-base lookup
        if (item.Rarity == ItemRarity.Unique)
        {
            if (!item.IsUnidentified)
            {
                var directUnique = snapshot.FindByName(item.Name);
                if (directUnique != null)
                {
                    var res = BuildDirectPriceResult(item, directUnique, snapshot, thresholds, tradeUrl);
                    var shared = snapshot.FindUniquesByBaseType(item.BaseType);
                    if (shared.Count > 1)
                    {
                        res.PriceSubline += $" | Shared base ({shared.Count} uniques)";
                    }
                    return res;
                }
            }

            var baseMatches = snapshot.FindUniquesByBaseType(item.BaseType);
            if (baseMatches.Count > 0)
            {
                var top = baseMatches[0];
                var tier = ClassifyPrice(top.DivineValue, top.ExaltedValue, thresholds);
                string namesList = string.Join(", ", baseMatches.Take(3).Select(u => $"{u.Name} ({u.FormattedPrice})"));
                return new PriceCheckResult
                {
                    Item = item,
                    Tier = tier,
                    TierLabel = PricedItem.GetPriceBracketLabel(top.DivineValue, top.ExaltedValue).ToUpperInvariant(),
                    ActionAdviceBadge = item.IsUnidentified ? "IDENTIFY UNIQUE TO CHECK EXACT MATCH" : "CHECK LIVE TRADE2",
                    PriceHeadline = baseMatches.Count == 1 ? top.FormattedPrice : $"Up to {top.FormattedPrice}",
                    PriceSubline = $"Possible on {item.BaseType}: {namesList}",
                    MarketPriceText = top.FormattedPrice,
                    FastSellPriceText = FormatFastSellDisplay(top.DivineValue * FastSellDiscountFactor, top.ExaltedValue * FastSellDiscountFactor),
                    FastSellBuyoutNote = FormatBuyoutNote(top.DivineValue * FastSellDiscountFactor, top.ExaltedValue * FastSellDiscountFactor),
                    EstimatedDivine = top.DivineValue,
                    EstimatedExalted = top.ExaltedValue,
                    DataSource = snapshot.Source,
                    SellAdvice = item.IsUnidentified
                        ? "Identify this Unique! High-value chase unique exists on this base."
                        : "Verify exact roll values on Trade2 before listing.",
                    TradeSearchUrl = tradeUrl
                };
            }
        }

        // 3. Direct economy lookup (Currencies, Fragments, Runes, Soul Cores, Essences, Omens, Idols, etc.)
        var directMatch = snapshot.FindByName(item.LookupKey);
        if (directMatch != null && item.Rarity != ItemRarity.Rare)
        {
            return BuildDirectPriceResult(item, directMatch, snapshot, thresholds, tradeUrl);
        }

        // 4. Normal Chancing Bases (Stellar Amulet, Heavy Belt, Sapphire Ring, or any base with 1+ Div chanceable unique)
        if (item.Rarity == ItemRarity.Normal && !string.IsNullOrWhiteSpace(item.BaseType))
        {
            var chanceableUniques = snapshot.FindUniquesByBaseType(item.BaseType)
                .Where(u => u.IsChanceable && u.DivineValue >= 1.0)
                .ToList();

            if (CoreChancingBases.Contains(item.BaseType) || chanceableUniques.Count > 0)
            {
                string chaseNote = chanceableUniques.Count > 0
                    ? $"Chances into {chanceableUniques[0].Name} ({chanceableUniques[0].FormattedPrice})"
                    : "High-demand PoE2 Orb of Chance base";
                return new PriceCheckResult
                {
                    Item = item,
                    Tier = SellTier.Sellable,
                    TierLabel = "CHANCING BASE",
                    ActionAdviceBadge = "KEEP & SELL IN BULK (5-20 EX)",
                    PriceHeadline = "Valuable Chancing Base (Normal)",
                    PriceSubline = chaseNote,
                    MarketPriceText = "5-20 Ex (Bulk)",
                    FastSellPriceText = "10 Ex",
                    FastSellBuyoutNote = "~b/o 10 exalted",
                    DataSource = "PoE2 Chancing Base Advisor",
                    SellAdvice = "Do NOT alch or vendor! Sell Normal-rarity copies in bulk to players chancing chase uniques.",
                    TradeSearchUrl = tradeUrl
                };
            }
        }

        // 5. Rare Item Sell Advisor (including Unidentified Tiered Rares)
        if (item.Rarity == ItemRarity.Rare)
        {
            return EvaluateRareItem(item, snapshot, tradeUrl);
        }

        // 6. Unlisted Unique item
        if (item.Rarity == ItemRarity.Unique)
        {
            return new PriceCheckResult
            {
                Item = item,
                Tier = SellTier.Sellable,
                TierLabel = "CHECK TRADE",
                ActionAdviceBadge = "PRICE CHECK ON TRADE2 (UNIQUE)",
                PriceHeadline = "Check Live Trade2 Listings",
                PriceSubline = "Unique prices vary heavily by rolls and corruption",
                MarketPriceText = "Check Trade2",
                FastSellPriceText = "Price 5-10% under lowest",
                DataSource = snapshot.Source,
                SellAdvice = "Click 'Open Trade2 Search' to see exact current prices for this Unique.",
                TradeSearchUrl = tradeUrl
            };
        }

        // 7. Waystone appraisal
        if (item.WaystoneTier.HasValue)
        {
            int tier = item.WaystoneTier.Value;
            var sellTier = tier >= 15 ? SellTier.HighValue : tier >= 11 ? SellTier.Sellable : SellTier.LowValue;
            return new PriceCheckResult
            {
                Item = item,
                Tier = sellTier,
                TierLabel = tier >= 15 ? "T5: 5-20 EX" : tier >= 11 ? "T6: 1-5 EX" : "T7: <1 EX",
                ActionAdviceBadge = tier >= 15 ? "SELL IN BULK OR RUN (T15+)" : "RUN OR 3-TO-1 REFORGE",
                PriceHeadline = tier >= 15 ? "Endgame Waystone (T15+)" : $"Waystone Tier {tier}",
                PriceSubline = tier >= 15 ? "High demand in endgame mapping" : "Standard mapping tier",
                MarketPriceText = tier >= 15 ? "5-15 Ex (Bulk)" : "1-3 Ex",
                FastSellPriceText = tier >= 15 ? "~b/o 5 exalted" : "Keep / Reforge",
                FastSellBuyoutNote = tier >= 15 ? "~b/o 5 exalted" : string.Empty,
                DataSource = "Waystone Tier Evaluation",
                SellAdvice = tier >= 15
                    ? "T15+ Waystones with good Waystone Drop Chance sell fast in bulk."
                    : "Run for progression or reforge 3-to-1 to climb tiers.",
                TradeSearchUrl = tradeUrl
            };
        }

        // 8. Endgame Crafting Base (iLvl 82+ or Quality >= 15%) / Salvage Base
        if (item.ItemLevel >= 82 || item.Quality >= 15)
        {
            return new PriceCheckResult
            {
                Item = item,
                Tier = SellTier.Sellable,
                TierLabel = "CRAFTING BASE",
                ActionAdviceBadge = "HIGH ILVL / QUALITY BASE (5-20 EX)",
                PriceHeadline = item.ItemLevel >= 82 ? $"iLvl {item.ItemLevel} Endgame Base" : $"Quality {item.Quality}% Base",
                PriceSubline = $"{item.BaseType} | Good for endgame crafting or bulk base sales",
                MarketPriceText = "5-20 Ex (Base)",
                FastSellPriceText = "5 Ex",
                FastSellBuyoutNote = "~b/o 5 exalted",
                DataSource = "PoE2 Crafting Base Advisor",
                SellAdvice = "iLvl 82+ bases can roll max-tier modifiers. Check Trade2 or list in a 5-10 Ex crafting tab.",
                TradeSearchUrl = tradeUrl
            };
        }

        // 9. Fallback for Normal/Magic/Other
        return new PriceCheckResult
        {
            Item = item,
            Tier = SellTier.LowValue,
            TierLabel = "T7: <1 EX",
            ActionAdviceBadge = item.Sockets >= 2 ? "SALVAGE FOR ARTIFICER SHARDS" : "LIKELY VENDOR / DISENCHANT",
            PriceHeadline = "No Direct Market Price",
            PriceSubline = item.ItemLevel.HasValue ? $"Item Level {item.ItemLevel.Value}" : item.ItemClass,
            MarketPriceText = "< 1 Ex",
            FastSellPriceText = item.Sockets >= 2 ? "Salvage Bench" : "Vendor / Skip",
            DataSource = snapshot.Source,
            SellAdvice = item.Sockets >= 2
                ? "Salvage at the Salvage Bench for Artificer's Shards."
                : "Low value — safe to vendor or leave on ground.",
            TradeSearchUrl = tradeUrl
        };
    }

    private static PriceCheckResult BuildDirectPriceResult(
        ParsedPoe2Item item,
        PricedItem match,
        EconomySnapshot snapshot,
        FilterThresholds thresholds,
        string tradeUrl)
    {
        var tier = ClassifyPrice(match.DivineValue, match.ExaltedValue, thresholds);
        int stack = item.StackSize.GetValueOrDefault(1);
        double? stackEx = stack > 1 ? match.ExaltedValue * stack : null;
        double? stackDiv = stack > 1 ? match.DivineValue * stack : null;

        double fastDiv = match.DivineValue * FastSellDiscountFactor;
        double fastEx = match.ExaltedValue * FastSellDiscountFactor;
        string buyoutNote = FormatBuyoutNote(fastDiv, fastEx);
        string fastPriceDisplay = FormatFastSellDisplay(fastDiv, fastEx);

        string changeText = match.ChangePercent7d.HasValue
            ? $" | 7d: {(match.ChangePercent7d.Value >= 0 ? "+" : "")}{match.ChangePercent7d.Value:0.#}%"
            : string.Empty;

        string fallbackNote = match.IsEstimatedFallback ? " (Estimated baseline - verify on Trade2)" : string.Empty;
        string stackNote = stack > 1 && stackEx.HasValue && stackDiv.HasValue
            ? $"Stack x{stack}: {PricedItem.FormatPrice(stackDiv.Value, stackEx.Value)}"
            : $"Category: {match.Category}{changeText}";

        return new PriceCheckResult
        {
            Item = item,
            Tier = tier,
            TierLabel = match.PriceBracketLabel.ToUpperInvariant(),
            ActionAdviceBadge = $"FAST SELL: {buyoutNote}",
            PriceHeadline = match.FormattedPrice,
            PriceSubline = stackNote + fallbackNote,
            MarketPriceText = match.FormattedPrice,
            FastSellPriceText = fastPriceDisplay,
            FastSellBuyoutNote = buyoutNote,
            EstimatedExalted = match.ExaltedValue,
            EstimatedDivine = match.DivineValue,
            StackTotalExalted = stackEx,
            StackTotalDivine = stackDiv,
            DataSource = match.IsEstimatedFallback ? "Curated PoE2 Baseline" : snapshot.Source,
            SellAdvice = GetSellAdvice(tier, match, buyoutNote),
            TradeSearchUrl = tradeUrl
        };
    }

    private static PriceCheckResult EvaluateRareItem(
        ParsedPoe2Item item,
        EconomySnapshot snapshot,
        string tradeUrl)
    {
        // Unidentified Tiered Rare check
        if (item.IsUnidentified)
        {
            var tierM = RareTierSuffixRegex().Match(item.RawText);
            if (tierM.Success && int.TryParse(tierM.Groups[1].Value, out int dropTier) && dropTier >= 3)
            {
                return new PriceCheckResult
                {
                    Item = item,
                    Tier = dropTier >= 4 ? SellTier.HighValue : SellTier.Sellable,
                    TierLabel = dropTier >= 4 ? "T5: TIER 4-5 RARE" : "T6: TIER 3 RARE",
                    ActionAdviceBadge = $"IDENTIFY TIER {dropTier} RARE FIRST!",
                    PriceHeadline = $"Unidentified Tier {dropTier} Rare",
                    PriceSubline = "High drop tier removes low-tier modifiers when identified",
                    MarketPriceText = "ID to appraise",
                    FastSellPriceText = "Identify First",
                    DataSource = "Rare Item Sell Advisor",
                    SellAdvice = "Use a Scroll of Wisdom (or Hooded One), then press Ctrl+C again to score its exact mods.",
                    TradeSearchUrl = tradeUrl
                };
            }
        }

        var highlights = new List<RareModHighlight>();
        int totalScore = 0;
        int totalResistance = 0;
        int resCount = 0;
        int totalAttributes = 0;

        bool isBoots = item.ItemClass.Contains("Boot", StringComparison.OrdinalIgnoreCase);
        bool isJewelry = item.ItemClass.Contains("Ring", StringComparison.OrdinalIgnoreCase) ||
                         item.ItemClass.Contains("Amulet", StringComparison.OrdinalIgnoreCase);

        if (item.TotalDps.HasValue && item.TotalDps.Value >= 300)
        {
            int dpsScore = item.TotalDps.Value >= 650 ? 4 : item.TotalDps.Value >= 450 ? 3 : 2;
            totalScore += dpsScore;
            highlights.Add(new RareModHighlight
            {
                Category = "Weapon DPS",
                Summary = $"{item.TotalDps.Value:0.#} Total DPS (Phys {item.PhysicalDps.GetValueOrDefault():0.#} / Ele {item.ElementalDps.GetValueOrDefault():0.#})",
                Score = dpsScore
            });
        }

        foreach (string mod in item.ModLines)
        {
            var lifeM = MaxLifeRegex().Match(mod);
            if (lifeM.Success && int.TryParse(lifeM.Groups[1].Value, out int life) && life >= 75)
            {
                int sc = life >= 120 ? 3 : 2;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Life", Summary = $"+{life} Maximum Life", Score = sc });
            }

            var esM = MaxEsRegex().Match(mod);
            if (esM.Success && int.TryParse(esM.Groups[1].Value, out int es) && es >= 55)
            {
                int sc = es >= 100 ? 3 : 2;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Energy Shield", Summary = $"+{es} Maximum Energy Shield", Score = sc });
            }

            var incEsM = IncreasedEsRegex().Match(mod);
            if (incEsM.Success && int.TryParse(incEsM.Groups[1].Value, out int incEs) && incEs >= 70)
            {
                int sc = incEs >= 110 ? 3 : 2;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "% Energy Shield", Summary = $"{incEs}% Increased Energy Shield", Score = sc });
            }

            var resM = ResistanceRegex().Match(mod);
            if (resM.Success && int.TryParse(resM.Groups[1].Value, out int resVal))
            {
                string resType = resM.Groups[2].Value;
                int effective = resType.Contains("all", StringComparison.OrdinalIgnoreCase) ? resVal * 3 : resVal;
                totalResistance += effective;
                resCount++;
            }

            var msM = MoveSpeedRegex().Match(mod);
            if (msM.Success && int.TryParse(msM.Groups[1].Value, out int ms) && ms >= 25)
            {
                int sc = ms >= 35 ? 4 : ms >= 30 ? 3 : 2;
                if (isBoots) sc += 1;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Movement Speed", Summary = $"{ms}% Increased Movement Speed", Score = sc });
            }

            var skillM = PlusSkillLevelRegex().Match(mod);
            if (skillM.Success && int.TryParse(skillM.Groups[1].Value, out int lvl) && lvl >= 2)
            {
                int sc = lvl >= 4 ? 5 : lvl >= 3 ? 4 : 3;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "+Skill Levels", Summary = $"+{lvl} to {skillM.Groups[2].Value} Skills", Score = sc });
            }

            var spiritM = SpiritRegex().Match(mod);
            if (spiritM.Success && int.TryParse(spiritM.Groups[1].Value, out int spirit) && spirit >= 30)
            {
                int sc = spirit >= 50 ? 3 : 2;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Spirit", Summary = $"+{spirit} Spirit", Score = sc });
            }

            var rarM = ItemRarityRegex().Match(mod);
            if (rarM.Success && int.TryParse(rarM.Groups[1].Value, out int rar) && rar >= 20)
            {
                int sc = rar >= 40 ? 3 : 2;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Item Rarity", Summary = $"{rar}% Increased Rarity Found", Score = sc });
            }

            var spdM = SpeedModRegex().Match(mod);
            if (spdM.Success && int.TryParse(spdM.Groups[1].Value, out int spd) && spd >= 16)
            {
                totalScore += 2;
                highlights.Add(new RareModHighlight { Category = $"{spdM.Groups[2].Value} Speed", Summary = $"{spd}% Increased {spdM.Groups[2].Value} Speed", Score = 2 });
            }

            var critM = CritModRegex().Match(mod);
            if (critM.Success && int.TryParse(critM.Groups[1].Value, out int crit) && crit >= 25)
            {
                totalScore += 2;
                highlights.Add(new RareModHighlight { Category = "Critical", Summary = mod, Score = 2 });
            }

            var attrM = AttributeRegex().Match(mod);
            if (attrM.Success && int.TryParse(attrM.Groups[1].Value, out int attrVal))
            {
                int effectiveAttr = attrM.Groups[2].Value.Contains("all", StringComparison.OrdinalIgnoreCase)
                    ? attrVal * 3
                    : attrVal;
                totalAttributes += effectiveAttr;
            }
        }

        if (totalResistance >= 60)
        {
            int sc = totalResistance >= 100 ? 3 : 2;
            totalScore += sc;
            highlights.Add(new RareModHighlight
            {
                Category = resCount >= 3 ? "Tri-Res" : "Resistances",
                Summary = $"{totalResistance}% Total Resistances across {resCount} mod(s)",
                Score = sc
            });
        }

        if (totalAttributes >= 45 || (isJewelry && totalAttributes >= 35))
        {
            int sc = totalAttributes >= 80 ? 3 : 2;
            totalScore += sc;
            highlights.Add(new RareModHighlight
            {
                Category = "Attributes",
                Summary = $"+{totalAttributes} Total Attributes",
                Score = sc
            });
        }

        SellTier tier;
        string actionBadge;
        string headline;
        string advice;
        string fastSellDisplay;
        string buyoutNote;

        if (totalScore >= 8)
        {
            tier = SellTier.Jackpot;
            actionBadge = "PRICE CHECK ON TRADE2 (HIGH POTENTIAL)";
            headline = "Multi-Exalt / Divine Potential Rare";
            fastSellDisplay = "Check Trade2 first";
            buyoutNote = "~b/o 1 divine";
            advice = "High-tier synergistic mods! Do NOT vendor — open Trade2 to price against similar rolls.";
        }
        else if (totalScore >= 6)
        {
            tier = SellTier.HighValue;
            actionBadge = "PRICE CHECK ON TRADE2 (HIGH POTENTIAL)";
            headline = "Strong Sellable Rare";
            fastSellDisplay = "20-50+ Ex (Verify)";
            buyoutNote = "~b/o 25 exalted";
            advice = "Valuable mod combination. Check Trade2 and list slightly under lowest match for quick Exalted.";
        }
        else if (totalScore >= 3)
        {
            tier = SellTier.Sellable;
            actionBadge = "LIST IN DUMP TAB (5-15 EX)";
            headline = "Dump-Tab Rare (5-15 Ex)";
            fastSellDisplay = "10 Ex (Dump Tab)";
            buyoutNote = "~b/o 10 exalted";
            advice = "Good enough for a 5-15 Ex dump tab. If you get instant whispers, re-check Trade2!";
        }
        else
        {
            tier = SellTier.LowValue;
            actionBadge = "LIKELY VENDOR / DISENCHANT";
            headline = "Low-Value Rare";
            fastSellDisplay = "Vendor / Disenchant";
            buyoutNote = string.Empty;
            advice = "No strong selling mod synergy detected. Safe to disenchant for Regal shards or vendor.";
        }

        return new PriceCheckResult
        {
            Item = item,
            Tier = tier,
            TierLabel = TierToLabel(tier),
            ActionAdviceBadge = actionBadge,
            PriceHeadline = headline,
            PriceSubline = $"Mod Synergy Score: {totalScore} | {highlights.Count} notable mod(s)",
            MarketPriceText = headline,
            FastSellPriceText = fastSellDisplay,
            FastSellBuyoutNote = buyoutNote,
            DataSource = "Rare Item Sell Advisor",
            SellAdvice = advice,
            TradeSearchUrl = tradeUrl,
            Highlights = highlights.OrderByDescending(h => h.Score).ToList()
        };
    }

    public static string FormatBuyoutNote(double divineValue, double exaltedValue)
    {
        if (divineValue >= 1.0)
        {
            double roundedDiv = divineValue >= 10.0
                ? Math.Round(divineValue, 0)
                : Math.Round(divineValue * 10.0) / 10.0;
            return $"~b/o {roundedDiv.ToString("0.#", CultureInfo.InvariantCulture)} divine";
        }

        double roundedEx = Math.Max(1.0, Math.Round(exaltedValue, 0));
        return $"~b/o {roundedEx.ToString("0", CultureInfo.InvariantCulture)} exalted";
    }

    public static string FormatFastSellDisplay(double divineValue, double exaltedValue)
    {
        if (divineValue >= 1.0)
        {
            double roundedDiv = divineValue >= 10.0
                ? Math.Round(divineValue, 0)
                : Math.Round(divineValue * 10.0) / 10.0;
            return $"{roundedDiv:0.#} Div";
        }

        if (exaltedValue >= 1.0)
        {
            double roundedEx = Math.Max(1.0, Math.Round(exaltedValue, 0));
            return $"{roundedEx:0} Ex";
        }

        return "< 1 Ex (Bulk)";
    }

    public static (double Divines, double Exalted, double Chaos, string FastSellNote) ConvertCurrency(
        double amount,
        string fromCurrency,
        double divToEx,
        double divToChaos)
    {
        if (amount < 0) amount = 0;
        if (divToEx <= 0) divToEx = 300.0;
        if (divToChaos <= 0) divToChaos = 22.0;

        double divines = fromCurrency.ToUpperInvariant() switch
        {
            "DIVINE" or "DIVINE ORB" => amount,
            "CHAOS" or "CHAOS ORB" => amount / divToChaos,
            _ => amount / divToEx
        };

        double exalted = divines * divToEx;
        double chaos = divines * divToChaos;
        string fastNote = FormatBuyoutNote(divines * FastSellDiscountFactor, exalted * FastSellDiscountFactor);

        return (divines, exalted, chaos, fastNote);
    }

    public static SellTier ClassifyPrice(double divineValue, double exaltedValue, FilterThresholds thresholds)
    {
        if (divineValue >= thresholds.JackpotInDivines || exaltedValue >= thresholds.JackpotExalted)
            return SellTier.Jackpot;
        if (exaltedValue >= thresholds.HighValueExalted)
            return SellTier.HighValue;
        if (exaltedValue >= thresholds.WorthSellingExalted)
            return SellTier.Sellable;
        return SellTier.LowValue;
    }

    public static string TierToLabel(SellTier tier) => tier switch
    {
        SellTier.Jackpot => "JACKPOT",
        SellTier.HighValue => "HIGH VALUE",
        SellTier.Sellable => "SELLABLE",
        _ => "LOW VALUE"
    };

    private static string GetSellAdvice(SellTier tier, PricedItem match, string buyoutNote) => tier switch
    {
        SellTier.Jackpot => $"Top-tier drop! Copy '{buyoutNote}' for fast sale or trade on Currency Exchange.",
        SellTier.HighValue => $"Strong sell value. Copy '{buyoutNote}' to sell quickly (~92% market) or list at {match.FormattedPrice}.",
        SellTier.Sellable => $"Liquid value. Use Currency Exchange or copy '{buyoutNote}' to move it fast.",
        _ => "Common drop. Hold for bulk selling or personal crafting."
    };

    public static string BuildTradeSearchUrl(ParsedPoe2Item item, string league)
    {
        string safeLeague = Uri.EscapeDataString(string.IsNullOrWhiteSpace(league) ? "Standard" : league);
        object queryObj;

        if (item.Rarity == ItemRarity.Unique && !item.IsUnidentified && !string.IsNullOrWhiteSpace(item.Name))
        {
            queryObj = new
            {
                query = new
                {
                    status = new { option = "online" },
                    name = item.Name,
                    type = item.BaseType
                },
                sort = new { price = "asc" }
            };
        }
        else if (!string.IsNullOrWhiteSpace(item.BaseType))
        {
            queryObj = new
            {
                query = new
                {
                    status = new { option = "online" },
                    type = item.BaseType
                },
                sort = new { price = "asc" }
            };
        }
        else
        {
            return $"https://www.pathofexile.com/trade2/search/poe2/{safeLeague}";
        }

        string json = JsonSerializer.Serialize(queryObj);
        return $"https://www.pathofexile.com/trade2/search/poe2/{safeLeague}?q={Uri.EscapeDataString(json)}";
    }
}
