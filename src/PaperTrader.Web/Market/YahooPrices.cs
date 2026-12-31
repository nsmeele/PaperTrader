using System.Runtime.CompilerServices;

namespace PaperTrader.Web.Market;

/// <summary>
/// Asks Yahoo for the prices of all instruments together, every five seconds. When Yahoo refuses, this throws, and
/// <see cref="PriceFeed"/> waits longer and longer before it tries again.
/// </summary>
public sealed class YahooPrices(YahooClient yahoo, ILogger<YahooPrices> log) : IPriceProvider
{
    // More symbols than this in one request may be refused.
    private const int MaxSymbols = 20;

    public PriceSource Source => PriceSource.Yahoo;

    public async IAsyncEnumerable<PriceUpdate> StreamAsync(IReadOnlyList<Instrument> instruments, [EnumeratorCancellation] CancellationToken ct)
    {
        var missing = new HashSet<string>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            foreach (var symbols in instruments.Select(i => i.Symbol).Chunk(MaxSymbols))
            {
                var updates = await yahoo.GetQuotesAsync(symbols, ct);
                foreach (var update in updates) yield return update;

                // Logged once, not every five seconds.
                foreach (var symbol in symbols.Except(updates.Select(u => u.Quote.Symbol)))
                    if (missing.Add(symbol)) log.FetchFailed("quote", symbol, "Yahoo left it out");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
