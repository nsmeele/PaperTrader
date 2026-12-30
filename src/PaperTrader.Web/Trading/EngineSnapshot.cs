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

public sealed record InstrumentView(
    Instrument Instrument, Quote? Quote, decimal? DayChange, bool CanTrade,
    Position? Position, decimal Value, decimal Profit, decimal MaxBuy, string? Bot, BotStatus? BotStatus,
    BotView? BotView, decimal? StopLossPrice, Trigger? Trigger)
{
    /// <summary>What the position cost, buying fee included.</summary>
    public decimal Paid => Value - Profit;

    /// <summary>The price at which the bot sells with a profit; null when it holds nothing.</summary>
    public decimal? TakeProfitPrice { get; init; }

    /// <summary>The profit and the loss at which bots sell, as a fraction.</summary>
    public decimal SellAt { get; init; } = new RiskLimits().SellAt;

    /// <summary>What the bot earns by selling at <see cref="TakeProfitPrice"/>, all costs included.</summary>
    public decimal? ProfitAtTakeProfit { get; init; }

    /// <summary>The same for <see cref="StopLossPrice"/>, so negative.</summary>
    public decimal? ProfitAtStopLoss { get; init; }

    /// <summary>The price the bot is waiting for: to buy, or to sell with a profit.</summary>
    public decimal? Goal => Position is null ? (decimal?)Trigger?.Price : TakeProfitPrice;

    /// <summary>Whether the day trader placed the bot, instead of the user.</summary>
    public bool ByTrader { get; init; }

    /// <summary>A bot the user started, or a position of the day trader. Merely being watched by it doesn't count.</summary>
    public bool InBotHands => Bot is not null && (!ByTrader || Position is not null);

    /// <summary>Whether the bot decides on hours instead of days.</summary>
    public bool Hourly => Bot is not null && StrategyCatalog.Find(Bot) is { Hourly: true };

    /// <summary>The most the day trader spends on this; null for other bots.</summary>
    public decimal? TraderBudget { get; init; }

    /// <summary>What the bot can spend on this now.</summary>
    public decimal BotBudget => TraderBudget ?? MaxBuy;

    /// <summary>When the bot last looked at a fresh price; null if it hasn't since the app started.</summary>
    public DateTimeOffset? Checked { get; init; }

    public double ProfitShare => Paid > 0 ? (double)(Profit / Paid) : 0;
}

/// <summary>Immutable picture of the account; safe to read from any thread.</summary>
public sealed record EngineSnapshot(
    decimal Cash, decimal Value, decimal DayProfit, bool BuyingPaused,
    IReadOnlyList<InstrumentView> Instruments, IReadOnlyList<Fill> Fills, IReadOnlyList<ValuePoint> Values,
    IReadOnlyList<BotEvent> BotEvents, bool Trader, decimal SellAt);
