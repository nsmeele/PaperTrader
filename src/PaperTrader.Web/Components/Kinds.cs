namespace PaperTrader.Web.Components;

/// <summary>Style names for the kinds of investment, each with its own colour.</summary>
public static class Kinds
{
    /// <param name="group">Heading the instrument is listed under.</param>
    public static string Css(string group) => group switch
    {
        "Companies" => "companies",
        "Funds and gold" => "funds",
        "Crypto" => "crypto",
        _ => "",
    };
}
