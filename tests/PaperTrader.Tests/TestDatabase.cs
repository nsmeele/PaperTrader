using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PaperTrader.Web.Trading;

namespace PaperTrader.Tests;

/// <summary>A database in memory, with a name of its own. It lives as long as this keeps its connection open.</summary>
internal sealed class TestDatabase : IDbContextFactory<TradingDb>, IDisposable
{
    private readonly string _source = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";

    public TestDatabase()
    {
        Connection = new SqliteConnection(_source);
        Connection.Open();
    }

    public SqliteConnection Connection { get; }
    public TradingDb CreateDbContext() => new(new DbContextOptionsBuilder<TradingDb>().UseSqlite(_source).Options);
    public void Dispose() => Connection.Dispose();
}
