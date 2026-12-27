using System.Text.Json;
using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <param name="Reference">Price the daily change is measured against.</param>
public sealed record PriceUpdate(Quote Quote, decimal? Reference);

/// <summary>Unofficial Yahoo Finance endpoint; needs no key, but may change without notice.</summary>
public sealed class YahooClient(HttpClient http, TimeProvider clock)
{
    public async Task<IReadOnlyList<Candle>> GetHistoryAsync(string symbol, CancellationToken ct)
    {
        using var json = await GetAsync(symbol, "10y", ct);
        return ParseHistory(json.RootElement, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
    }

    public async Task<PriceUpdate> GetQuoteAsync(string symbol, CancellationToken ct)
    {
        using var json = await GetAsync(symbol, "1d", ct);
        return ParseQuote(json.RootElement, symbol);
    }

    private async Task<JsonDocument> GetAsync(string symbol, string range, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(
            $"v8/finance/chart/{Uri.EscapeDataString(symbol)}?range={range}&interval=1d", ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    public static PriceUpdate ParseQuote(JsonElement root, string symbol)
    {
        var meta = Result(root).GetProperty("meta");
        var time = DateTimeOffset.FromUnixTimeSeconds(meta.GetProperty("regularMarketTime").GetInt64());
        decimal? reference = meta.TryGetProperty("chartPreviousClose", out var p) && p.ValueKind == JsonValueKind.Number
            ? p.GetDecimal() : null;
        return new PriceUpdate(new Quote(symbol, meta.GetProperty("regularMarketPrice").GetDecimal(), time), reference);
    }

    /// <summary>Returns only days before <paramref name="today"/>, adjusted for dividends and splits.</summary>
    public static IReadOnlyList<Candle> ParseHistory(JsonElement root, DateOnly today)
    {
        var result = Result(root);
        var offset = result.GetProperty("meta").GetProperty("gmtoffset").GetInt64();
        var indicators = result.GetProperty("indicators");
        var quote = indicators.GetProperty("quote")[0];
        var open = quote.GetProperty("open");
        var high = quote.GetProperty("high");
        var low = quote.GetProperty("low");
        var close = quote.GetProperty("close");
        var adjusted = indicators.GetProperty("adjclose")[0].GetProperty("adjclose");

        var days = new SortedDictionary<DateOnly, Candle>();
        var i = -1;
        foreach (var stamp in result.GetProperty("timestamp").EnumerateArray())
        {
            i++;
            var date = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(stamp.GetInt64() + offset).UtcDateTime);
            if (date >= today) continue;
            if (Number(open, i) is not { } o || Number(high, i) is not { } h || Number(low, i) is not { } l ||
                Number(close, i) is not { } c || Number(adjusted, i) is not { } a) continue;
            var factor = a / c;
            days[date] = new Candle(date, o * factor, h * factor, l * factor, a);
        }
        return [.. days.Values];
    }

    private static JsonElement Result(JsonElement root) => root.GetProperty("chart").GetProperty("result")[0];

    private static double? Number(JsonElement array, int index) =>
        array[index].ValueKind == JsonValueKind.Number && array[index].GetDouble() is > 0 and var v ? v : null;
}
