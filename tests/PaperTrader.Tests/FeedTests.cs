using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Tests;

public class FeedTests
{
    [Fact]
    public void Yahoo_history_is_adjusted_and_skips_gaps_and_the_current_day()
    {
        // 1, 2 and 3 January 2026, 08:00 UTC.
        using var json = JsonDocument.Parse("""
            {"chart":{"result":[{"meta":{"gmtoffset":3600},"timestamp":[1767254400,1767340800,1767427200],
            "indicators":{"quote":[{"open":[100,null,50],"high":[120,null,50],"low":[80,null,50],"close":[100,null,50]}],
            "adjclose":[{"adjclose":[50,null,50]}]}}]}}
            """);
        var candles = YahooClient.ParseHistory(json.RootElement, new DateOnly(2026, 1, 3));
        Assert.Equal([new Candle(new DateOnly(2026, 1, 1), 50, 60, 40, 50)], candles);
    }

    [Fact]
    public void Coinbase_ticker_is_parsed_and_heartbeats_are_ignored()
    {
        var update = CoinbaseFeed.Parse(Encoding.UTF8.GetBytes(
            """{"type":"ticker","product_id":"BTC-EUR","price":"46144.06","open_24h":"46658.65","time":"2026-12-27T00:17:26.761908Z"}"""));
        Assert.Equal(46144.06m, update!.Quote.Price);
        Assert.Equal(46658.65m, update.Reference);
        Assert.Null(CoinbaseFeed.Parse(Encoding.UTF8.GetBytes("""{"type":"heartbeat","product_id":"BTC-EUR"}""")));
    }

    [Fact]
    public void Coinbase_errors_are_not_ignored()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            CoinbaseFeed.Parse(Encoding.UTF8.GetBytes("""{"type":"error","message":"Failed to subscribe"}""")));
        Assert.Equal("Failed to subscribe", error.Message);
    }

    [Theory]
    [InlineData(""","chartPreviousClose":98.5""", 98.5)]
    [InlineData("", null)]
    public void Yahoo_quote_is_parsed_with_or_without_a_previous_close(string previous, double? reference)
    {
        using var json = JsonDocument.Parse(
            """{"chart":{"result":[{"meta":{"regularMarketPrice":101.25,"regularMarketTime":1767254400""" + previous + "}}]}}");
        var update = YahooClient.ParseQuote(json.RootElement, "ASML.AS");
        Assert.Equal(new Quote("ASML.AS", 101.25m, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero)), update.Quote);
        Assert.Equal((decimal?)reference, update.Reference);
    }

    private sealed class FakeYahoo : HttpMessageHandler
    {
        public int Requests;
        public bool Down;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(Down ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : new HttpResponseMessage
            {
                Content = new StringContent("""
                    {"chart":{"result":[{"meta":{"gmtoffset":0},"timestamp":[1767254400],
                    "indicators":{"quote":[{"open":[100],"high":[100],"low":[100],"close":[100]}],"adjclose":[{"adjclose":[100]}]}}]}}
                    """),
            });
        }
    }

    [Fact]
    public async Task History_is_cached_refreshed_and_kept_when_yahoo_is_down()
    {
        var clock = new Clock();
        using var yahoo = new FakeYahoo();
        using var http = new HttpClient(yahoo) { BaseAddress = new Uri("https://yahoo.test/") };
        var store = new HistoryStore(new YahooClient(http, clock), clock, NullLogger<HistoryStore>.Instance);

        Assert.Single(await store.GetAsync("ASML.AS", default));
        await store.GetAsync("ASML.AS", default);
        Assert.Equal(1, yahoo.Requests);

        clock.Now += TimeSpan.FromHours(1);
        await store.GetAsync("ASML.AS", default);
        Assert.Equal(2, yahoo.Requests);

        clock.Now += TimeSpan.FromHours(1);
        yahoo.Down = true;
        Assert.Single(await store.GetAsync("ASML.AS", default));
        Assert.Equal(3, yahoo.Requests);
        await Assert.ThrowsAsync<HttpRequestException>(() => store.GetAsync("INGA.AS", default));
    }

    [Fact]
    public void Strategy_names_are_unique_because_bots_are_stored_by_name()
    {
        var variants = StrategyCatalog.All.SelectMany(f => f.Variants.Append(f.Default)).Distinct().ToList();
        Assert.Equal(variants.Count, variants.Select(v => v.Name).Distinct().Count());
        Assert.All(variants, v => Assert.Equal(v, StrategyCatalog.Find(v.Name)));
    }
}
