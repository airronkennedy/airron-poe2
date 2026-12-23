using System.Text;
using System.Text.RegularExpressions;

namespace AirronExile.Tests;

/// <summary>
/// Strict validator for PoE2 .filter files. PoE2 rejects the whole filter on the first bad line
/// (unknown keyword, bad value, or a BaseType == name that does not exactly match a base type),
/// so every block, keyword, value and quoted string is checked.
/// </summary>
internal static class Poe2FilterSyntaxValidator
{
    public static readonly HashSet<string> ValidClasses = new(StringComparer.Ordinal)
    {
        "Amulets", "Augment", "Belts", "Body Armours", "Boots", "Bows", "Bucklers", "Charms", "Coin",
        "Crest Shields", "Crossbows", "Daggers", "Expedition Logbook", "Fishing Rods", "Flails", "Foci",
        "Gloves", "Helmets", "Incubators", "Instance Local Items", "Jewels", "Life Flasks", "Mana Flasks",
        "Map Fragments", "Omen", "One Hand Maces", "One Hand Swords", "Pinnacle Keys", "Quarterstaves",
        "Quest Items", "Quivers", "Rings", "Sceptres", "Skill Gems", "Spears", "Stackable Currency",
        "Staves", "Support Gems", "Tablet", "Talismans", "Targes", "Tower Shields", "Traps",
        "Two Hand Maces", "Two Hand Swords", "Vault Keys", "Wands", "Waystones", "Wombgifts"
    };

    private static readonly HashSet<string> Colors = new(StringComparer.Ordinal)
    {
        "Red", "Green", "Blue", "Brown", "White", "Yellow", "Cyan", "Grey", "Orange", "Pink", "Purple"
    };

    private static readonly HashSet<string> Shapes = new(StringComparer.Ordinal)
    {
        "Circle", "Diamond", "Hexagon", "Square", "Star", "Triangle", "Cross", "Moon", "Raindrop",
        "Kite", "Pentagon", "UpsideDownHouse"
    };

    private static readonly HashSet<string> Rarities = new(StringComparer.Ordinal) { "Normal", "Magic", "Rare", "Unique" };

    private static readonly HashSet<string> NumericConditions = new(StringComparer.Ordinal)
    {
        "ItemLevel", "DropLevel", "Quality", "Sockets", "StackSize", "WaystoneTier", "UnidentifiedItemTier",
        "AreaLevel", "GemLevel", "Width", "Height"
    };

    private static readonly HashSet<string> BooleanConditions = new(StringComparer.Ordinal)
    {
        "Corrupted", "Mirrored", "Identified", "TwiceCorrupted"
    };

    private static readonly Regex QuotedList = new(@"^(\s*""[^""\r\n]+"")+\s*$", RegexOptions.Compiled);
    private static readonly Regex Quoted = new(@"""([^""\r\n]+)""", RegexOptions.Compiled);

    public static List<string> Validate(string content, ISet<string>? knownBaseTypes = null)
    {
        var errors = new List<string>();
        if (content.Length > 0 && content[0] == '\uFEFF') errors.Add("File starts with a UTF-8 BOM");
        if (content.Any(c => c > 126 && c != '\r' && c != '\n' && c != '\t')) errors.Add("File contains non-ASCII characters");

        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        bool inBlock = false;
        int blocks = 0;
        bool blockHasCondition = false;

        for (int i = 0; i < lines.Length; i++)
        {
            int no = i + 1;
            string raw = lines[i];
            string line = raw.Trim();
            if (line.Length == 0) { inBlock = false; continue; }
            if (line.StartsWith('#')) continue;
            if (raw.Contains('\t')) errors.Add($"Line {no}: tab character");
            if (line.Count(c => c == '"') % 2 != 0) errors.Add($"Line {no}: unbalanced quotes");

            if (line is "Show" or "Hide")
            {
                blocks++;
                inBlock = true;
                blockHasCondition = false;
                continue;
            }

            if (!inBlock)
            {
                errors.Add($"Line {no}: '{line}' is outside a Show/Hide block");
                continue;
            }
            if (raw == line) errors.Add($"Line {no}: condition/action inside a block must be indented");

            string keyword = line.Split(' ', 2)[0];
            string rest = line.Length > keyword.Length ? line[keyword.Length..].Trim() : "";

            switch (keyword)
            {
                case "Class":
                {
                    string list = StripEquals(rest);
                    if (!QuotedList.IsMatch(list)) { errors.Add($"Line {no}: bad Class list: {line}"); break; }
                    foreach (Match m in Quoted.Matches(list))
                        if (!ValidClasses.Contains(m.Groups[1].Value))
                            errors.Add($"Line {no}: unknown Class \"{m.Groups[1].Value}\"");
                    blockHasCondition = true;
                    break;
                }
                case "BaseType":
                {
                    bool exact = rest.StartsWith("==", StringComparison.Ordinal);
                    string list = StripEquals(rest);
                    if (!QuotedList.IsMatch(list)) { errors.Add($"Line {no}: bad BaseType list: {line}"); break; }
                    if (exact && knownBaseTypes != null)
                    {
                        foreach (Match m in Quoted.Matches(list))
                            if (!knownBaseTypes.Contains(m.Groups[1].Value))
                                errors.Add($"Line {no}: BaseType == \"{m.Groups[1].Value}\" is not a known PoE2 base type");
                    }
                    blockHasCondition = true;
                    break;
                }
                case "Rarity":
                {
                    string vals = Regex.Replace(rest, @"^(==|=|<=|>=|<|>)\s*", "");
                    var parts = vals.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0 || parts.Any(p => !Rarities.Contains(p)))
                        errors.Add($"Line {no}: bad Rarity: {line}");
                    blockHasCondition = true;
                    break;
                }
                case "SetFontSize":
                    if (!int.TryParse(rest, out int fs) || fs < 18 || fs > 45) errors.Add($"Line {no}: bad SetFontSize: {line}");
                    break;
                case "SetTextColor":
                case "SetBorderColor":
                case "SetBackgroundColor":
                {
                    var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length is not (3 or 4) || parts.Any(p => !int.TryParse(p, out int v) || v < 0 || v > 255))
                        errors.Add($"Line {no}: bad color: {line}");
                    break;
                }
                case "PlayEffect":
                {
                    var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length is not (1 or 2) || !Colors.Contains(parts[0]) || (parts.Length == 2 && parts[1] != "Temp"))
                        errors.Add($"Line {no}: bad PlayEffect: {line}");
                    break;
                }
                case "MinimapIcon":
                {
                    var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 3 || parts[0] is not ("0" or "1" or "2") || !Colors.Contains(parts[1]) || !Shapes.Contains(parts[2]))
                        errors.Add($"Line {no}: bad MinimapIcon: {line}");
                    break;
                }
                case "PlayAlertSound":
                case "PlayAlertSoundPositional":
                {
                    var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length is not (1 or 2) || !int.TryParse(parts[0], out int id) || id < 1 || id > 16 ||
                        (parts.Length == 2 && (!int.TryParse(parts[1], out int vol) || vol < 0 || vol > 300)))
                        errors.Add($"Line {no}: bad PlayAlertSound: {line}");
                    break;
                }
                case "DisableDropSound":
                    if (rest is not ("True" or "False")) errors.Add($"Line {no}: bad DisableDropSound: {line}");
                    break;
                default:
                    if (NumericConditions.Contains(keyword))
                    {
                        if (!Regex.IsMatch(rest, @"^(==|=|<=|>=|<|>)?\s*\d+$")) errors.Add($"Line {no}: bad numeric condition: {line}");
                        blockHasCondition = true;
                    }
                    else if (BooleanConditions.Contains(keyword))
                    {
                        if (rest is not ("True" or "False")) errors.Add($"Line {no}: bad boolean condition: {line}");
                        blockHasCondition = true;
                    }
                    else
                    {
                        errors.Add($"Line {no}: unknown keyword '{keyword}'");
                    }
                    break;
            }
        }

        if (blocks == 0) errors.Add("Filter has no Show/Hide blocks");
        _ = blockHasCondition;
        return errors;
    }

    private static string StripEquals(string rest)
    {
        rest = rest.Trim();
        if (rest.StartsWith("==", StringComparison.Ordinal)) return rest[2..].Trim();
        if (rest.StartsWith('=')) return rest[1..].Trim();
        return rest;
    }
}
