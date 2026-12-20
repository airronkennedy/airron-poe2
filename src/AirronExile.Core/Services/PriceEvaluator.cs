using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public static partial class PriceEvaluator
{
    public const double FastSellDiscountFactor = 0.92;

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

    public static PriceCheckResult Evaluate(
        ParsedPoe2Item item,
        EconomySnapshot snapshot,
        FilterThresholds thresholds)
    {
        string tradeUrl = BuildTradeSearchUrl(item, snapshot.League);

        // 1. Direct economy lookup
        string lookupName = item.LookupKey;
        if (item.Rarity == ItemRarity.Gem && item.GemLevel.HasValue &&
            lookupName.StartsWith("Uncut ", StringComparison.OrdinalIgnoreCase))
        {
            var leveledGem = snapshot.FindByName($"{lookupName} (Level {item.GemLevel.Value})");
            if (leveledGem != null)
            {
                return BuildDirectPriceResult(item, leveledGem, snapshot, thresholds, tradeUrl);
            }
        }

        var directMatch = snapshot.FindByName(lookupName);
        if (directMatch != null && item.Rarity != ItemRarity.Rare)
        {
            return BuildDirectPriceResult(item, directMatch, snapshot, thresholds, tradeUrl);
        }

        // 2. Rare item sell advisor
        if (item.Rarity == ItemRarity.Rare)
        {
            return EvaluateRareItem(item, snapshot, tradeUrl);
        }

        // 3. Unlisted Unique item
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
                SellAdvice = "Click 'Search Live Trade2' to see exact current prices for this Unique.",
                TradeSearchUrl = tradeUrl
            };
        }

        // 4. Waystone appraisal
        if (item.WaystoneTier.HasValue)
        {
            int tier = item.WaystoneTier.Value;
            var sellTier = tier >= 15 ? SellTier.HighValue : tier >= 11 ? SellTier.Sellable : SellTier.LowValue;
            return new PriceCheckResult
            {
                Item = item,
                Tier = sellTier,
                TierLabel = TierToLabel(sellTier),
                ActionAdviceBadge = tier >= 15 ? "SELL IN BULK OR RUN (T15+)" : "RUN OR 3-TO-1 REFORGE",
                PriceHeadline = tier >= 15 ? "Endgame Waystone (T15+)" : $"Waystone Tier {tier}",
                PriceSubline = tier >= 15 ? "High demand in endgame mapping" : "Standard mapping tier",
                MarketPriceText = tier >= 15 ? "High Demand" : "Low Demand",
                FastSellPriceText = tier >= 15 ? "~b/o 2-5 exalted" : "Keep / Reforge",
                FastSellBuyoutNote = tier >= 15 ? "~b/o 3 exalted" : string.Empty,
                DataSource = "Waystone Tier Evaluation",
                SellAdvice = tier >= 15
                    ? "T15+ Waystones with high Waystone Drop Chance sell fast in bulk."
                    : "Run for progression or reforge 3-to-1 to climb tiers.",
                TradeSearchUrl = tradeUrl
            };
        }

        // 5. Fallback for Normal/Magic/Other
        return new PriceCheckResult
        {
            Item = item,
            Tier = SellTier.LowValue,
            TierLabel = "LOW VALUE",
            ActionAdviceBadge = item.ItemLevel >= 82 ? "HIGH ILVL CRAFTING BASE (82+)" : "LIKELY VENDOR / DISENCHANT",
            PriceHeadline = "No Direct Market Price",
            PriceSubline = item.ItemLevel.HasValue ? $"Item Level {item.ItemLevel.Value}" : item.ItemClass,
            MarketPriceText = "No direct listing",
            FastSellPriceText = item.ItemLevel >= 82 ? "Check Trade2 base price" : "Vendor / Salvage",
            DataSource = snapshot.Source,
            SellAdvice = item.ItemLevel >= 82
                ? "Item Level 82+ bases can sell to crafters. Check Trade2 before vendoring."
                : "Salvage if socketed/quality, otherwise vendor or leave on ground.",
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
            TierLabel = TierToLabel(tier),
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
            fastSellDisplay = "15-50+ Ex (Verify)";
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
        if (divToEx <= 0) divToEx = 250.0;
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

        if (item.Rarity == ItemRarity.Unique && !string.IsNullOrWhiteSpace(item.Name))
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
