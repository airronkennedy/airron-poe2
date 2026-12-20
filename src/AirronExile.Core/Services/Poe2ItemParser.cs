using System.Globalization;
using System.Text.RegularExpressions;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public static partial class Poe2ItemParser
{
    private const string SectionSeparator = "--------";

    [GeneratedRegex(@"^Item Class:s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ItemClassRegex();

    [GeneratedRegex(@"^Rarity:s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex RarityRegex();

    [GeneratedRegex(@"^Item Level:s*(d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ItemLevelRegex();

    [GeneratedRegex(@"^Waystone Tier:s*(d+)", RegexOptions.IgnoreCase)]
    private static partial Regex WaystoneTierRegex();

    [GeneratedRegex(@"^Level:s*(d+)", RegexOptions.IgnoreCase)]
    private static partial Regex GemLevelRegex();

    [GeneratedRegex(@"^Quality:s*+?(d+)%", RegexOptions.IgnoreCase)]
    private static partial Regex QualityRegex();

    [GeneratedRegex(@"^Stack Size:s*([d,]+)s*/", RegexOptions.IgnoreCase)]
    private static partial Regex StackSizeRegex();

    [GeneratedRegex(@"^Sockets:s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SocketsRegex();

    [GeneratedRegex(@"^Physical Damage:s*(d+)-(d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PhysDamageRegex();

    [GeneratedRegex(@"^Elemental Damage:s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex EleDamageRegex();

    [GeneratedRegex(@"(d+)-(d+)")]
    private static partial Regex DamageRangeRegex();

    [GeneratedRegex(@"^Attacks per Second:s*([d.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AttacksPerSecRegex();

    public static bool TryParse(string? clipboardText, out ParsedPoe2Item item)
    {
        item = new ParsedPoe2Item();
        if (string.IsNullOrWhiteSpace(clipboardText)) return false;

        string normalized = clipboardText.Replace("
", "
").Replace('', '
').Trim();
        if (!normalized.Contains("Rarity:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] rawSections = normalized.Split(SectionSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (rawSections.Length == 0) return false;

        var sections = rawSections
            .Select(s => s.Split('
', StringSplitOptions.RemoveEmptyEntries)
                          .Select(l => l.Trim())
                          .Where(l => l.Length > 0)
                          .ToList())
            .Where(lines => lines.Count > 0)
            .ToList();

        if (sections.Count == 0) return false;

        item.RawText = normalized;

        // Parse header section (section 0)
        var header = sections[0];
        var nameLines = new List<string>();
        bool foundRarity = false;

        foreach (string line in header)
        {
            var classMatch = ItemClassRegex().Match(line);
            if (classMatch.Success)
            {
                item.ItemClass = classMatch.Groups[1].Value.Trim();
                continue;
            }

            var rarityMatch = RarityRegex().Match(line);
            if (rarityMatch.Success)
            {
                foundRarity = true;
                item.Rarity = ParseRarity(rarityMatch.Groups[1].Value.Trim());
                continue;
            }

            if (foundRarity)
            {
                nameLines.Add(line);
            }
        }

        if (!foundRarity || nameLines.Count == 0) return false;

        if (nameLines.Count == 1)
        {
            item.Name = nameLines[0];
            item.BaseType = nameLines[0];
        }
        else
        {
            item.Name = nameLines[0];
            item.BaseType = nameLines[1];
        }

        double physAvg = 0;
        double eleAvg = 0;
        double aps = 0;

        // Parse remaining sections
        for (int i = 1; i < sections.Count; i++)
        {
            var sec = sections[i];
            bool isMetaSection = false;

            foreach (string line in sec)
            {
                if (string.Equals(line, "Corrupted", StringComparison.OrdinalIgnoreCase))
                {
                    item.IsCorrupted = true;
                    isMetaSection = true;
                    continue;
                }

                if (string.Equals(line, "Unidentified", StringComparison.OrdinalIgnoreCase))
                {
                    item.IsUnidentified = true;
                    isMetaSection = true;
                    continue;
                }

                var ilvl = ItemLevelRegex().Match(line);
                if (ilvl.Success && int.TryParse(ilvl.Groups[1].Value, out int ilvlVal))
                {
                    item.ItemLevel = ilvlVal;
                    isMetaSection = true;
                    continue;
                }

                var ws = WaystoneTierRegex().Match(line);
                if (ws.Success && int.TryParse(ws.Groups[1].Value, out int wsVal))
                {
                    item.WaystoneTier = wsVal;
                    isMetaSection = true;
                    continue;
                }

                var glvl = GemLevelRegex().Match(line);
                if (glvl.Success && int.TryParse(glvl.Groups[1].Value, out int glvlVal))
                {
                    item.GemLevel = glvlVal;
                    isMetaSection = true;
                    continue;
                }

                var qual = QualityRegex().Match(line);
                if (qual.Success && int.TryParse(qual.Groups[1].Value, out int qVal))
                {
                    item.Quality = qVal;
                    isMetaSection = true;
                    continue;
                }

                var stack = StackSizeRegex().Match(line);
                if (stack.Success)
                {
                    string digits = stack.Groups[1].Value.Replace(",", "");
                    if (int.TryParse(digits, out int stVal)) item.StackSize = stVal;
                    isMetaSection = true;
                    continue;
                }

                var sock = SocketsRegex().Match(line);
                if (sock.Success)
                {
                    item.Sockets = sock.Groups[1].Value.Count(c => c == 'S' || c == 'R' || c == 'G' || c == 'B' || c == 'W' || c == 'A');
                    isMetaSection = true;
                    continue;
                }

                var pd = PhysDamageRegex().Match(line);
                if (pd.Success &&
                    double.TryParse(pd.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pMin) &&
                    double.TryParse(pd.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pMax))
                {
                    physAvg = (pMin + pMax) / 2.0;
                    isMetaSection = true;
                    continue;
                }

                var ed = EleDamageRegex().Match(line);
                if (ed.Success)
                {
                    foreach (Match dm in DamageRangeRegex().Matches(ed.Groups[1].Value))
                    {
                        if (double.TryParse(dm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double eMin) &&
                            double.TryParse(dm.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double eMax))
                        {
                            eleAvg += (eMin + eMax) / 2.0;
                        }
                    }
                    isMetaSection = true;
                    continue;
                }

                var apsM = AttacksPerSecRegex().Match(line);
                if (apsM.Success && double.TryParse(apsM.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double apsVal))
                {
                    aps = apsVal;
                    isMetaSection = true;
                    continue;
                }

                if (line.StartsWith("Requirements:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Armour:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Evasion Rating:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Energy Shield:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Critical Hit Chance:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Weapon Range:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Place into", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Right click", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Shift click", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Note:", StringComparison.OrdinalIgnoreCase))
                {
                    isMetaSection = true;
                }
            }

            if (!isMetaSection)
            {
                // Skip flavor text on uniques (usually last section if no numbers and multi-word prose)
                bool looksLikeFlavor = item.Rarity == ItemRarity.Unique &&
                                       i == sections.Count - 1 &&
                                       sec.All(l => !l.Any(char.IsDigit) && !l.Contains("(implicit)") && !l.Contains("(enchant)"));
                if (!looksLikeFlavor)
                {
                    item.ModLines.AddRange(sec);
                }
            }
        }

        if (aps > 0 && (physAvg > 0 || eleAvg > 0))
        {
            if (physAvg > 0) item.PhysicalDps = Math.Round(physAvg * aps, 1);
            if (eleAvg > 0) item.ElementalDps = Math.Round(eleAvg * aps, 1);
            item.TotalDps = Math.Round((physAvg + eleAvg) * aps, 1);
        }

        return true;
    }

    private static ItemRarity ParseRarity(string rarity) => rarity.ToUpperInvariant() switch
    {
        "NORMAL" => ItemRarity.Normal,
        "MAGIC" => ItemRarity.Magic,
        "RARE" => ItemRarity.Rare,
        "UNIQUE" => ItemRarity.Unique,
        "CURRENCY" => ItemRarity.Currency,
        "GEM" => ItemRarity.Gem,
        _ => ItemRarity.Unknown
    };
}
