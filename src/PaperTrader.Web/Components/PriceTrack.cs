namespace PaperTrader.Web.Components;

/// <summary>
/// Where the price now lies on a gauge, in percent from the left. The middle is the price that matters: what was paid,
/// or for a bot that wants to buy, the price it waits for. A price beyond an end stands at that end.
/// </summary>
/// <param name="Middle">What was paid, or the price to buy at.</param>
public sealed record PriceTrack(double Now, double Middle)
{
    /// <summary>Change shown at both ends while waiting to buy.</summary>
    public const decimal BuyReach = 0.10m;

    public double FillStart => Math.Min(Now, Middle);
    public double FillLength => Math.Abs(Now - Middle);

    /// <summary>From the price that sells with a loss, on the left, to the one that sells with a profit.</summary>
    public static PriceTrack Held(decimal now, decimal paid, decimal low, decimal high)
    {
        double Place(decimal price) => high > low ? Math.Clamp((double)((price - low) / (high - low)) * 100, 0, 100) : 50;
        return new PriceTrack(Place(now), Place(paid));
    }

    public static PriceTrack Buying(decimal now, decimal goal) =>
        Held(now, goal, goal * (1 - BuyReach), goal * (1 + BuyReach));
}
