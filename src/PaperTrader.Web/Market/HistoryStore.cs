using System.Collections.Concurrent;
using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <summary>In-memory cache of daily candles, shared by the bots and the backtest page.</summary>
public sealed class HistoryStore(YahooClient yahoo, TimeProvider clock, ILogger<HistoryStore> log)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(55);

    private sealed record Entry(DateTimeOffset Fetched, IReadOnlyList<Candle> Candles);
    private readonly ConcurrentDictionary<string, Entry> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<Candle>> GetAsync(string symbol, CancellationToken ct)
    {
        if (Fresh(symbol) is { } hit) return hit;
        await _gate.WaitAsync(ct);
        try
        {
            if (Fresh(symbol) is { } filledMeanwhile) return filledMeanwhile;
            var candles = await yahoo.GetHistoryAsync(symbol, ct);
            _cache[symbol] = new Entry(clock.GetUtcNow(), candles);
            return candles;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && _cache.TryGetValue(symbol, out _))
        {
            log.LogWarning(e, "Refreshing history for {Symbol} failed; using the older copy", symbol);
            return _cache[symbol].Candles;
        }
        finally
        {
            _gate.Release();
        }
    }

    private IReadOnlyList<Candle>? Fresh(string symbol) =>
        _cache.TryGetValue(symbol, out var e) && clock.GetUtcNow() - e.Fetched < MaxAge ? e.Candles : null;
}
