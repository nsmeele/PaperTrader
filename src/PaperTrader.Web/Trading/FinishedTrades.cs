using Microsoft.EntityFrameworkCore;
using PaperTrader.Core;

namespace PaperTrader.Web.Trading;

/// <summary>Turns a sale and the orders before it into one finished trade.</summary>
internal static class FinishedTrades
{
    /// <summary>Sales from before finished trades were kept. Every later sale adds its own, so this happens once.</summary>
    public static void AddEarlier(TradingDb db)
    {
        if (db.Trades.Any()) return;
        foreach (var sale in db.Fills.AsNoTracking().Where(f => f.Side == Side.Sell).OrderBy(f => f.Id).ToList())
            Add(db, sale, [.. db.Fills.AsNoTracking().Where(f => f.Symbol == sale.Symbol && f.Id < sale.Id).OrderBy(f => f.Id)]);
        db.SaveChanges();
    }

    /// <param name="earlier">All orders in the same instrument before the sale, oldest first.</param>
    public static void Add(TradingDb db, FillRow sale, List<FillRow> earlier)
    {
        // A sale is always of everything, so the trade began right after the one before.
        var buys = earlier[(earlier.FindLastIndex(f => f.Side == Side.Sell) + 1)..];
        if (buys.Count == 0) return;
        // The logbook knows which rule decided. Its time is that of the order, which is never before that of the price.
        var byBot = buys.Find(f => f.Reason != OrderReason.Manual);
        var decision = byBot is null ? null : db.BotEvents.AsNoTracking()
            .Where(e => e.Symbol == sale.Symbol && e.Kind == BotEventKind.Bought).OrderBy(e => e.Id).AsEnumerable()
            .FirstOrDefault(e => e.Time >= byBot.Time);
        db.Trades.Add(new TradeRow
        {
            Symbol = sale.Symbol, Bought = buys[0].Time, Sold = sale.Time, Quantity = sale.Quantity,
            Paid = buys.Sum(f => f.Quantity * f.Price + f.Fee), Received = sale.Quantity * sale.Price - sale.Fee,
            BuyReason = buys[0].Reason, SellReason = sale.Reason,
            Rule = decision?.Strategy, Now = decision?.Now, Limit = decision?.Limit,
        });
    }
}
