using System.Text.Json;
using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <summary>Unofficial Yahoo Finance endpoint; needs no key, but may change without notice.</summary>
public sealed class YahooClient(HttpClient http, TimeProvider clock) : IHistoryProvider
{
    public async Task<IReadOnlyList<Candle>> GetHistoryAsync(string symbol, CancellationToken ct)
    {
        using var json = await GetAsync(symbol, "10y", "1d", ct);
        return ParseHistory(json.RootElement, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
    }

    public async Task<IReadOnlyList<Candle>> GetHoursAsync(string symbol, bool all, CancellationToken ct)
    {
        // Yahoo keeps hourly prices for 730 days.
        using var json = await GetAsync(symbol, all ? "730d" : "3mo", "1h", ct);
        return ParseHours(json.RootElement, clock.GetUtcNow());
    }

    public async Task<IReadOnlyList<PricePoint>> GetDayAsync(Instrument instrument, CancellationToken ct)
    {
        // Five days, so there is also a trading day in it after a long weekend.
        using var json = await GetAsync(instrument.Symbol, "5d", "5m", ct);
        return ParseDay(json.RootElement, instrument.IsCrypto);
    }

    /// <summary>Asks for the prices of all these instruments in one request. An instrument without a usable price is left out.</summary>
    public async Task<IReadOnlyList<PriceUpdate>> GetQuotesAsync(IEnumerable<string> symbols, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"v7/finance/spark?symbols={Uri.EscapeDataString(string.Join(',', symbols))}&range=1d&interval=1d", ct);
        return ParseQuotes(json.RootElement);
    }

    private Task<JsonDocument> GetAsync(string symbol, string range, string interval, CancellationToken ct) =>
        GetJsonAsync($"v8/finance/chart/{Uri.EscapeDataString(symbol)}?range={range}&interval={interval}", ct);

    private async Task<JsonDocument> GetJsonAsync(string path, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(path, ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    public static IReadOnlyList<PriceUpdate> ParseQuotes(JsonElement root)
    {
        var updates = new List<PriceUpdate>();
        foreach (var result in root.GetProperty("spark").GetProperty("result").EnumerateArray())
        {
            if (!result.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array || response.GetArrayLength() == 0 ||
                !response[0].TryGetProperty("meta", out var meta) ||
                Amount(meta, "regularMarketPrice") is not { } price || Amount(meta, "regularMarketTime") is not { } time) continue;
            var quote = new Quote(result.GetProperty("symbol").GetString()!, price, DateTimeOffset.FromUnixTimeSeconds((long)time));
            updates.Add(new PriceUpdate(quote, Amount(meta, "chartPreviousClose")));
        }
        return updates;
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

    private static decimal? Amount(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static double? Number(JsonElement array, int index) =>
        array[index].ValueKind == JsonValueKind.Number && array[index].GetDouble() is > 0 and var v ? v : null;
}
