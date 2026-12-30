using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web.Trading;

/// <summary>What a bot sees: the numbers behind its signal and the last completed day they cover.</summary>
/// <param name="Strategy">The strategy that decides now. Differs from the bot's own when that picks another one each day or hour.</param>
public sealed record BotView(IStrategy Strategy, Reading Reading, DateOnly Day, bool WantsToBuy);

public enum BotStatus { NoHistory, Invested, Blocked, WantsToBuy, WantsToSell, Waiting }

/// <summary>Who placed an order. These texts are stored with every order, so changing them breaks existing accounts.</summary>
public static class OrderReason
{
    private const string Bot = "Bot: ";
    public const string Manual = "Manual";
    public const string StopLoss = Bot + "stop-loss";
    public const string TakeProfit = Bot + "take profit";

    /// <summary>No longer used, but still in existing databases.</summary>
    public const string TrailingStop = Bot + "trailing stop";

    public static string Rule(string strategy) => Bot + strategy;

    /// <summary>The strategy that placed the order; null when it was something else.</summary>
    public static string? StrategyOf(string reason) =>
        reason is not (StopLoss or TakeProfit or TrailingStop) && reason.StartsWith(Bot, StringComparison.Ordinal) ? reason[Bot.Length..] : null;
}

/// <summary>Where a bot sells what it holds, and what that earns with all costs included. The loss is negative.</summary>
public sealed record SellPlan(decimal StopLoss, decimal TakeProfit, decimal ProfitAtStopLoss, decimal ProfitAtTakeProfit);

/// <summary>The bot on an instrument.</summary>
/// <param name="ByTrader">Whether the day trader placed it, instead of the user.</param>
/// <param name="Budget">What it can spend on this now.</param>
public sealed record BotInfo(string Strategy, BotStatus Status, bool ByTrader, decimal Budget)
{
    /// <summary>Null when there is no reliable signal.</summary>
    public BotView? View { get; init; }

    /// <summary>The price at which it buys; null when it holds something, or when no realistic price would make it buy.</summary>
    public Trigger? Trigger { get; init; }

    /// <summary>Null when it holds nothing.</summary>
    public SellPlan? Sale { get; init; }

    /// <summary>When it last looked at a fresh price; null if it hasn't since the app started.</summary>
    public DateTimeOffset? Checked { get; init; }

    /// <summary>The price it is waiting for: to buy, or to sell with a profit.</summary>
    public decimal? Goal => Sale?.TakeProfit ?? (decimal?)Trigger?.Price;

    /// <summary>Whether it decides on hours instead of days.</summary>
    public bool Hourly => StrategyCatalog.Find(Strategy) is { Hourly: true };
}

/// <param name="Bot">Null when no bot looks after it.</param>
public sealed record InstrumentView(
    Instrument Instrument, Quote? Quote, decimal? DayChange, bool CanTrade,
    Position? Position, decimal Value, decimal Profit, decimal MaxBuy, BotInfo? Bot)
{
    /// <summary>What the position cost, buying fee included.</summary>
    public decimal Paid => Value - Profit;

    public double ProfitShare => Paid > 0 ? (double)(Profit / Paid) : 0;

    /// <summary>The profit and the loss at which bots sell, as a fraction.</summary>
    public decimal SellAt { get; init; } = new RiskLimits().SellAt;

    /// <summary>Whether the day trader watches or holds this.</summary>
    public bool ByTrader => Bot is { ByTrader: true };

    /// <summary>A bot the user started, or a position of the day trader. Merely being watched by it doesn't count.</summary>
    public bool InBotHands => Bot is not null && (!ByTrader || Position is not null);
}

/// <summary>Immutable picture of the account; safe to read from any thread.</summary>
public sealed record EngineSnapshot(
    decimal Cash, decimal Value, decimal DayProfit, bool BuyingPaused,
    IReadOnlyList<InstrumentView> Instruments, IReadOnlyList<Fill> Fills, IReadOnlyList<ValuePoint> Values,
    IReadOnlyList<BotEvent> BotEvents, bool Trader, decimal SellAt);
