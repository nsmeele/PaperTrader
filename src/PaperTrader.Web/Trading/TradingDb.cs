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
