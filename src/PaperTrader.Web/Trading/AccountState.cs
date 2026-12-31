using PaperTrader.Core;

namespace PaperTrader.Web.Trading;

/// <param name="Blocked">Set after every sale: no new purchase until the signal has dropped once.</param>
/// <param name="ByTrader">Placed by the day trader instead of the user.</param>
public sealed record BotState(string Strategy, bool Blocked, bool ByTrader = false);

/// <summary>
/// Stored as a number, so only add new ones at the end. Sold, TrailingStop and Changed are no longer used, but still in
/// existing logbooks.
/// </summary>
public enum BotEventKind { Started, Stopped, Waiting, Holding, Blocked, Paused, NoCash, Bought, Sold, StopLoss, SoldByUser, TakeProfit, TrailingStop, Changed, Chose }

/// <summary>One line in the bot logbook.</summary>
/// <param name="Day">Last completed day the bot had seen; null if it had no usable price history.</param>
/// <param name="Amount">Value of the order; zero when there was none.</param>
public sealed record BotEvent(
    DateTimeOffset Time, string Symbol, string Strategy, BotEventKind Kind, DateOnly? Day, Reading Reading, decimal Amount);

public sealed record TradingDay(DateOnly Date, decimal StartValue);
public sealed record ValuePoint(DateTimeOffset Time, decimal Value);

public sealed record AccountState(
    decimal Cash,
    IReadOnlyList<Position> Positions,
    IReadOnlyDictionary<string, BotState> Bots,
    TradingDay? Day,
    bool Trader = false,
    decimal SellAt = 0.10m);
