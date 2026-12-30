using System.Collections.Concurrent;
using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <summary>In-memory cache of daily and hourly candles, shared by the bots and the backtest page.</summary>
public sealed class HistoryStore(IHistoryProvider provider, TimeProvider clock, ILogger<HistoryStore> log) : IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(55);

    private sealed record Entry(DateTimeOffset Fetched, IReadOnlyList<Candle> Candles);
    private readonly ConcurrentDictionary<(string Symbol, bool Hourly), Entry> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<IReadOnlyList<Candle>> GetAsync(string symbol, CancellationToken ct) =>
        GetAsync((symbol, false), () => provider.GetHistoryAsync(symbol, ct), ct);

    /// <summary>All hours there are, about two years.</summary>
    public Task<IReadOnlyList<Candle>> GetHoursAsync(string symbol, CancellationToken ct) =>
        GetAsync((symbol, true), () => provider.GetHoursAsync(symbol, all: true, ct), ct);

    private async Task<IReadOnlyList<Candle>> GetAsync((string Symbol, bool Hourly) key, Func<Task<IReadOnlyList<Candle>>> fetch, CancellationToken ct)
    {
        if (Fresh(key) is { } hit) return hit;
        await _gate.WaitAsync(ct);
        try
        {
            if (Fresh(key) is { } filledMeanwhile) return filledMeanwhile;
            var candles = await fetch();
            _cache[key] = new Entry(clock.GetUtcNow(), candles);
            return candles;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && _cache.TryGetValue(key, out _))
        {
            log.UsingOlderHistory(e, key.Symbol);
            return _cache[key].Candles;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private IReadOnlyList<Candle>? Fresh((string, bool) key) =>
        _cache.TryGetValue(key, out var e) && clock.GetUtcNow() - e.Fetched < MaxAge ? e.Candles : null;
}
