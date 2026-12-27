namespace PaperTrader.Web.Components;

/// <summary>
/// Where the prices a bot watches lie on a line, in percent from the left. The price now is always in the middle:
/// lower prices are to the left of it, higher ones to the right.
/// </summary>
public sealed record PriceTrack(double Goal, double? Stop)
{
    public const double Now = 50;

    /// <summary>The line covers at least this change both ways, so a goal that is close also looks close.</summary>
    private const double SmallestReach = 0.10;

    public double WayStart => Math.Min(Now, Goal);
    public double WayLength => Math.Abs(Goal - Now);

    public static PriceTrack Of(decimal now, decimal goal, decimal? stop)
    {
        double Change(decimal price) => (double)(price / now - 1);
        var reach = Math.Max(SmallestReach, Math.Max(Math.Abs(Change(goal)), stop is { } s ? Math.Abs(Change(s)) : 0));
        double Place(decimal price) => Now + Now * Change(price) / reach;
        return new PriceTrack(Place(goal), stop is { } low ? Place(low) : null);
    }
}
