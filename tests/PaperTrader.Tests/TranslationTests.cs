using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PaperTrader.Core;
using PaperTrader.Web;
using PaperTrader.Web.Components;
using PaperTrader.Web.Market;

namespace PaperTrader.Tests;

public partial class TranslationTests
{
    [GeneratedRegex("""(?:\bL\[|new OrderRejectedException\()"((?:[^"\\]|\\.)*)"[^\]]*?""")]
    private static partial Regex Used();

    [GeneratedRegex(@"\{\d")]
    private static partial Regex Placeholder();

    public static TheoryData<string> Translated => [.. Languages.All.Skip(1).Select(l => l.Code)];

    [Theory, MemberData(nameof(Translated))]
    public void Every_text_is_translated(string code)
    {
        var source = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src");
        var texts = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".razor" or ".cs")
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(d => d is "obj" or "bin"))
            .SelectMany(f => Used().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Concat(Instrument.All.SelectMany(i => new[] { i.About, i.Venue.Name, i.Venue.Details }))
            .Concat(StrategyCatalog.All.SelectMany(f => new[] { f.Name, f.Description }))
            .ToHashSet();
        var translations = XDocument.Load(Path.Combine(source, "PaperTrader.Web", $"Texts.{code}.resx")).Root!
            .Elements("data").ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);

        Assert.True(texts.Count > 100);
        Assert.Empty(texts.Except(translations.Keys));
        Assert.Empty(translations.Keys.Except(texts));
        Assert.All(translations, t => Assert.Equal(Placeholders(t.Key), Placeholders(t.Value)));
    }

    [Theory]
    [InlineData("en", "−€1,234.50", "+1.5%")]
    [InlineData("nl", "−€\u00a01.234,50", "+1,5%")]
    public void Amounts_follow_the_language(string code, string euro, string percent)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(code);
        Assert.Equal(euro, Format.Euro(-1234.5m));
        Assert.Equal(percent, Format.PercentSigned(0.015));
    }

    private static IEnumerable<string> Placeholders(string text) => Placeholder().Matches(text).Select(m => m.Value).Order();
    private static string ThisFile([CallerFilePath] string path = "") => path;
}
