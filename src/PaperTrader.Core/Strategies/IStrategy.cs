namespace PaperTrader.Core;

/// <summary>The number a strategy looks at and the limit it compares it with.</summary>
public readonly record struct Reading(double Now, double Limit);

/// <summary>The strategy that decides now.</summary>
/// <param name="Growth">What one euro would have become with it lately, costs included; 1 when nothing was compared.</param>
public readonly record struct Choice(IStrategy Strategy, double Growth = 1);

/// <summary>
/// Says when to buy, and nothing else: every position is sold at a fixed profit or loss.
/// It only receives closes of completed days or hours, so it cannot look ahead.
/// Implementations are stateless and therefore safe to run in parallel.
/// </summary>
public interface IStrategy
{
    string Name { get; }

    /// <summary>Number of closes needed before the strategy may give a signal.</summary>
    int Warmup { get; }

    /// <summary>True when a fall is the reason to buy.</summary>
    bool BuysOnFall => false;

    /// <summary>True when it decides on completed hours; the closes it receives are then hourly.</summary>
    bool Hourly => false;

    /// <summary>True when one closing price hardly changes the signal, as with long averages.</summary>
    bool MovesSlowly => false;

    bool WantsToBuy(ReadOnlySpan<double> closes);

    /// <summary>The strategy that decides after these closes: itself, unless it picks another one each day or hour.</summary>
    Choice Choose(ReadOnlySpan<double> closes) => new(this);

    /// <summary>The same strategy, for bots that sell at this profit and loss. Only matters when it compares results.</summary>
    IStrategy SellingAt(double change) => this;

    /// <summary>The numbers behind the signal, to explain it. Needs as many closes as the signal itself.</summary>
    Reading Read(ReadOnlySpan<double> closes) => default;
}
