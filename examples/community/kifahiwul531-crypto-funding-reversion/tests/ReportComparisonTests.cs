using System.Text;
using Bytex.Community.FundingReversion.Prep;
using Xunit;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class ReportComparisonTests
{
    private const string _report = """
        {"runStarted":100,"runFinished":110,"elapsedSeconds":0.01,"backtestStart":1,"pnl":0.00000001,"trades":[{"elapsedSeconds":5}]}
        """;

    private static byte[] Replay(string json) => ReportComparison.ReplayBytes(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void OnlyThreeTopLevelNumericTimingValuesMayVary()
    {
        const string later = """
            {"runStarted":9000,"runFinished":9123,"elapsedSeconds":0.123,"backtestStart":1,"pnl":0.00000001,"trades":[{"elapsedSeconds":5}]}
            """;
        Assert.Equal(Replay(_report), Replay(later));
        Assert.NotEqual(Replay(_report), Replay(_report.Replace("0.00000001", "0.00000002", StringComparison.Ordinal)));
        Assert.NotEqual(Replay(_report), Replay(_report.Replace("0.00000001", "1E-8", StringComparison.Ordinal)));
        Assert.NotEqual(Replay(_report), Replay(_report.Replace(":5}", ":6}", StringComparison.Ordinal)));
        Assert.NotEqual(Replay(_report), Replay(_report.Replace(":1,", ":2,", StringComparison.Ordinal)));
        Assert.NotEqual(Replay(_report), Replay(_report + "\n"));
    }

    [Fact]
    public void MissingOrStructuredTimingFieldsAreRefused()
    {
        Assert.Throws<InvalidDataException>(() => Replay("{}"));
        Assert.Throws<InvalidDataException>(() => Replay(_report.Replace("0.01,", "[1],", StringComparison.Ordinal)));
    }
}
