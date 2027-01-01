using System.Globalization;
using System.Text.RegularExpressions;

namespace SegregatedCarry.Tests;

/// <summary>Hostile cultures and source hygiene.</summary>
public sealed class HygieneTests
{
    /// <summary>
    /// The repository runs in globalization-invariant mode, where named cultures cannot be loaded, so the hostile
    /// cultures are the invariant one with the separators and signs of those locales swapped in.
    /// </summary>
    private static CultureInfo Hostile(string point, string group, string negative, string date, string time)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = point;
        culture.NumberFormat.NumberGroupSeparator = group;
        culture.NumberFormat.NegativeSign = negative;
        culture.DateTimeFormat.DateSeparator = date;
        culture.DateTimeFormat.TimeSeparator = time;
        return culture;
    }

    private static (byte[] Risk, byte[] Events) Logs(CultureInfo culture)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo? standard = CultureInfo.DefaultThreadCurrentCulture;
        string dir = Directory.CreateTempSubdirectory("carry-culture-").FullName;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = culture;
            var world = new World { Hours = 25 * 24, Spot = Paths.Ramp(200, 200, 1m), More = [new Coin("ETH", 20m)] };
            world.Run(c => c with
            {
                RiskLogPath = Path.Combine(dir, "risk.csv"), EventLogPath = Path.Combine(dir, "events.csv"),
                TradingStart = World.Iso(130), FlattenAt = World.Iso(590),
            });
            return (File.ReadAllBytes(Path.Combine(dir, "risk.csv")), File.ReadAllBytes(Path.Combine(dir, "events.csv")));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
            CultureInfo.DefaultThreadCurrentCulture = standard;
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(",", " ", "-", "/", ":")]           // French-like
    [InlineData(",", ".", "-", ".", ":")]           // Turkish / German-like
    [InlineData("\u066B", "\u066C", "\u2212", "/", ":")] // Persian-like
    [InlineData(",", "'", "\u200F-", "-", ".")]      // right-to-left mark and dotted time
    public void Hostile_cultures_write_the_same_bytes(string point, string group, string negative, string date, string time)
    {
        CultureInfo hostile = Hostile(point, group, negative, date, time);
        Assert.Equal(negative + "1" + point + "5", (-1.5m).ToString(hostile)); // otherwise this proves nothing
        var (risk, events) = Logs(CultureInfo.InvariantCulture);
        var (hostileRisk, hostileEvents) = Logs(hostile);
        Assert.Contains("lar_trim", System.Text.Encoding.UTF8.GetString(events), StringComparison.Ordinal);
        Assert.Contains("transfer_request", System.Text.Encoding.UTF8.GetString(events), StringComparison.Ordinal);
        Assert.Equal(risk, hostileRisk);
        Assert.Equal(events, hostileEvents);
    }

    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string here = Path.Combine(d.FullName, "examples", "community", "gianni04-segregated-carry-cvar");
            if (Directory.Exists(here))
            {
                return here;
            }
        }

        throw new DirectoryNotFoundException("example folder not found above " + AppContext.BaseDirectory);
    }

    private static List<string> Files(string sub, string pattern) => Directory.GetFiles(Path.Combine(Root(), sub), pattern, SearchOption.AllDirectories)
        .Where(f => !Path.GetRelativePath(Root(), f).Split('\\', '/').Any(p => p is "bin" or "obj")).ToList();

    [Theory]
    [InlineData(@"\bdouble\b")]
    [InlineData(@"\bfloat\b")]
    [InlineData(@"\bMath\.Sqrt\b")]
    [InlineData(@"\bMath\.Log\w*")]
    [InlineData(@"\bMath\.Pow\b")]
    [InlineData(@"\bMath\.Exp\b")]
    [InlineData(@"\bDecimalMath\b")]
    [InlineData(@"\bTimeZoneInfo\b")]
    [InlineData(@"\bDateTime(Offset)?\.(Now|UtcNow|Today)\b")]
    [InlineData(@"\bCultureInfo\.CurrentCulture\b")]
    [InlineData(@"\bRandom\b")]
    public void Strategy_sources_never_use(string pattern)
    {
        List<string> files = Files("src", "*.cs");
        Assert.True(files.Count >= 8, $"only {files.Count} sources found");
        Assert.All(files, f => Assert.DoesNotMatch(new Regex(pattern), File.ReadAllText(f)));
    }

    [Fact]
    public void Every_source_file_stays_under_500_lines()
    {
        List<string> files = Files("", "*.cs");
        Assert.True(files.Count >= 20, $"only {files.Count} files found");
        Assert.All(files, f => Assert.True(File.ReadAllLines(f).Length < 500, f));
    }
}
