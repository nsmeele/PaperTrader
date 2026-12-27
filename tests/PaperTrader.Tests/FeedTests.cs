using System.Text;
using System.Text.Json;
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
    public void Strategy_names_are_unique_because_bots_are_stored_by_name()
    {
        var variants = StrategyCatalog.All.SelectMany(f => f.Variants.Append(f.Default)).Distinct().ToList();
        Assert.Equal(variants.Count, variants.Select(v => v.Name).Distinct().Count());
        Assert.All(variants, v => Assert.Equal(v, StrategyCatalog.Find(v.Name)));
    }
}
