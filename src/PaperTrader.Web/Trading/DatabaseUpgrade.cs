using Microsoft.EntityFrameworkCore;

namespace PaperTrader.Web.Trading;

/// <summary>
/// Creates the database, or brings one from an earlier version up to date. Runs at every start, so each step first
/// checks whether it is still needed.
/// </summary>
internal static class DatabaseUpgrade
{
    private const string Flag = "INTEGER NOT NULL DEFAULT 0";

    public static void Run(TradingDb db)
    {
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
        FinishedTrades.AddEarlier(db);
    }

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
}
