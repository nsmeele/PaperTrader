using System.Text.Json;
using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <param name="Reference">Price the daily change is measured against.</param>
public sealed record PriceUpdate(Quote Quote, decimal? Reference);

/// <summary>The price at one moment.</summary>
public readonly record struct PricePoint(DateTimeOffset Time, double Price);

/// <summary>Unofficial Yahoo Finance endpoint; needs no key, but may change without notice.</summary>
public sealed class YahooClient(HttpClient http, TimeProvider clock)
{
    public async Task<IReadOnlyList<Candle>> GetHistoryAsync(string symbol, CancellationToken ct)
    {
        using var json = await GetAsync(symbol, "10y", "1d", ct);
        return ParseHistory(json.RootElement, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
    }

    /// <param name="range">Yahoo keeps hourly prices for 730 days.</param>
    public async Task<IReadOnlyList<Candle>> GetHoursAsync(string symbol, string range, CancellationToken ct)
    {
        using var json = await GetAsync(symbol, range, "1h", ct);
        return ParseHours(json.RootElement, clock.GetUtcNow());
    }

    /// <summary>The price every five minutes: the past 24 hours for crypto, the last trading day for the rest.</summary>
    public async Task<IReadOnlyList<PricePoint>> GetDayAsync(Instrument instrument, CancellationToken ct)
    {
        // Five days, so there is also a trading day in it after a long weekend.
        using var json = await GetAsync(instrument.Symbol, "5d", "5m", ct);
        return ParseDay(json.RootElement, instrument.IsCrypto);
    }

    public async Task<PriceUpdate> GetQuoteAsync(string symbol, CancellationToken ct)
    {
        using var json = await GetAsync(symbol, "1d", "1d", ct);
        return ParseQuote(json.RootElement, symbol);
    }

    private async Task<JsonDocument> GetAsync(string symbol, string range, string interval, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(
            $"v8/finance/chart/{Uri.EscapeDataString(symbol)}?range={range}&interval={interval}", ct);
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

    /// <summary>Returns only completed hours. Quotes can lag fifteen minutes, so an hour counts as completed after that.</summary>
    public static IReadOnlyList<Candle> ParseHours(JsonElement root, DateTimeOffset now)
    {
        var result = Result(root);
        if (!result.TryGetProperty("timestamp", out var stamps)) return [];
        var offset = result.GetProperty("meta").GetProperty("gmtoffset").GetInt64();
        var quote = result.GetProperty("indicators").GetProperty("quote")[0];
        var (open, high, low, close) = (quote.GetProperty("open"), quote.GetProperty("high"), quote.GetProperty("low"), quote.GetProperty("close"));

        var hours = new SortedDictionary<DateTimeOffset, Candle>();
        var i = -1;
        foreach (var stamp in stamps.EnumerateArray())
        {
            i++;
            var start = DateTimeOffset.FromUnixTimeSeconds(stamp.GetInt64());
            if (start.AddMinutes(75) > now) continue;
            if (Number(open, i) is not { } o || Number(high, i) is not { } h || Number(low, i) is not { } l || Number(close, i) is not { } c) continue;
            hours[start] = new Candle(DateOnly.FromDateTime(start.AddSeconds(offset).UtcDateTime), o, h, l, c) { Hour = start };
        }
        return [.. hours.Values];
    }

    /// <param name="allHours">Trades day and night, so a day is the past 24 hours instead of the last trading day.</param>
    public static IReadOnlyList<PricePoint> ParseDay(JsonElement root, bool allHours)
    {
        var result = Result(root);
        if (!result.TryGetProperty("timestamp", out var stamps)) return [];
        var offset = TimeSpan.FromSeconds(result.GetProperty("meta").GetProperty("gmtoffset").GetInt64());
        var open = result.GetProperty("indicators").GetProperty("quote")[0].GetProperty("open");

        // The opening price belongs to the time stamp itself; the closing price is from five minutes later.
        var points = new List<PricePoint>();
        var i = -1;
        foreach (var stamp in stamps.EnumerateArray())
        {
            i++;
            if (Number(open, i) is { } price) points.Add(new PricePoint(DateTimeOffset.FromUnixTimeSeconds(stamp.GetInt64()).ToOffset(offset), price));
        }
        if (points.Count == 0) return [];
        var last = points[^1].Time;
        return [.. points.Where(p => allHours ? p.Time >= last.AddDays(-1) : p.Time.Date == last.Date)];
    }

    private static JsonElement Result(JsonElement root) => root.GetProperty("chart").GetProperty("result")[0];

    private static double? Number(JsonElement array, int index) =>
        array[index].ValueKind == JsonValueKind.Number && array[index].GetDouble() is > 0 and var v ? v : null;
}
