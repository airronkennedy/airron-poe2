using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

/// <summary>One notable price move between two economy snapshots.</summary>
public sealed class PriceMove
{
    public string Name { get; init; } = string.Empty;
    public double PreviousExalted { get; init; }
    public double CurrentExalted { get; init; }
    public double ChangePercent { get; init; }
    public bool IsDivineRate { get; init; }

    public string Format()
    {
        string sign = ChangePercent >= 0 ? "+" : "-";
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}: {1:0.#} -> {2:0.#} Ex ({3}{4:0.#}%)",
            Name,
            PreviousExalted,
            CurrentExalted,
            sign,
            Math.Abs(ChangePercent));
    }
}

/// <summary>
/// Pure helpers for the background economy auto-refresh: interval handling, price spike
/// detection, and deciding whether a regenerated loot filter really changed.
/// </summary>
public static class EconomyRefreshEvaluator
{
    public static readonly int[] AllowedIntervalMinutes = { 30, 60, 120, 180, 360 };
    public const int DefaultIntervalMinutes = 120;

    public const double ItemMinPercentChange = 25.0;
    public const double ItemMinExaltedChange = 10.0;
    public const double DivineRateMinPercentChange = 15.0;
    public const int DefaultMaxMoves = 5;

    /// <summary>Returns an allowed interval; values that are not allowed snap to the closest allowed one (default 120 when not positive).</summary>
    public static int ClampIntervalMinutes(int minutes)
    {
        if (minutes <= 0) return DefaultIntervalMinutes;
        if (AllowedIntervalMinutes.Contains(minutes)) return minutes;

        int best = DefaultIntervalMinutes;
        int bestDiff = int.MaxValue;
        foreach (int allowed in AllowedIntervalMinutes)
        {
            int diff = Math.Abs(allowed - minutes);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = allowed;
            }
        }
        return best;
    }

    public static DateTimeOffset NextRefreshDue(DateTimeOffset lastRefresh, int intervalMinutes) =>
        lastRefresh.AddMinutes(ClampIntervalMinutes(intervalMinutes));

    public static bool IsRefreshDue(DateTimeOffset lastRefresh, DateTimeOffset now, int intervalMinutes) =>
        now >= NextRefreshDue(lastRefresh, intervalMinutes);

    public static string FormatIntervalLabel(int minutes)
    {
        int m = ClampIntervalMinutes(minutes);
        return m < 60 ? $"{m}m" : $"{m / 60}h";
    }

    /// <summary>
    /// Finds notable movers between the previous and current snapshot. Returns an empty list when
    /// there is no prior snapshot, when either snapshot is a built-in fallback, or when the
    /// snapshots are for different leagues.
    /// </summary>
    public static List<PriceMove> DetectPriceMoves(
        EconomySnapshot? previous,
        EconomySnapshot? current,
        int maxMoves = DefaultMaxMoves)
    {
        var moves = new List<PriceMove>();
        if (previous is null || current is null) return moves;
        if (previous.Items.Count == 0 || current.Items.Count == 0) return moves;
        if (previous.IsFallback || current.IsFallback) return moves;
        if (!string.Equals(previous.League, current.League, StringComparison.OrdinalIgnoreCase)) return moves;

        // Divine / Exalted rate
        double prevRate = previous.DivineToExaltedRate;
        double curRate = current.DivineToExaltedRate;
        bool rateMoved = false;
        if (prevRate > 0 && curRate > 0)
        {
            double ratePct = (curRate - prevRate) / prevRate * 100.0;
            if (Math.Abs(ratePct) >= DivineRateMinPercentChange)
            {
                rateMoved = true;
                moves.Add(new PriceMove
                {
                    Name = "Divine Orb",
                    PreviousExalted = prevRate,
                    CurrentExalted = curRate,
                    ChangePercent = ratePct,
                    IsDivineRate = true
                });
            }
        }

        var prevByKey = new Dictionary<string, PricedItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in previous.Items)
        {
            string key = ItemKey(item);
            if (key.Length > 0 && !prevByKey.ContainsKey(key)) prevByKey[key] = item;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in current.Items)
        {
            string key = ItemKey(item);
            if (key.Length == 0 || !seen.Add(key)) continue;
            if (!prevByKey.TryGetValue(key, out var prev)) continue;

            // Items that fell back to curated estimates are not real market moves.
            if (item.IsEstimatedFallback || prev.IsEstimatedFallback) continue;
            if (rateMoved && string.Equals(item.Name, "Divine Orb", StringComparison.OrdinalIgnoreCase)) continue;

            double before = prev.ExaltedValue;
            double after = item.ExaltedValue;
            if (before <= 0 || after <= 0) continue;

            double delta = after - before;
            double pct = delta / before * 100.0;
            if (Math.Abs(pct) >= ItemMinPercentChange && Math.Abs(delta) >= ItemMinExaltedChange)
            {
                moves.Add(new PriceMove
                {
                    Name = item.Name,
                    PreviousExalted = before,
                    CurrentExalted = after,
                    ChangePercent = pct
                });
            }
        }

        int cap = Math.Max(0, maxMoves);
        return moves
            .OrderByDescending(m => Math.Abs(m.ChangePercent))
            .ThenByDescending(m => Math.Abs(m.CurrentExalted - m.PreviousExalted))
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Take(cap)
            .ToList();
    }

    private static string ItemKey(PricedItem item)
    {
        string name = item.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) return string.Empty;
        return $"{item.Category?.Trim()}|{name}";
    }

    /// <summary>
    /// Normalizes filter text for comparison: unifies line endings and drops the generated
    /// timestamp header line, so a rebuild with identical rules counts as unchanged.
    /// </summary>
    public static string NormalizeFilterContent(string? content)
    {
        if (string.IsNullOrEmpty(content)) return string.Empty;
        var sb = new StringBuilder(content.Length);
        foreach (string raw in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (raw.TrimStart().StartsWith("# Generated:", StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(raw.TrimEnd()).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string ComputeFilterHash(string? content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(NormalizeFilterContent(content));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>True when the new filter differs from the old one beyond the generated timestamp line.</summary>
    public static bool FilterContentChanged(string? previousContent, string? newContent) =>
        !string.Equals(NormalizeFilterContent(previousContent), NormalizeFilterContent(newContent), StringComparison.Ordinal);

    /// <summary>
    /// Writes text to a file through a temp file in the same folder, then replaces the target,
    /// so PoE2 never reads a half-written filter. Returns false (leaving the target untouched) on failure.
    /// </summary>
    public static bool TryWriteFileAtomic(string path, string content, out string error)
    {
        error = string.Empty;
        string? temp = null;
        try
        {
            string full = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(full) ?? string.Empty;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                error = "Filter folder does not exist.";
                return false;
            }

            temp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            File.Move(temp, full, overwrite: true);
            temp = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (temp != null)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }
}
