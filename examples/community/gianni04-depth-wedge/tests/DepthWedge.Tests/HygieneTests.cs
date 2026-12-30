using System.Text.RegularExpressions;
using Xunit;

namespace DepthWedge.Tests;

public sealed class HygieneTests
{
    private static string[] Sources() =>
    [
        .. Directory.GetFiles(Path.Combine(ConfigTests.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")),
    ];

    private static string Code(string text) => Regex.Replace(text, @"//[^\n]*|/\*.*?\*/", " ", RegexOptions.Singleline);

    public static TheoryData<string, string> Forbidden => new()
    {
        { @"\bdouble\b", "double x;" },
        { @"\bfloat\b", "float x;" },
        { @"\bMath\s*\.\s*Sqrt\b", "Math.Sqrt(2)" },
        { @"\bMath\s*\.\s*Log\w*", "Math.Log10(2)" },
        { @"\bMath\s*\.\s*Pow\b", "Math.Pow(2, 2)" },
        { @"\bMathF\b", "MathF.Abs(x)" },
        { @"\bDecimalMath\b", "DecimalMath.Sqrt(2m)" },
        { @"\bTimeZoneInfo\b", "TimeZoneInfo.Utc" },
        { @"\bModifyOrder\b", "ModifyOrder(o)" },
        { @"\bIoc\b", "TimeInForce.Ioc" },
        { @"\bDateTime(Offset)?\s*\.\s*(Utc)?Now\b", "DateTime.UtcNow" },
        { @"\bDateTime\s*\.\s*Today\b", "DateTime.Today" },
        { @"new\s+Random\b|Random\s*\.\s*Shared", "new Random()" },
        { @"\bStopwatch\b|Environment\s*\.\s*TickCount", "Environment.TickCount64" },
    };

    [Theory]
    [MemberData(nameof(Forbidden))]
    public void The_sources_do_not_use(string pattern, string planted)
    {
        Assert.Matches(pattern, Code(planted));
        foreach (string file in Sources())
        {
            Assert.False(Regex.IsMatch(Code(File.ReadAllText(file)), pattern), $"{pattern} in {Path.GetFileName(file)}");
        }
    }

    [Fact]
    public void All_expected_sources_are_scanned() => Assert.Equal(
        ["DepthWedgeConfig.cs", "DepthWedgeModel.cs", "DepthWedgePlugin.cs", "DepthWedgeStrategy.Decisions.cs",
            "DepthWedgeStrategy.Orders.cs", "DepthWedgeStrategy.cs", "ExecutionState.cs"],
        Sources().Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));

    [Fact]
    public void Every_source_file_is_under_500_lines() =>
        Assert.All(Sources(), f => Assert.InRange(File.ReadAllLines(f).Length, 1, 499));
}
