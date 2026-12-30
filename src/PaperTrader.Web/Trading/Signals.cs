using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web.Trading;

/// <summary>Holds the completed days and hours, and tells what a strategy makes of them. Not thread-safe.</summary>
public sealed class Signals(TimeProvider clock)
{
    /// <summary>Crypto never closes, so a longer gap means the hourly prices no longer arrive.</summary>
    private static readonly TimeSpan MaxCryptoHourAge = TimeSpan.FromHours(4);

    /// <param name="Hour">When the last hour began; null for days.</param>
    private sealed record Series(double[] Closes, DateOnly Last, DateTimeOffset? Hour);

    private readonly Dictionary<(string Symbol, bool Hourly), Series> _series = [];
    private readonly Dictionary<string, (string Strategy, double[] Closes, IStrategy Choice)> _choices = [];
    private double _sellAt = (double)new RiskLimits().SellAt;

    /// <summary>The profit and loss at which bots sell; decides which rule would have earned most.</summary>
    public void SellAt(decimal change)
    {
        _sellAt = (double)change;
        _choices.Clear();
    }

    /// <summary>Replaces the days or the hours of an instrument, depending on what the candles are.</summary>
    public void Set(string symbol, IReadOnlyList<Candle> candles)
    {
        if (candles.Count == 0) return;
        var last = candles[^1];
        _series[(symbol, last.Hour is not null)] = new Series([.. candles.Select(c => c.Close)], last.Date, last.Hour);
    }

    /// <summary>Null when there is no reliable signal: too little history, or history that is out of date.</summary>
    public BotView? Look(string symbol, string strategyName)
    {
        if (StrategyCatalog.Find(strategyName) is not { } strategy || Find(symbol, strategy) is not { } series) return null;
        if (series.Closes.Length < Math.Max(strategy.Warmup, 1)) return null;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today.DayNumber - series.Last.DayNumber > Instrument.Get(symbol).MaxHistoryAgeDays) return null;
        var chosen = Choose(symbol, strategy, series.Closes);
        return new BotView(chosen, chosen.Read(series.Closes), series.Last, chosen.WantsToBuy(series.Closes));
    }

    /// <summary>The price at which the strategy that decides now wants to buy.</summary>
    public Trigger? FindTrigger(string symbol, IStrategy strategy) =>
        Find(symbol, strategy) is { } series ? Trigger.Find(strategy, series.Closes) : null;

    /// <summary>Remembered until the prices are refreshed: picking a rule is too much work to repeat at every price.</summary>
    private IStrategy Choose(string symbol, IStrategy strategy, double[] closes)
    {
        if (_choices.TryGetValue(symbol, out var known) && known.Strategy == strategy.Name && known.Closes == closes) return known.Choice;
        var choice = strategy.SellingAt(_sellAt).Choose(closes).Strategy;
        _choices[symbol] = (strategy.Name, closes, choice);
        return choice;
    }

    private Series? Find(string symbol, IStrategy strategy) =>
        _series.TryGetValue((symbol, strategy.Hourly), out var series)
        && !(series.Hour is { } hour && Instrument.Get(symbol).IsCrypto && clock.GetUtcNow() - hour > MaxCryptoHourAge)
            ? series
            : null;
}
