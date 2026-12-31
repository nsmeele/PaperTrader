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
    public void Yahoo_hours_leave_out_gaps_and_the_hour_that_is_not_complete()
    {
        // 08:00, 09:00, 10:00 and 11:00 UTC; at 12:10 quotes from before 12:00 can still be on their way.
        using var json = JsonDocument.Parse("""
            {"chart":{"result":[{"meta":{"gmtoffset":3600},"timestamp":[1767254400,1767258000,1767261600,1767265200],
            "indicators":{"quote":[{"open":[1,null,3,4],"high":[1,null,3,4],"low":[1,null,3,4],"close":[1,null,3,4]}]}}]}}
            """);
        var hours = YahooClient.ParseHours(json.RootElement, new DateTimeOffset(2026, 1, 1, 12, 10, 0, TimeSpan.Zero));
        Assert.Equal([1, 3], hours.Select(h => h.Close));
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), hours[^1].Hour);
    }

    [Theory]
    [InlineData(false, new double[] { 3, 5 })]
    [InlineData(true, new double[] { 2, 3, 5 })]
    public void A_day_is_the_last_trading_day_or_the_past_24_hours(bool allHours, double[] expected)
    {
        // 1 January 2026 at 08:00 and 16:00 UTC, 2 January at 08:00, 08:05 and 08:10.
        using var json = JsonDocument.Parse("""
            {"chart":{"result":[{"meta":{"gmtoffset":3600},"timestamp":[1767254400,1767283200,1767340800,1767341100,1767341400],
            "indicators":{"quote":[{"open":[1,2,3,null,5]}]}}]}}
            """);
        var day = YahooClient.ParseDay(json.RootElement, allHours);
        Assert.Equal(expected, day.Select(p => p.Price));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 8, 10, 0, TimeSpan.Zero), day[^1].Time);
    }

    [Fact]
    public void Coinbase_ticker_is_parsed_and_heartbeats_are_ignored()
    {
        var update = CoinbasePrices.Parse(Encoding.UTF8.GetBytes(
            """{"type":"ticker","product_id":"BTC-EUR","price":"46144.06","open_24h":"46658.65","time":"2026-12-27T00:17:26.761908Z"}"""));
        Assert.Equal(46144.06m, update!.Quote.Price);
        Assert.Equal(46658.65m, update.Reference);
        Assert.Null(CoinbasePrices.Parse(Encoding.UTF8.GetBytes("""{"type":"heartbeat","product_id":"BTC-EUR"}""")));
    }

    [Fact]
    public void Coinbase_errors_are_not_ignored()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            CoinbasePrices.Parse(Encoding.UTF8.GetBytes("""{"type":"error","message":"Failed to subscribe"}""")));
        Assert.Equal("Failed to subscribe", error.Message);
    }

    [Theory]
    [InlineData(""","chartPreviousClose":98.5""", 98.5)]
    [InlineData("", null)]
    public void Yahoo_quote_is_parsed_with_or_without_a_previous_close(string previous, double? reference)
    {
        using var json = JsonDocument.Parse(
            """{"spark":{"result":[{"symbol":"ASML.AS","response":[{"meta":{"regularMarketPrice":101.25,"regularMarketTime":1767254400""" + previous + "}}]}]}}");
        var update = Assert.Single(YahooClient.ParseQuotes(json.RootElement));
        Assert.Equal(new Quote("ASML.AS", 101.25m, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero)), update.Quote);
        Assert.Equal((decimal?)reference, update.Reference);
    }

    [Fact]
    public void Yahoo_instruments_without_a_price_do_not_stop_the_rest()
    {
        using var json = JsonDocument.Parse("""
            {"spark":{"result":[
            {"symbol":"AD.AS"},
            {"symbol":"KPN.AS","response":[]},
            {"symbol":"INGA.AS","response":[{"meta":{"regularMarketPrice":null,"regularMarketTime":1767254400}}]},
            {"symbol":"ASML.AS","response":[{"meta":{"regularMarketPrice":101.25,"regularMarketTime":1767254400}}]}]}}
            """);
        Assert.Equal("ASML.AS", Assert.Single(YahooClient.ParseQuotes(json.RootElement)).Quote.Symbol);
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
