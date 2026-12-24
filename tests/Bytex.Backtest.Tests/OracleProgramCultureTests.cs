using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Bytex.Backtest.Tests.Support;
using Bytex.Examples.Oracle;

namespace Bytex.Backtest.Tests;

public sealed class OracleProgramCultureTests
{
    [Fact]
    public void BenchmarkOutputUsesInvariantNumericFormattingUnderCommaDecimalCulture()
    {
        Type program = typeof(OracleConfig).Assembly.GetType("Bytex.Examples.Program", throwOnError: true)!;
        MethodInfo main = program.GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;
        TextWriter originalOutput = Console.Out;
        using StringWriter output = new(CultureInfo.InvariantCulture);

        int exitCode;
        try
        {
            using CommaDecimalCulture _ = new();
            Console.SetOut(output);
            exitCode = (int)main.Invoke(null, [new[] { "backtest-oracle", "5000" }])!;
        }
        finally
        {
            Console.SetOut(originalOutput);
        }

        string benchmarkOutput = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Matches(@"win rate: \d+\.\d{2}%", benchmarkOutput);
        Assert.Matches(@"USDT commissions: -?\d+\.\d{8}", benchmarkOutput);
        Assert.DoesNotMatch(@"win rate: \d+,\d{2}%", benchmarkOutput);
        Assert.DoesNotMatch(@"USDT commissions: -?\d+,\d{8}", benchmarkOutput);
    }
}
