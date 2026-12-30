using Microsoft.EntityFrameworkCore;
using PaperTrader.Core;

namespace PaperTrader.Web.Trading;

public sealed class AccountRow { public int Id { get; set; } public decimal Cash { get; set; } public DateOnly? Day { get; set; } public decimal DayStart { get; set; } public bool Trader { get; set; } public decimal SellAt { get; set; } }
public sealed class PositionRow { public required string Symbol { get; set; } public decimal Quantity { get; set; } public decimal AveragePrice { get; set; } }
public sealed class BotRow { public required string Symbol { get; set; } public required string Strategy { get; set; } public bool Blocked { get; set; } public bool ByTrader { get; set; } }
public sealed class ValueRow { public int Id { get; set; } public DateTimeOffset Time { get; set; } public decimal Value { get; set; } }
public sealed class FillRow
{
    public int Id { get; set; }
    public required string Symbol { get; set; }
    public Side Side { get; set; }
    public decimal Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal Fee { get; set; }
    public decimal RealizedProfit { get; set; }
    public DateTimeOffset Time { get; set; }
    public required string Reason { get; set; }
}

public sealed class BotEventRow
{
    public int Id { get; set; }
    public DateTimeOffset Time { get; set; }
    public required string Symbol { get; set; }
    public required string Strategy { get; set; }
    public BotEventKind Kind { get; set; }
    public DateOnly? Day { get; set; }
    public double Now { get; set; }
    public double Limit { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// A finished trade, from the first purchase to the sale: what training a bot needs. Survives a reset of the account.
/// </summary>
public sealed class TradeRow
{
    public int Id { get; set; }
    public required string Symbol { get; set; }
    public DateTimeOffset Bought { get; set; }
    public DateTimeOffset Sold { get; set; }
    public decimal Quantity { get; set; }

    /// <summary>What was paid, fees included.</summary>
    public decimal Paid { get; set; }

    /// <summary>What the sale brought in, after the fee.</summary>
    public decimal Received { get; set; }
    public required string BuyReason { get; set; }
    public required string SellReason { get; set; }

    /// <summary>The rule that decided to buy, with the numbers it saw; null when the user bought.</summary>
    public string? Rule { get; set; }
    public double? Now { get; set; }
    public double? Limit { get; set; }
}

public sealed class TradingDb(DbContextOptions<TradingDb> options) : DbContext(options)
{
    public DbSet<AccountRow> Accounts => Set<AccountRow>();
    public DbSet<PositionRow> Positions => Set<PositionRow>();
    public DbSet<BotRow> Bots => Set<BotRow>();
    public DbSet<FillRow> Fills => Set<FillRow>();
    public DbSet<ValueRow> Values => Set<ValueRow>();
    public DbSet<BotEventRow> BotEvents => Set<BotEventRow>();
    public DbSet<TradeRow> Trades => Set<TradeRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PositionRow>().HasKey(p => p.Symbol);
        modelBuilder.Entity<BotRow>().HasKey(b => b.Symbol);
    }
}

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

public sealed class AccountStore(IDbContextFactory<TradingDb> factory)
{
    public const int FillsKept = 50;
    public const int ValuesKept = 2000;
    public const int BotEventsKept = 100;

    public void Initialise()
    {
        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        // EnsureCreated skips databases that already exist, and those from before the logbook lack this table.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "BotEvents" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_BotEvents" PRIMARY KEY AUTOINCREMENT,
                "Time" TEXT NOT NULL, "Symbol" TEXT NOT NULL, "Strategy" TEXT NOT NULL, "Kind" INTEGER NOT NULL,
                "Day" TEXT NULL, "Now" REAL NOT NULL, "Limit" REAL NOT NULL, "Amount" TEXT NOT NULL)
            """);
        // The same goes for columns that were added later.
        AddMissingColumns(db, "Bots", ("ByTrader", Flag));
        // Every bot sells at the same profit and loss now. Left in place, these would refuse new rows.
        DropColumns(db, "Bots", "TakeProfit", "TrailingStop", "Peak");
        AddMissingColumns(db, "Accounts", ("Trader", Flag), ("SellAt", "TEXT NOT NULL DEFAULT '0.1'"));
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "Trades" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Trades" PRIMARY KEY AUTOINCREMENT,
                "Symbol" TEXT NOT NULL, "Bought" TEXT NOT NULL, "Sold" TEXT NOT NULL, "Quantity" TEXT NOT NULL,
                "Paid" TEXT NOT NULL, "Received" TEXT NOT NULL, "BuyReason" TEXT NOT NULL, "SellReason" TEXT NOT NULL,
                "Rule" TEXT NULL, "Now" REAL NULL, "Limit" REAL NULL)
            """);
        AddEarlierTrades(db);
    }

    /// <summary>Sales from before finished trades were kept. Every later sale adds its own, so this happens once.</summary>
    private static void AddEarlierTrades(TradingDb db)
    {
        if (db.Trades.Any()) return;
        foreach (var sale in db.Fills.AsNoTracking().Where(f => f.Side == Side.Sell).OrderBy(f => f.Id).ToList())
            AddTrade(db, sale, [.. db.Fills.AsNoTracking().Where(f => f.Symbol == sale.Symbol && f.Id < sale.Id).OrderBy(f => f.Id)]);
        db.SaveChanges();
    }

    /// <param name="earlier">All orders in the same instrument before the sale, oldest first.</param>
    private static void AddTrade(TradingDb db, FillRow sale, List<FillRow> earlier)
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

    private const string Flag = "INTEGER NOT NULL DEFAULT 0";

    private static void AddMissingColumns(TradingDb db, string table, params (string Name, string Type)[] columns)
    {
        var present = db.Database.SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info({table})").ToHashSet();
        foreach (var (name, type) in columns.Where(c => !present.Contains(c.Name)))
        {
            // Names can't be parameters; these are all constants from above.
            var sql = $"ALTER TABLE \"{table}\" ADD COLUMN \"{name}\" {type}";
            db.Database.ExecuteSqlRaw(sql);
        }
    }

    private static void DropColumns(TradingDb db, string table, params string[] columns)
    {
        var present = db.Database.SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info({table})").ToHashSet();
        foreach (var name in columns.Where(present.Contains))
        {
            var sql = $"ALTER TABLE \"{table}\" DROP COLUMN \"{name}\"";
            db.Database.ExecuteSqlRaw(sql);
        }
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
                AddTrade(db, row, [.. db.Fills.AsNoTracking().Where(f => f.Symbol == fill.Symbol).OrderBy(f => f.Id)]);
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
