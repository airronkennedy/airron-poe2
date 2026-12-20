using System.Text.Json;
using System.Text.RegularExpressions;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public static partial class PriceEvaluator
{
    [GeneratedRegex(@"\+?(\d+)\s+to\s+maximum\s+Life", RegexOptions.IgnoreCase)]
    private static partial Regex MaxLifeRegex();

    [GeneratedRegex(@"\+?(\d+)\s+to\s+maximum\s+Energy\s+Shield", RegexOptions.IgnoreCase)]
    private static partial Regex MaxEsRegex();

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

    public static PriceCheckResult Evaluate(
        ParsedPoe2Item item,
        EconomySnapshot snapshot,
        FilterThresholds thresholds)
    {
        string tradeUrl = BuildTradeSearchUrl(item, snapshot.League);

        // 1. Direct economy lookup (Currencies, Fragments, Runes, Soul Cores, Essences, Omens, Uncut Gems, Curated Uniques)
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

        // 2. Rare item mod appraisal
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
                PriceHeadline = "Check Live Trade2 Listings",
                PriceSubline = "Unique prices vary heavily by rolls and corruption",
                DataSource = snapshot.Source,
                SellAdvice = "Click 'Search Live Trade' below to see exact current prices for this Unique.",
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
                PriceHeadline = tier >= 15 ? "Endgame Waystone (T15+)" : $"Waystone Tier {tier}",
                PriceSubline = tier >= 15 ? "High demand in endgame mapping" : "Standard mapping tier",
                DataSource = "Waystone Tier Evaluation",
                SellAdvice = tier >= 15
                    ? "High-tier Waystones with good Waystone Drop Chance sell quickly in bulk."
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
            PriceHeadline = "No Direct Market Price",
            PriceSubline = item.ItemLevel.HasValue ? $"Item Level {item.ItemLevel.Value}" : item.ItemClass,
            DataSource = snapshot.Source,
            SellAdvice = "Check live trade if this is a high item-level crafting base (ilvl 82+).",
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
            PriceHeadline = match.FormattedPrice,
            PriceSubline = stackNote + fallbackNote,
            EstimatedExalted = match.ExaltedValue,
            EstimatedDivine = match.DivineValue,
            StackTotalExalted = stackEx,
            StackTotalDivine = stackDiv,
            DataSource = match.IsEstimatedFallback ? "Curated PoE2 Baseline" : snapshot.Source,
            SellAdvice = GetSellAdvice(tier, match),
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
            if (esM.Success && int.TryParse(esM.Groups[1].Value, out int es) && es >= 60)
            {
                int sc = es >= 110 ? 3 : 2;
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Energy Shield", Summary = $"+{es} Maximum Energy Shield", Score = sc });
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
                totalScore += sc;
                highlights.Add(new RareModHighlight { Category = "Movement Speed", Summary = $"{ms}% Increased Movement Speed", Score = sc });
            }

            var skillM = PlusSkillLevelRegex().Match(mod);
            if (skillM.Success && int.TryParse(skillM.Groups[1].Value, out int lvl) && lvl >= 2)
            {
                int sc = lvl >= 4 ? 4 : lvl >= 3 ? 3 : 2;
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
            if (rarM.Success && int.TryParse(rarM.Groups[1].Value, out int rar) && rar >= 25)
            {
                int sc = rar >= 45 ? 3 : 2;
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

        var tier = totalScore >= 8
            ? SellTier.Jackpot
            : totalScore >= 5
                ? SellTier.HighValue
                : totalScore >= 3
                    ? SellTier.Sellable
                    : SellTier.LowValue;

        string headline = tier switch
        {
            SellTier.Jackpot => "Strong High-Value Rare (Check Trade2)",
            SellTier.HighValue => "Valuable Rare Combo (Likely Sellable)",
            SellTier.Sellable => "Decent Rare (Worth Price Checking)",
            _ => "Low-Value Rare (Vendor / Disenchant)"
        };

        string advice = tier switch
        {
            SellTier.Jackpot => "Multiple high-tier synergistic mods detected. Open Trade2 and price carefully before listing.",
            SellTier.HighValue => "Good mod combination. Check similar listings on Trade2 to price in Exalted/Divine Orbs.",
            SellTier.Sellable => "Usable mid-tier rare. Quick Trade2 check recommended.",
            _ => "No standout high-value mod synergy detected."
        };

        return new PriceCheckResult
        {
            Item = item,
            Tier = tier,
            TierLabel = TierToLabel(tier),
            PriceHeadline = headline,
            PriceSubline = $"Mod Synergy Score: {totalScore} | {highlights.Count} notable mod(s)",
            DataSource = "Rare Mod Synergy Appraisal",
            SellAdvice = advice,
            TradeSearchUrl = tradeUrl,
            Highlights = highlights.OrderByDescending(h => h.Score).ToList()
        };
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

    private static string GetSellAdvice(SellTier tier, PricedItem match) => tier switch
    {
        SellTier.Jackpot => $"Top-tier drop! List carefully at ~{match.FormattedPrice} or sell on Currency Exchange.",
        SellTier.HighValue => $"Strong sell value ({match.FormattedPrice}). Worth listing immediately.",
        SellTier.Sellable => $"Solid liquid value ({match.FormattedPrice}). Sell in bulk or on Currency Exchange.",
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
