using System.Runtime.CompilerServices;

namespace PaperTrader.Web.Market;

/// <summary>Asks Yahoo for the price of each instrument in turn, every minute. One failure doesn't stop the rest.</summary>
public sealed class YahooPrices(YahooClient yahoo, ILogger<YahooPrices> log) : IPriceProvider
{
    public PriceSource Source => PriceSource.Yahoo;

    public async IAsyncEnumerable<PriceUpdate> StreamAsync(IReadOnlyList<Instrument> instruments, [EnumeratorCancellation] CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        do
        {
            foreach (var instrument in instruments)
                if (await FetchAsync(instrument.Symbol, ct) is { } update) yield return update;
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task<PriceUpdate?> FetchAsync(string symbol, CancellationToken ct)
    {
        try
        {
            return await yahoo.GetQuoteAsync(symbol, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("No quote for {Symbol}: {Message}", symbol, e.Message);
            return null;
        }
    }
}
