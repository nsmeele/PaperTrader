namespace PaperTrader.Core;

public static class Indicators
{
    /// <summary>Number of days up to the last one that all closed lower than the day before.</summary>
    public static int FallsInARow(ReadOnlySpan<double> closes)
    {
        var days = 0;
        for (var i = closes.Length - 1; i > 0 && closes[i] < closes[i - 1]; i--) days++;
        return days;
    }

    public static double Average(ReadOnlySpan<double> values)
    {
        double sum = 0;
        foreach (var v in values) sum += v;
        return sum / values.Length;
    }

    public static double Max(ReadOnlySpan<double> values)
    {
        var max = double.MinValue;
        foreach (var v in values) max = Math.Max(max, v);
        return max;
    }

    /// <summary>Relative Strength Index with Wilder smoothing.</summary>
    public static double Rsi(ReadOnlySpan<double> closes, int period)
    {
        if (closes.Length <= period) throw new ArgumentException("Not enough closes for this period.", nameof(closes));

        double gain = 0, loss = 0;
        for (var i = 1; i < closes.Length; i++)
        {
            var change = closes[i] - closes[i - 1];
            var up = Math.Max(change, 0);
            var down = Math.Max(-change, 0);
            if (i <= period)
            {
                gain += up / period;
                loss += down / period;
            }
            else
            {
                gain = (gain * (period - 1) + up) / period;
                loss = (loss * (period - 1) + down) / period;
            }
        }

        if (gain + loss == 0) return 50;
        return 100 * gain / (gain + loss);
    }
}
