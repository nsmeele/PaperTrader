namespace PaperTrader.Core;

public sealed record BuyAndHold : IStrategy
{
    public string Name => "Buy and hold";
    public int Warmup => 0;
    public bool WantsToBuy(ReadOnlySpan<double> closes) => true;
}
