namespace PaperTrader.Core;

/// <summary>Never buys.</summary>
public sealed record StayOut : IStrategy
{
    public string Name => "Stay out";
    public int Warmup => 0;
    public bool WantsToBuy(ReadOnlySpan<double> closes) => false;
}
