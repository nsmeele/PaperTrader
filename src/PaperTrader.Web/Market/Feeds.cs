using PaperTrader.Web.Trading;

namespace PaperTrader.Web.Market;

/// <summary>Fetches something for each instrument in turn, at a fixed interval. One failure doesn't stop the rest.</summary>
public abstract class PollingFeed(string what, TimeSpan interval, IEnumerable<Instrument> instruments, ILogger log) : BackgroundService
{
    protected abstract Task FetchAsync(string symbol, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            foreach (var instrument in instruments)
            {
                try
                {
                    await FetchAsync(instrument.Symbol, ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("No {What} for {Symbol}: {Message}", what, instrument.Symbol, e.Message);
                }
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

/// <summary>Keeps the daily candles behind the bot signals up to date.</summary>
public sealed class HistoryFeed(HistoryStore history, TradingEngine engine, ILogger<HistoryFeed> log)
    : PollingFeed("history", TimeSpan.FromMinutes(10), Instrument.All, log)
{
    protected override async Task FetchAsync(string symbol, CancellationToken ct) =>
        engine.OnCandles(symbol, await history.GetAsync(symbol, ct));
}

/// <summary>Keeps the hourly candles up to date, only for instruments with a bot that decides on them.</summary>
public sealed class HourFeed(IHistoryProvider history, TradingEngine engine, ILogger<HourFeed> log)
    : PollingFeed("hourly prices", TimeSpan.FromMinutes(2), Instrument.All.Where(i => NeedsHours(engine, i)), log)
{
    // Enough for the slowest variant, also for shares that trade eight hours a day.
    protected override async Task FetchAsync(string symbol, CancellationToken ct) =>
        engine.OnCandles(symbol, await history.GetHoursAsync(symbol, all: false, ct));

    private static bool NeedsHours(TradingEngine engine, Instrument instrument) =>
        engine.Snapshot?.Instruments.FirstOrDefault(i => i.Instrument == instrument) is { Hourly: true };
}

/// <summary>Passes the live prices of every source on to the engine, and reconnects when a source stops.</summary>
public sealed class PriceFeed(IEnumerable<IPriceProvider> providers, TradingEngine engine, TimeProvider clock, ILogger<PriceFeed> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(providers.Select(p => FollowAsync(p, ct)));

    private async Task FollowAsync(IPriceProvider provider, CancellationToken ct)
    {
        var instruments = Instrument.All.Where(i => i.Source == provider.Source).ToList();
        var delay = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            var started = clock.GetUtcNow();
            try
            {
                await foreach (var update in provider.StreamAsync(instruments, ct)) engine.OnPrice(update);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("{Source} connection lost: {Message}", provider.Source, e.Message);
            }

            if (clock.GetUtcNow() - started > TimeSpan.FromMinutes(1)) delay = TimeSpan.FromSeconds(1);
            await Task.Delay(delay, ct);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
        }
    }
}
