using System.Numerics;

namespace PaperTrader.Core;

/// <summary>What a bot does now. After a sale it has to wait for the signal to drop before it may buy again.</summary>
public enum BotMove { Wait, WaitForDrop, Buy, Hold, TakeProfit, StopLoss }

/// <summary>
/// How every bot behaves, whatever its rule. The live bots, the backtest and <see cref="BestRule"/> all decide with this,
/// so a test shows what the bots would really do. What an order costs and at which price it is filled is up to them.
/// </summary>
public static class BotPolicy
{
    /// <summary>What to do while holding nothing.</summary>
    /// <param name="blocked">Set after every sale; stays set for as long as this returns <see cref="BotMove.WaitForDrop"/>.</param>
    public static BotMove Enter(bool wantsToBuy, bool blocked) =>
        !wantsToBuy ? BotMove.Wait : blocked ? BotMove.WaitForDrop : BotMove.Buy;

    /// <summary>The prices at which to sell what was bought at this price. Without a loss or a profit there is no such price.</summary>
    public static SellLimits<T> LimitsFor<T>(T paid, T? loss, T? profit) where T : struct, INumber<T> => new(
        loss is { } down ? paid * (T.One - down) : null,
        profit is { } up ? paid * (T.One + up) : null);
}

/// <summary>A position is sold at these prices, and for no other reason.</summary>
public readonly record struct SellLimits<T>(T? StopLoss, T? TakeProfit) where T : struct, INumber<T>
{
    public BotMove Check(T price) => Check(price, price);

    /// <summary>
    /// For a period of which only the lowest and highest price are known, not which came first. When both limits were
    /// hit, the loss is assumed to be first.
    /// </summary>
    public BotMove Check(T low, T high) =>
        StopLoss is { } floor && low <= floor ? BotMove.StopLoss
        : TakeProfit is { } target && high >= target ? BotMove.TakeProfit
        : BotMove.Hold;
}
