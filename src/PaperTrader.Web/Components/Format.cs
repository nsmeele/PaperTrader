using System.Globalization;
using PaperTrader.Web.Trading;

namespace PaperTrader.Web.Components;

public static class Format
{
    /// <summary>The language chosen by the visitor.</summary>
    public static CultureInfo Culture => CultureInfo.CurrentCulture;

    public const string MomentPattern = "d MMM HH:mm";

    // Dutch writes "€ 5", English "€5".
    private static string Sign => Culture.NumberFormat.CurrencyPositivePattern == 2 ? "€\u00a0" : "€";

    public static string Euro(decimal v) => (v < 0 ? "−" : "") + Sign + Math.Abs(v).ToString("N2", Culture);
    public static string EuroSigned(decimal v) => Math.Round(v, 2) > 0 ? "+" + Euro(v) : Euro(Math.Round(v, 2));
    public static string EuroShort(double v) => (v < 0 ? "−" : "") + Sign + Math.Abs(v).ToString("N0", Culture);
    public static string EuroFine(double v, int decimals) => (v < 0 ? "−" : "") + Sign + Math.Abs(v).ToString("N" + decimals, Culture);
    /// <summary>For estimates: cents say nothing on a large amount.</summary>
    public static string EuroRough(decimal v) => Math.Abs(v) >= 1000 ? EuroShort((double)v) : Euro(v);
    /// <summary>For the price of one unit: some coins cost less than a euro, and then cents are too coarse.</summary>
    public static string Price(decimal v) => Math.Abs(v) is > 0 and < 1 ? Sign + v.ToString("N4", Culture) : Euro(v);
    public static string PriceRough(decimal v) => Math.Abs(v) >= 1000 ? EuroRough(v) : Price(v);
    public static string Percent(double v) => (Math.Round(v, 3) < 0 ? "−" : "") + Math.Abs(v * 100).ToString("N1", Culture) + "%";
    /// <summary>For a round number that was picked.</summary>
    public static string PercentShort(decimal v) => (v * 100).ToString("0.##", Culture) + "%";
    public static string PercentSigned(double v) => (Math.Round(v, 3) > 0 ? "+" : "") + Percent(v);
    public static string Number(double v) => (v < 0 ? "−" : "") + Math.Abs(v).ToString("N2", Culture);
    public static string Score(double v) => v.ToString("0.#", Culture);
    public static string Quantity(decimal v) => v.ToString("#,0.######", Culture);
    /// <summary>For lists: enough digits to recognise, without the long tail of a fraction of a coin.</summary>
    public static string QuantityRough(decimal v) => v.ToString(v >= 100 ? "#,0.##" : v >= 0.01m ? "0.####" : "0.########", Culture);
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", Culture);
    public static string Moment(DateTimeOffset t) => Local(t).ToString(MomentPattern, Culture);

    /// <summary>Only the time, for something that just happened.</summary>
    public static string Clock(DateTimeOffset t) => Local(t).ToString("HH:mm:ss", Culture);

    public static string Tone(double v) => Math.Round(v, 3) switch { > 0 => "up", < 0 => "down", _ => "" };
    public static string Tone(decimal v) => Tone((double)v);
    public static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, TradingEngine.TimeZone);
}
