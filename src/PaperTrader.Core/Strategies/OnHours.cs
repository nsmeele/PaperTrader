namespace PaperTrader.Core;

/// <summary>Applies a daily rule to hours: every day in it becomes an hour.</summary>
public sealed record OnHours(IStrategy Rule) : IStrategy
{
    public const string Prefix = "Hourly: ";

    public string Name => Prefix + Rule.Name;
    public int Warmup => Rule.Warmup;
    public bool BuysOnFall => Rule.BuysOnFall;
    public bool Hourly => true;
    public bool MovesSlowly => Rule.MovesSlowly;
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Rule.WantsToBuy(closes);
    public Reading Read(ReadOnlySpan<double> closes) => Rule.Read(closes);
}
