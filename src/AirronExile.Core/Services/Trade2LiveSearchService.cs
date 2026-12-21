using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AirronExile.Core.Models;

namespace AirronExile.Core.Services;

public sealed class Trade2Listing
{
    public double Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string PriceType { get; set; } = string.Empty;
    public DateTimeOffset? IndexedUtc { get; set; }
    public string AgeText { get; set; } = string.Empty;
    public double? ExaltedValue { get; set; }
    public string DisplayText { get; set; } = string.Empty;
}

public sealed class Trade2SearchResult
{
    public bool Success { get; set; }
    public bool FromCache { get; set; }
    public bool RateLimited { get; set; }
    public bool Blocked { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    public int Total { get; set; }
    public string QueryId { get; set; } = string.Empty;
    public string TradeUrl { get; set; } = string.Empty;
    public List<Trade2Listing> Listings { get; set; } = new();
    public double? LowestExalted { get; set; }
    public double? MedianExalted { get; set; }
    public string LowestText { get; set; } = string.Empty;
    public string MedianText { get; set; } = string.Empty;
    public string SuggestedBuyoutNote { get; set; } = string.Empty;
    public string SummaryText { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Background PoE2 Trade2 price check. Uses only GGG's public trade2 web API
/// (the same endpoints the trade website itself calls). No browser, no game client access.
/// </summary>
public sealed class Trade2LiveSearchService : IDisposable
{
    public const string UserAgent = "OAuth AirronExile/1.3.0 (contact: github.com/airronkennedy/airron-poe2)";
    public const string BaseUrl = "https://www.pathofexile.com";
    public const string DefaultStatus = "available";
    public const int FetchCount = 8;
    public const int DisplayCount = 6;
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly Dictionary<string, (DateTimeOffset At, Trade2SearchResult Result)> _cache = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _serial = new(1, 1);

    private DateTimeOffset _searchBlockedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _fetchBlockedUntil = DateTimeOffset.MinValue;

    public Trade2LiveSearchService(HttpMessageHandler? handler = null)
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _ownsClient = true;
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
    }

    // ---------- Query building ----------

    public static string BuildQueryJson(ParsedPoe2Item item, string status = DefaultStatus)
    {
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = string.IsNullOrWhiteSpace(status) ? DefaultStatus : status },
            ["stats"] = new JsonArray(new JsonObject { ["type"] = "and", ["filters"] = new JsonArray() })
        };

        string baseType = (item.BaseType ?? string.Empty).Trim();
        string name = (item.Name ?? string.Empty).Trim();
        bool isWaystone = item.WaystoneTier.HasValue || baseType.StartsWith("Waystone", StringComparison.OrdinalIgnoreCase);
        bool isUncutGem = baseType.StartsWith("Uncut ", StringComparison.OrdinalIgnoreCase);

        var typeFilters = new JsonObject();
        var miscFilters = new JsonObject();
        var mapFilters = new JsonObject();

        if (item.Rarity == ItemRarity.Unique && !item.IsUnidentified && !string.IsNullOrWhiteSpace(name) &&
            !string.Equals(name, baseType, StringComparison.OrdinalIgnoreCase))
        {
            query["name"] = name;
            if (!string.IsNullOrWhiteSpace(baseType)) query["type"] = baseType;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(baseType)) query["type"] = baseType;

            if (item.Rarity == ItemRarity.Unique)
            {
                typeFilters["rarity"] = new JsonObject { ["option"] = "unique" };
                if (item.IsUnidentified) miscFilters["identified"] = new JsonObject { ["option"] = "false" };
            }
            else if (item.Rarity == ItemRarity.Rare && !isWaystone)
            {
                typeFilters["rarity"] = new JsonObject { ["option"] = "rare" };
                if (item.ItemLevel is >= 80) typeFilters["ilvl"] = new JsonObject { ["min"] = 80 };
            }
            else if (item.Rarity == ItemRarity.Magic && !isWaystone)
            {
                typeFilters["rarity"] = new JsonObject { ["option"] = "magic" };
            }
            else if (item.Rarity == ItemRarity.Normal && !isWaystone && !isUncutGem &&
                     !string.IsNullOrWhiteSpace(item.ItemClass) &&
                     !item.ItemClass.Contains("Currency", StringComparison.OrdinalIgnoreCase))
            {
                typeFilters["rarity"] = new JsonObject { ["option"] = "normal" };
            }

            if (isWaystone && item.WaystoneTier is int tier && tier > 0)
            {
                mapFilters["map_tier"] = new JsonObject { ["min"] = tier, ["max"] = tier };
            }

            if (isUncutGem && item.GemLevel is int gl && gl > 0)
            {
                miscFilters["gem_level"] = new JsonObject { ["min"] = gl, ["max"] = gl };
            }
        }

        var filters = new JsonObject();
        if (typeFilters.Count > 0) filters["type_filters"] = new JsonObject { ["filters"] = typeFilters };
        if (mapFilters.Count > 0) filters["map_filters"] = new JsonObject { ["filters"] = mapFilters };
        if (miscFilters.Count > 0) filters["misc_filters"] = new JsonObject { ["filters"] = miscFilters };
        if (filters.Count > 0) query["filters"] = filters;

        var root = new JsonObject
        {
            ["query"] = query,
            ["sort"] = new JsonObject { ["price"] = "asc" }
        };
        return root.ToJsonString();
    }

    public static string BuildCacheKey(ParsedPoe2Item item, string league) =>
        (league ?? string.Empty).Trim().ToLowerInvariant() + "|" + BuildQueryJson(item);

    public static string BuildTradeUrl(string league, string queryId) =>
        $"{BaseUrl}/trade2/search/poe2/{Uri.EscapeDataString(NormalizeLeague(league))}/{Uri.EscapeDataString(queryId)}";

    public static string NormalizeLeague(string? league) =>
        string.IsNullOrWhiteSpace(league) ? "Standard" : league.Trim();

    // ---------- Search ----------

    public async Task<Trade2SearchResult> SearchAsync(
        ParsedPoe2Item item,
        string league,
        double divineToExalted,
        double divineToChaos,
        CancellationToken ct = default)
    {
        league = NormalizeLeague(league);
        string key = BuildCacheKey(item, league);

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var hit) && DateTimeOffset.UtcNow - hit.At < CacheDuration)
            {
                var cached = Clone(hit.Result);
                cached.FromCache = true;
                RefreshAges(cached);
                return cached;
            }
        }

        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(key, out var hit) && DateTimeOffset.UtcNow - hit.At < CacheDuration)
                {
                    var cached = Clone(hit.Result);
                    cached.FromCache = true;
                    RefreshAges(cached);
                    return cached;
                }
            }

            var now = DateTimeOffset.UtcNow;
            if (_searchBlockedUntil > now || _fetchBlockedUntil > now)
            {
                var until = _searchBlockedUntil > _fetchBlockedUntil ? _searchBlockedUntil : _fetchBlockedUntil;
                int secs = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
                return Fail(league, rateLimited: true, $"Trade2 rate limit reached. Try again in {FormatSeconds(secs)}.");
            }

            string queryJson = BuildQueryJson(item);
            string searchUrl = $"{BaseUrl}/api/trade2/search/poe2/{Uri.EscapeDataString(league)}";

            using var searchReq = new HttpRequestMessage(HttpMethod.Post, searchUrl)
            {
                Content = new StringContent(queryJson, Encoding.UTF8, "application/json")
            };
            using var searchResp = await _http.SendAsync(searchReq, ct).ConfigureAwait(false);
            ApplyRateLimitHeaders(searchResp, isSearch: true);

            if (!searchResp.IsSuccessStatusCode)
            {
                return HttpFailure(league, searchResp);
            }

            string searchBody = await searchResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsedSearch = ParseSearchResponse(searchBody);
            if (parsedSearch.Error != null)
            {
                return Fail(league, false, $"Trade2 search error: {parsedSearch.Error}");
            }

            var result = new Trade2SearchResult
            {
                Success = true,
                Total = parsedSearch.Total,
                QueryId = parsedSearch.QueryId,
                StatusLabel = "Instant Buyout and In Person",
                TradeUrl = string.IsNullOrEmpty(parsedSearch.QueryId)
                    ? $"{BaseUrl}/trade2/search/poe2/{Uri.EscapeDataString(league)}"
                    : BuildTradeUrl(league, parsedSearch.QueryId)
            };

            var ids = parsedSearch.Ids.Take(FetchCount).ToList();
            if (ids.Count > 0)
            {
                if (_fetchBlockedUntil > DateTimeOffset.UtcNow)
                {
                    int secs = Math.Max(1, (int)Math.Ceiling((_fetchBlockedUntil - DateTimeOffset.UtcNow).TotalSeconds));
                    return Fail(league, true, $"Trade2 rate limit reached. Try again in {FormatSeconds(secs)}.", result.TradeUrl);
                }

                string fetchUrl = $"{BaseUrl}/api/trade2/fetch/{string.Join(",", ids)}?query={Uri.EscapeDataString(parsedSearch.QueryId)}&realm=poe2";
                using var fetchResp = await _http.GetAsync(fetchUrl, ct).ConfigureAwait(false);
                ApplyRateLimitHeaders(fetchResp, isSearch: false);
                if (!fetchResp.IsSuccessStatusCode)
                {
                    return HttpFailure(league, fetchResp, result.TradeUrl);
                }

                string fetchBody = await fetchResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                result.Listings = ParseFetchResponse(fetchBody, DateTimeOffset.UtcNow);
            }

            Summarize(result, divineToExalted, divineToChaos);

            lock (_gate)
            {
                _cache[key] = (DateTimeOffset.UtcNow, Clone(result));
                if (_cache.Count > 200)
                {
                    foreach (var old in _cache.Where(kv => DateTimeOffset.UtcNow - kv.Value.At >= CacheDuration).Select(kv => kv.Key).ToList())
                        _cache.Remove(old);
                }
            }
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail(league, false, "Trade2 check timed out. Try again in a moment.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            return Fail(league, false, $"Could not reach Trade2 ({ex.Message}).");
        }
        catch (Exception ex)
        {
            return Fail(league, false, $"Trade2 check failed ({ex.Message}).");
        }
        finally
        {
            _serial.Release();
        }
    }

    private Trade2SearchResult HttpFailure(string league, HttpResponseMessage resp, string tradeUrl = "")
    {
        int code = (int)resp.StatusCode;
        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            int wait = 60;
            if (resp.Headers.RetryAfter?.Delta is TimeSpan d) wait = (int)Math.Ceiling(d.TotalSeconds);
            else if (resp.Headers.RetryAfter?.Date is DateTimeOffset dto) wait = (int)Math.Ceiling((dto - DateTimeOffset.UtcNow).TotalSeconds);
            wait = Math.Max(5, wait);
            var until = DateTimeOffset.UtcNow.AddSeconds(wait);
            if (until > _searchBlockedUntil) _searchBlockedUntil = until;
            return Fail(league, true, $"Trade2 rate limit reached (HTTP 429). Try again in {FormatSeconds(wait)}.", tradeUrl);
        }
        if (resp.StatusCode == HttpStatusCode.Forbidden)
        {
            var r = Fail(league, false, "Trade2 blocked this request (HTTP 403). Use the Web button to open the search in your browser.", tradeUrl);
            r.Blocked = true;
            return r;
        }
        if (code == 400)
        {
            return Fail(league, false, "Trade2 did not recognize this item search (HTTP 400).", tradeUrl);
        }
        return Fail(league, false, $"Trade2 returned HTTP {code}. Try again later.", tradeUrl);
    }

    private static Trade2SearchResult Fail(string league, bool rateLimited, string message, string tradeUrl = "") => new()
    {
        Success = false,
        RateLimited = rateLimited,
        Message = message,
        SummaryText = message,
        TradeUrl = string.IsNullOrEmpty(tradeUrl) ? $"{BaseUrl}/trade2/search/poe2/{Uri.EscapeDataString(league)}" : tradeUrl
    };

    private static string FormatSeconds(int secs) =>
        secs < 90 ? $"{secs}s" : $"{(int)Math.Ceiling(secs / 60.0)}m";

    // ---------- Rate limits ----------

    /// <summary>
    /// Reads X-Rate-Limit-Ip ("5:10:60,...") and X-Rate-Limit-Ip-State ("4:10:0,...").
    /// If a window is at its maximum, or a restriction is active, pauses requests for that window.
    /// </summary>
    public void ApplyRateLimitHeaders(HttpResponseMessage resp, bool isSearch)
    {
        string? rules = Header(resp, "X-Rate-Limit-Ip");
        string? state = Header(resp, "X-Rate-Limit-Ip-State");
        var until = ComputeBlockedUntil(rules, state, DateTimeOffset.UtcNow);
        if (resp.Headers.RetryAfter?.Delta is TimeSpan ra && ra > TimeSpan.Zero)
        {
            var raUntil = DateTimeOffset.UtcNow.Add(ra);
            if (raUntil > until) until = raUntil;
        }
        if (until <= DateTimeOffset.UtcNow) return;
        if (isSearch)
        {
            if (until > _searchBlockedUntil) _searchBlockedUntil = until;
        }
        else
        {
            if (until > _fetchBlockedUntil) _fetchBlockedUntil = until;
        }
    }

    private static string? Header(HttpResponseMessage resp, string name) =>
        resp.Headers.TryGetValues(name, out var vals) ? vals.FirstOrDefault() : null;

    public static DateTimeOffset ComputeBlockedUntil(string? rules, string? state, DateTimeOffset now)
    {
        var result = DateTimeOffset.MinValue;
        if (string.IsNullOrWhiteSpace(rules) || string.IsNullOrWhiteSpace(state)) return result;

        var ruleParts = rules.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var stateParts = state.Split(',', StringSplitOptions.RemoveEmptyEntries);
        int n = Math.Min(ruleParts.Length, stateParts.Length);
        for (int i = 0; i < n; i++)
        {
            var r = ParseTriple(ruleParts[i]);
            var s = ParseTriple(stateParts[i]);
            if (r == null || s == null) continue;
            var (maxHits, period, penalty) = r.Value;
            var (hits, _, restricted) = s.Value;

            DateTimeOffset until = DateTimeOffset.MinValue;
            if (restricted > 0) until = now.AddSeconds(restricted);
            else if (hits >= maxHits) until = now.AddSeconds(Math.Max(1, penalty > 0 ? Math.Min(penalty, period) : period));

            if (until > result) result = until;
        }
        return result;
    }

    private static (int A, int B, int C)? ParseTriple(string s)
    {
        var p = s.Trim().Split(':');
        if (p.Length < 3) return null;
        if (int.TryParse(p[0], out int a) && int.TryParse(p[1], out int b) && int.TryParse(p[2], out int c)) return (a, b, c);
        return null;
    }

    // ---------- Parsing ----------

    public static (string QueryId, int Total, List<string> Ids, string? Error) ParseSearchResponse(string json)
    {
        var ids = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
            {
                string msg = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m)
                    ? m.GetString() ?? "unknown"
                    : err.ToString();
                return (string.Empty, 0, ids, msg);
            }
            string id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            int total = root.TryGetProperty("total", out var t) && t.TryGetInt32(out int tv) ? tv : 0;
            if (root.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in res.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.String)
                    {
                        var s = e.GetString();
                        if (!string.IsNullOrEmpty(s)) ids.Add(s);
                    }
                }
            }
            if (total == 0 && ids.Count > 0) total = ids.Count;
            return (id, total, ids, null);
        }
        catch (JsonException)
        {
            return (string.Empty, 0, ids, "invalid JSON");
        }
    }

    public static List<Trade2Listing> ParseFetchResponse(string json, DateTimeOffset now)
    {
        var list = new List<Trade2Listing>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in res.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (!e.TryGetProperty("listing", out var listing) || listing.ValueKind != JsonValueKind.Object) continue;
                if (!listing.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Object) continue;
                if (!price.TryGetProperty("amount", out var amtEl) || !amtEl.TryGetDouble(out double amount) || amount <= 0) continue;
                string currency = price.TryGetProperty("currency", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                string type = price.TryGetProperty("type", out var pt) ? pt.GetString() ?? string.Empty : string.Empty;
                DateTimeOffset? indexed = null;
                if (listing.TryGetProperty("indexed", out var ix) && ix.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(ix.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                {
                    indexed = parsed.ToUniversalTime();
                }
                list.Add(new Trade2Listing
                {
                    Amount = amount,
                    Currency = currency,
                    PriceType = type,
                    IndexedUtc = indexed,
                    AgeText = FormatAge(indexed, now)
                });
            }
        }
        catch (JsonException)
        {
        }
        return list;
    }

    public static string FormatAge(DateTimeOffset? indexed, DateTimeOffset now)
    {
        if (indexed == null) return string.Empty;
        var span = now - indexed.Value;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}m ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}h ago";
        return $"{(int)span.TotalDays}d ago";
    }

    public static string CurrencyDisplayName(string currency) => currency switch
    {
        "exalted" => "exalted",
        "divine" => "divine",
        "chaos" => "chaos",
        "regal" => "regal",
        "annul" => "annulment",
        "vaal" => "vaal",
        "alch" => "alchemy",
        "chance" => "chance",
        "mirror" => "mirror",
        _ => string.IsNullOrWhiteSpace(currency) ? "?" : currency.Replace('-', ' ')
    };

    public static double? ToExalted(double amount, string currency, double divineToExalted, double divineToChaos)
    {
        if (divineToExalted <= 0) divineToExalted = 300.0;
        return currency switch
        {
            "exalted" => amount,
            "divine" => amount * divineToExalted,
            "chaos" => divineToChaos > 0 ? amount * divineToExalted / divineToChaos : null,
            _ => null
        };
    }

    public static string FormatExaltedShort(double exalted, double divineToExalted)
    {
        if (divineToExalted > 0 && exalted >= divineToExalted)
        {
            double div = exalted / divineToExalted;
            return $"{(div >= 10 ? Math.Round(div) : Math.Round(div, 1)).ToString("0.#", CultureInfo.InvariantCulture)} div";
        }
        return $"{Math.Max(0.1, Math.Round(exalted, 1)).ToString("0.#", CultureInfo.InvariantCulture)} ex";
    }

    public static void Summarize(Trade2SearchResult result, double divineToExalted, double divineToChaos)
    {
        foreach (var l in result.Listings)
        {
            l.ExaltedValue = ToExalted(l.Amount, l.Currency, divineToExalted, divineToChaos);
            string amt = l.Amount.ToString(l.Amount % 1 == 0 ? "0" : "0.##", CultureInfo.InvariantCulture);
            l.DisplayText = $"{amt} {CurrencyDisplayName(l.Currency)}" + (string.IsNullOrEmpty(l.AgeText) ? "" : $"  ({l.AgeText})");
        }

        var converted = result.Listings.Where(l => l.ExaltedValue is > 0).Select(l => l.ExaltedValue!.Value).OrderBy(v => v).ToList();
        if (converted.Count > 0)
        {
            result.LowestExalted = converted[0];
            int mid = converted.Count / 2;
            result.MedianExalted = converted.Count % 2 == 1 ? converted[mid] : (converted[mid - 1] + converted[mid]) / 2.0;
            result.LowestText = FormatExaltedShort(result.LowestExalted.Value, divineToExalted);
            result.MedianText = FormatExaltedShort(result.MedianExalted.Value, divineToExalted);

            // Fast sell: about 92% of the median of the fetched listings. The median resists bait listings priced far below market.
            double fast = result.MedianExalted.Value * PriceEvaluator.FastSellDiscountFactor;
            result.SuggestedBuyoutNote = PriceEvaluator.FormatBuyoutNote(divineToExalted > 0 ? fast / divineToExalted : 0, fast);
        }
        else if (result.Listings.Count > 0)
        {
            var first = result.Listings[0];
            result.LowestText = $"{first.Amount.ToString("0.##", CultureInfo.InvariantCulture)} {CurrencyDisplayName(first.Currency)}";
        }

        if (result.Total == 0)
        {
            result.SummaryText = "No live Trade2 listings found for this item.";
        }
        else
        {
            var parts = new List<string> { $"{result.Total.ToString("N0", CultureInfo.InvariantCulture)} listed" };
            if (!string.IsNullOrEmpty(result.LowestText)) parts.Add($"Low: {result.LowestText}");
            if (!string.IsNullOrEmpty(result.MedianText)) parts.Add($"Median: {result.MedianText}");
            result.SummaryText = string.Join("  |  ", parts);
        }

        if (result.Listings.Count > DisplayCount)
        {
            result.Listings = result.Listings.Take(DisplayCount).ToList();
        }
    }

    private static void RefreshAges(Trade2SearchResult r)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var l in r.Listings)
        {
            l.AgeText = FormatAge(l.IndexedUtc, now);
            string amt = l.Amount.ToString(l.Amount % 1 == 0 ? "0" : "0.##", CultureInfo.InvariantCulture);
            l.DisplayText = $"{amt} {CurrencyDisplayName(l.Currency)}" + (string.IsNullOrEmpty(l.AgeText) ? "" : $"  ({l.AgeText})");
        }
    }

    private static Trade2SearchResult Clone(Trade2SearchResult r) => new()
    {
        Success = r.Success,
        FromCache = r.FromCache,
        RateLimited = r.RateLimited,
        Blocked = r.Blocked,
        StatusLabel = r.StatusLabel,
        Total = r.Total,
        QueryId = r.QueryId,
        TradeUrl = r.TradeUrl,
        Listings = r.Listings.Select(l => new Trade2Listing
        {
            Amount = l.Amount,
            Currency = l.Currency,
            PriceType = l.PriceType,
            IndexedUtc = l.IndexedUtc,
            AgeText = l.AgeText,
            ExaltedValue = l.ExaltedValue,
            DisplayText = l.DisplayText
        }).ToList(),
        LowestExalted = r.LowestExalted,
        MedianExalted = r.MedianExalted,
        LowestText = r.LowestText,
        MedianText = r.MedianText,
        SuggestedBuyoutNote = r.SuggestedBuyoutNote,
        SummaryText = r.SummaryText,
        Message = r.Message
    };

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
        _serial.Dispose();
    }
}
