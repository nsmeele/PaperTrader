using Microsoft.EntityFrameworkCore;
using PaperTrader.Core;

namespace PaperTrader.Web.Trading;

/// <summary>Reads and writes the account.</summary>
public sealed class AccountStore(IDbContextFactory<TradingDb> factory)
{
    public const int FillsKept = 50;
    public const int ValuesKept = 2000;
    public const int BotEventsKept = 100;

    public void Initialise()
    {
        using var db = factory.CreateDbContext();
        DatabaseUpgrade.Run(db);
    }

    public AccountState? Load()
    {
        using var db = factory.CreateDbContext();
        if (db.Accounts.AsNoTracking().SingleOrDefault() is not { } account) return null;
        return new AccountState(
            account.Cash,
            [.. db.Positions.AsNoTracking().AsEnumerable().Select(p => new Position(p.Symbol, p.Quantity, p.AveragePrice))],
            db.Bots.AsNoTracking().ToDictionary(b => b.Symbol, b => new BotState(StrategyCatalog.CurrentName(b.Strategy), b.Blocked, b.ByTrader)),
            account.Day is { } day ? new TradingDay(day, account.DayStart) : null,
            account.Trader, account.SellAt);
    }

    /// <summary>Most recent first.</summary>
    public List<Fill> LoadFills()
    {
        using var db = factory.CreateDbContext();
        return [.. db.Fills.AsNoTracking().OrderByDescending(f => f.Id).Take(FillsKept).AsEnumerable()
            .Select(f => new Fill(f.Symbol, f.Side, f.Quantity, f.Price, f.Fee, f.RealizedProfit, f.Time, f.Reason))];
    }

    /// <summary>Oldest first. Kept without a limit, to train bots on later.</summary>
    public List<TradeRow> LoadTrades()
    {
        using var db = factory.CreateDbContext();
        return [.. db.Trades.AsNoTracking().OrderBy(t => t.Id)];
    }

    /// <summary>Oldest first.</summary>
    public List<ValuePoint> LoadValues()
    {
        using var db = factory.CreateDbContext();
        return [.. db.Values.AsNoTracking().OrderByDescending(v => v.Id).Take(ValuesKept).AsEnumerable()
            .Reverse().Select(v => new ValuePoint(v.Time, v.Value))];
    }

    /// <summary>Most recent first.</summary>
    public List<BotEvent> LoadBotEvents()
    {
        using var db = factory.CreateDbContext();
        return [.. db.BotEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(BotEventsKept).AsEnumerable()
            .Select(e => new BotEvent(e.Time, e.Symbol, e.Strategy, e.Kind, e.Day, new Reading(e.Now, e.Limit), e.Amount))];
    }

    /// <summary>Writes the whole state, the optional fill (with the finished trade, if it is a sale) and the optional logbook line in one transaction.</summary>
    public void Save(AccountState state, Fill? fill = null, BotEvent? botEvent = null)
    {
        using var db = factory.CreateDbContext();
        Write(db, state);
        if (fill is not null)
        {
            var row = new FillRow
            {
                Symbol = fill.Symbol, Side = fill.Side, Quantity = fill.Quantity, Price = fill.Price, Fee = fill.Fee,
                RealizedProfit = fill.RealizedProfit, Time = fill.Time, Reason = fill.Reason,
            };
            if (fill.Side == Side.Sell)
                FinishedTrades.Add(db, row, [.. db.Fills.AsNoTracking().Where(f => f.Symbol == fill.Symbol).OrderBy(f => f.Id)]);
            db.Fills.Add(row);
        }
        if (botEvent is { } e)
            db.BotEvents.Add(new BotEventRow
            {
                Time = e.Time, Symbol = e.Symbol, Strategy = e.Strategy, Kind = e.Kind, Day = e.Day,
                Now = e.Reading.Now, Limit = e.Reading.Limit, Amount = e.Amount,
            });
        db.SaveChanges();
    }

    public void AddValue(ValuePoint point)
    {
        using var db = factory.CreateDbContext();
        db.Values.Add(new ValueRow { Time = point.Time, Value = point.Value });
        db.SaveChanges();
    }

    /// <summary>Starts over: removes all orders and history, except the finished trades.</summary>
    public void Reset(AccountState state)
    {
        using var db = factory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction();
        db.Fills.ExecuteDelete();
        db.Values.ExecuteDelete();
        db.BotEvents.ExecuteDelete();
        Write(db, state);
        db.SaveChanges();
        transaction.Commit();
    }

    private static void Write(TradingDb db, AccountState state)
    {
        var account = db.Accounts.SingleOrDefault();
        if (account is null) db.Accounts.Add(account = new AccountRow { Id = 1 });
        account.Cash = state.Cash;
        account.Day = state.Day?.Date;
        account.DayStart = state.Day?.StartValue ?? 0;
        account.Trader = state.Trader;
        account.SellAt = state.SellAt;

        var positions = db.Positions.ToDictionary(p => p.Symbol);
        foreach (var p in state.Positions)
        {
            if (!positions.Remove(p.Symbol, out var row)) db.Positions.Add(row = new PositionRow { Symbol = p.Symbol });
            row.Quantity = p.Quantity;
            row.AveragePrice = p.AveragePrice;
        }
        db.Positions.RemoveRange(positions.Values);

        var bots = db.Bots.ToDictionary(b => b.Symbol);
        foreach (var (symbol, bot) in state.Bots)
        {
            if (!bots.Remove(symbol, out var row)) db.Bots.Add(row = new BotRow { Symbol = symbol, Strategy = bot.Strategy });
            row.Strategy = bot.Strategy;
            row.Blocked = bot.Blocked;
            row.ByTrader = bot.ByTrader;
        }
        db.Bots.RemoveRange(bots.Values);
    }
}
