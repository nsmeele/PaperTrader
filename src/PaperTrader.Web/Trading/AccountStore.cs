using Microsoft.EntityFrameworkCore;
using PaperTrader.Core;

namespace PaperTrader.Web.Trading;

public sealed class AccountRow { public int Id { get; set; } public decimal Cash { get; set; } public DateOnly? Day { get; set; } public decimal DayStart { get; set; } }
public sealed class PositionRow { public required string Symbol { get; set; } public decimal Quantity { get; set; } public decimal AveragePrice { get; set; } }
public sealed class BotRow { public required string Symbol { get; set; } public required string Strategy { get; set; } public bool Blocked { get; set; } public bool TakeProfit { get; set; } public bool TrailingStop { get; set; } public decimal? Peak { get; set; } }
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

public sealed class TradingDb(DbContextOptions<TradingDb> options) : DbContext(options)
{
    public DbSet<AccountRow> Accounts => Set<AccountRow>();
    public DbSet<PositionRow> Positions => Set<PositionRow>();
    public DbSet<BotRow> Bots => Set<BotRow>();
    public DbSet<FillRow> Fills => Set<FillRow>();
    public DbSet<ValueRow> Values => Set<ValueRow>();
    public DbSet<BotEventRow> BotEvents => Set<BotEventRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<PositionRow>().HasKey(p => p.Symbol);
        model.Entity<BotRow>().HasKey(b => b.Symbol);
    }
}

/// <param name="Blocked">Set after a stop-loss or manual sale: no new purchase until the signal has dropped once.</param>
/// <param name="Peak">Highest price seen while holding the position; null without one.</param>
public sealed record BotState(string Strategy, bool Blocked, BotExits Exits = default, decimal? Peak = null);

/// <summary>Extra reasons to sell, checked at every new price.</summary>
/// <param name="TakeProfit">Sell at a fixed profit.</param>
/// <param name="TrailingStop">Sell once the price falls a fixed share below its peak.</param>
public readonly record struct BotExits(bool TakeProfit, bool TrailingStop);

/// <summary>Stored as a number, so only add new ones at the end.</summary>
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
    TradingDay? Day);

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
        // The same goes for the columns behind the extra reasons to sell.
        var columns = db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Bots')").ToHashSet();
        if (!columns.Contains("TakeProfit")) db.Database.ExecuteSqlRaw("""ALTER TABLE "Bots" ADD COLUMN "TakeProfit" INTEGER NOT NULL DEFAULT 0""");
        if (!columns.Contains("TrailingStop")) db.Database.ExecuteSqlRaw("""ALTER TABLE "Bots" ADD COLUMN "TrailingStop" INTEGER NOT NULL DEFAULT 0""");
        if (!columns.Contains("Peak")) db.Database.ExecuteSqlRaw("""ALTER TABLE "Bots" ADD COLUMN "Peak" TEXT NULL""");
    }

    public AccountState? Load()
    {
        using var db = factory.CreateDbContext();
        if (db.Accounts.AsNoTracking().SingleOrDefault() is not { } account) return null;
        return new AccountState(
            account.Cash,
            [.. db.Positions.AsNoTracking().AsEnumerable().Select(p => new Position(p.Symbol, p.Quantity, p.AveragePrice))],
            db.Bots.AsNoTracking().ToDictionary(b => b.Symbol, b => new BotState(b.Strategy, b.Blocked, new BotExits(b.TakeProfit, b.TrailingStop), b.Peak)),
            account.Day is { } day ? new TradingDay(day, account.DayStart) : null);
    }

    /// <summary>Most recent first.</summary>
    public List<Fill> LoadFills()
    {
        using var db = factory.CreateDbContext();
        return [.. db.Fills.AsNoTracking().OrderByDescending(f => f.Id).Take(FillsKept).AsEnumerable()
            .Select(f => new Fill(f.Symbol, f.Side, f.Quantity, f.Price, f.Fee, f.RealizedProfit, f.Time, f.Reason))];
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

    /// <summary>Writes the whole state, the optional fill and the optional logbook line in one transaction.</summary>
    public void Save(AccountState state, Fill? fill = null, BotEvent? botEvent = null)
    {
        using var db = factory.CreateDbContext();
        Write(db, state);
        if (fill is not null)
            db.Fills.Add(new FillRow
            {
                Symbol = fill.Symbol, Side = fill.Side, Quantity = fill.Quantity, Price = fill.Price, Fee = fill.Fee,
                RealizedProfit = fill.RealizedProfit, Time = fill.Time, Reason = fill.Reason,
            });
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

    /// <summary>Starts over: removes all orders and history.</summary>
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
            (row.TakeProfit, row.TrailingStop, row.Peak) = (bot.Exits.TakeProfit, bot.Exits.TrailingStop, bot.Peak);
        }
        db.Bots.RemoveRange(bots.Values);
    }
}
