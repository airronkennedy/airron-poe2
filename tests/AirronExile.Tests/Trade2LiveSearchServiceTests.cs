using System.Net;
using System.Text;
using System.Text.Json;
using AirronExile.Core.Models;
using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public sealed class Trade2LiveSearchServiceTests
{
    private static JsonElement Query(string json) => JsonDocument.Parse(json).RootElement.GetProperty("query");

    [Fact]
    public void UniqueQueryUsesNameAndType()
    {
        var item = new ParsedPoe2Item { Rarity = ItemRarity.Unique, Name = "Headhunter", BaseType = "Heavy Belt" };
        var q = Query(Trade2LiveSearchService.BuildQueryJson(item));
        Assert.Equal("Headhunter", q.GetProperty("name").GetString());
        Assert.Equal("Heavy Belt", q.GetProperty("type").GetString());
        Assert.Equal("available", q.GetProperty("status").GetProperty("option").GetString());
        Assert.Contains("\"price\":\"asc\"", Trade2LiveSearchService.BuildQueryJson(item));
    }

    [Fact]
    public void UnidentifiedUniqueQueryUsesTypeRarityAndIdentified()
    {
        var item = new ParsedPoe2Item { Rarity = ItemRarity.Unique, Name = "Heavy Belt", BaseType = "Heavy Belt", IsUnidentified = true };
        var q = Query(Trade2LiveSearchService.BuildQueryJson(item));
        Assert.False(q.TryGetProperty("name", out _));
        var f = q.GetProperty("filters");
        Assert.Equal("unique", f.GetProperty("type_filters").GetProperty("filters").GetProperty("rarity").GetProperty("option").GetString());
        Assert.Equal("false", f.GetProperty("misc_filters").GetProperty("filters").GetProperty("identified").GetProperty("option").GetString());
    }

    [Fact]
    public void RareQueryUsesTypeRarityAndHighItemLevel()
    {
        var item = new ParsedPoe2Item { Rarity = ItemRarity.Rare, Name = "Storm Circle", BaseType = "Sapphire Ring", ItemLevel = 83 };
        var filters = Query(Trade2LiveSearchService.BuildQueryJson(item)).GetProperty("filters").GetProperty("type_filters").GetProperty("filters");
        Assert.Equal("rare", filters.GetProperty("rarity").GetProperty("option").GetString());
        Assert.Equal(80, filters.GetProperty("ilvl").GetProperty("min").GetInt32());

        var low = new ParsedPoe2Item { Rarity = ItemRarity.Rare, BaseType = "Sapphire Ring", ItemLevel = 40 };
        var lowFilters = Query(Trade2LiveSearchService.BuildQueryJson(low)).GetProperty("filters").GetProperty("type_filters").GetProperty("filters");
        Assert.False(lowFilters.TryGetProperty("ilvl", out _));
    }

    [Fact]
    public void WaystoneAndGemQueriesAddTierAndLevelFilters()
    {
        var ws = new ParsedPoe2Item { Rarity = ItemRarity.Rare, BaseType = "Waystone (Tier 15)", WaystoneTier = 15 };
        var wsFilters = Query(Trade2LiveSearchService.BuildQueryJson(ws)).GetProperty("filters");
        Assert.Equal(15, wsFilters.GetProperty("map_filters").GetProperty("filters").GetProperty("map_tier").GetProperty("min").GetInt32());
        Assert.False(wsFilters.TryGetProperty("type_filters", out _));

        var gem = new ParsedPoe2Item { Rarity = ItemRarity.Gem, BaseType = "Uncut Skill Gem (Level 19)", GemLevel = 19 };
        var gemFilters = Query(Trade2LiveSearchService.BuildQueryJson(gem)).GetProperty("filters");
        Assert.Equal(19, gemFilters.GetProperty("misc_filters").GetProperty("filters").GetProperty("gem_level").GetProperty("min").GetInt32());
    }

    [Fact]
    public void CurrencyQueryUsesTypeOnly()
    {
        var item = new ParsedPoe2Item { Rarity = ItemRarity.Currency, Name = "Divine Orb", BaseType = "Divine Orb", ItemClass = "Stackable Currency" };
        var q = Query(Trade2LiveSearchService.BuildQueryJson(item));
        Assert.Equal("Divine Orb", q.GetProperty("type").GetString());
        Assert.False(q.TryGetProperty("filters", out _));
    }

    [Fact]
    public void ParsesSearchAndFetchResponses()
    {
        var search = Trade2LiveSearchService.ParseSearchResponse(
            "{\"id\":\"abc123\",\"complexity\":6,\"result\":[\"id1\",\"id2\",\"id3\"],\"total\":42}");
        Assert.Null(search.Error);
        Assert.Equal("abc123", search.QueryId);
        Assert.Equal(42, search.Total);
        Assert.Equal(3, search.Ids.Count);

        var err = Trade2LiveSearchService.ParseSearchResponse("{\"error\":{\"code\":2,\"message\":\"Unknown item base type\"}}");
        Assert.Equal("Unknown item base type", err.Error);

        var now = new DateTimeOffset(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);
        var listings = Trade2LiveSearchService.ParseFetchResponse(
            "{\"result\":[" +
            "{\"listing\":{\"indexed\":\"2026-12-21T19:57:00Z\",\"price\":{\"type\":\"~b/o\",\"amount\":5,\"currency\":\"exalted\"}}}," +
            "{\"listing\":{\"indexed\":\"2026-12-21T18:30:00Z\",\"price\":{\"type\":\"~b/o\",\"amount\":8,\"currency\":\"exalted\"}}}," +
            "{\"listing\":{\"indexed\":\"2026-12-21T19:00:00Z\"}}," +
            "null]}", now);
        Assert.Equal(2, listings.Count);
        Assert.Equal(5, listings[0].Amount);
        Assert.Equal("exalted", listings[0].Currency);
        Assert.Equal("3m ago", listings[0].AgeText);
        Assert.Equal("1h ago", listings[1].AgeText);
    }

    [Fact]
    public void SummarizeComputesLowMedianAndFastSellNote()
    {
        var result = new Trade2SearchResult
        {
            Success = true,
            Total = 42,
            Listings = new List<Trade2Listing>
            {
                new() { Amount = 5, Currency = "exalted" },
                new() { Amount = 8, Currency = "exalted" },
                new() { Amount = 9, Currency = "exalted" },
            }
        };
        Trade2LiveSearchService.Summarize(result, 300, 22);
        Assert.Equal(5, result.LowestExalted);
        Assert.Equal(8, result.MedianExalted);
        Assert.Equal("42 listed  |  Low: 5 ex  |  Median: 8 ex", result.SummaryText);
        Assert.StartsWith("~b/o ", result.SuggestedBuyoutNote);
    }

    [Fact]
    public void RateLimitStatePausesWhenWindowIsFull()
    {
        var now = DateTimeOffset.UtcNow;
        var free = Trade2LiveSearchService.ComputeBlockedUntil("5:10:60,15:60:300", "1:10:0,2:60:0", now);
        Assert.Equal(DateTimeOffset.MinValue, free);

        var full = Trade2LiveSearchService.ComputeBlockedUntil("5:10:60,15:60:300", "5:10:0,2:60:0", now);
        Assert.True(full > now);

        var restricted = Trade2LiveSearchService.ComputeBlockedUntil("5:10:60", "6:10:45", now);
        Assert.InRange((restricted - now).TotalSeconds, 40, 46);
    }

    [Fact]
    public void TradeUrlUsesLeagueAndQueryId()
    {
        Assert.Equal("https://www.pathofexile.com/trade2/search/poe2/Conquerors%20of%20Wraeclast/xyz",
            Trade2LiveSearchService.BuildTradeUrl("Conquerors of Wraeclast", "xyz"));
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public int Calls;
        public HttpStatusCode SearchStatus = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (request.Method == HttpMethod.Post)
            {
                if (SearchStatus != HttpStatusCode.OK)
                {
                    var bad = new HttpResponseMessage(SearchStatus) { Content = new StringContent("{}") };
                    if (SearchStatus == HttpStatusCode.TooManyRequests) bad.Headers.TryAddWithoutValidation("Retry-After", "30");
                    return Task.FromResult(bad);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"id\":\"q1\",\"result\":[\"a\",\"b\"],\"total\":2}", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"result\":[{\"listing\":{\"indexed\":\"2026-12-21T19:57:00Z\",\"price\":{\"type\":\"~b/o\",\"amount\":3,\"currency\":\"divine\"}}},{\"listing\":{\"indexed\":\"2026-12-21T19:50:00Z\",\"price\":{\"type\":\"~b/o\",\"amount\":4,\"currency\":\"divine\"}}}]}", Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task SearchCachesResultsForSameItem()
    {
        var handler = new FakeHandler();
        using var svc = new Trade2LiveSearchService(handler);
        var item = new ParsedPoe2Item { Rarity = ItemRarity.Unique, Name = "Headhunter", BaseType = "Heavy Belt" };

        var first = await svc.SearchAsync(item, "Conquerors of Wraeclast", 300, 22);
        Assert.True(first.Success);
        Assert.Equal(2, first.Total);
        Assert.Equal(2, first.Listings.Count);
        Assert.Equal(900, first.LowestExalted);
        Assert.EndsWith("/trade2/search/poe2/Conquerors%20of%20Wraeclast/q1", first.TradeUrl);
        Assert.Equal(2, handler.Calls);

        var second = await svc.SearchAsync(item, "Conquerors of Wraeclast", 300, 22);
        Assert.True(second.FromCache);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Handles403And429Gracefully()
    {
        var item = new ParsedPoe2Item { Rarity = ItemRarity.Rare, BaseType = "Sapphire Ring" };

        using var blocked = new Trade2LiveSearchService(new FakeHandler { SearchStatus = HttpStatusCode.Forbidden });
        var r403 = await blocked.SearchAsync(item, "Standard", 300, 22);
        Assert.False(r403.Success);
        Assert.True(r403.Blocked);
        Assert.Contains("403", r403.Message);

        using var limited = new Trade2LiveSearchService(new FakeHandler { SearchStatus = HttpStatusCode.TooManyRequests });
        var r429 = await limited.SearchAsync(item, "Standard", 300, 22);
        Assert.False(r429.Success);
        Assert.True(r429.RateLimited);
        Assert.Contains("30s", r429.Message);
    }
}
