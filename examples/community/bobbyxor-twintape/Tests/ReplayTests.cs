using System.Text.Json;
using Xunit;

namespace TwinTape.Tests;

public sealed class ReplayTests
{
    [Theory]
    [InlineData("clean", 6, "confirmed")]
    [InlineData("spike", 4, "divergent")]
    [InlineData("missing", 4, "missing")]
    [InlineData("duplicate", 4, "duplicate")]
    [InlineData("reordered", 4, "out-of-order")]
    [InlineData("partial", 2, "confirmed")]
    [InlineData("interruption", 0, "missing")]
    [InlineData("recovery", 4, "missing")]
    [InlineData("exit-outage", 2, "missing")]
    [InlineData("joint-rally", 6, "confirmed")]
    [InlineData("basis", 4, "divergent")]
    [InlineData("disagreement", 4, "no-impulse")]
    [InlineData("repeat-primary", 6, "confirmed")]
    [InlineData("stale", 4, "missing")]
    public void VerifyPairedReplay(string scenario, int orders, string health)
    {
        foreach (bool guard in new[] { false, true })
        {
            var row = JsonSerializer.SerializeToElement(Experiment.Run(scenario, guard));
            Assert.Equal(row.GetRawText(), JsonSerializer.Serialize(Experiment.Run(scenario, guard, reverse: true)));
            Assert.Equal(guard ? orders : 6, row.GetProperty("TotalOrders").GetInt32());
            var fills = row.GetProperty("fills");
            Assert.Equal(guard ? orders : 6, fills.GetArrayLength());
            var decisions = row.GetProperty("Decisions");
            Assert.Equal(health, decisions[2].GetProperty("Health").GetString());
            Assert.Equal(scenario == "repeat-primary" ? 1 : 0, row.GetProperty("DuplicatePrimaries").GetInt32());
            if (scenario == "spike" && !guard)
            {
                Assert.Equal(50050m, fills[2].GetProperty("price").GetDecimal());
            }

            if (scenario is "exit-outage" or "recovery")
            {
                Assert.Equal("Sell", fills[1].GetProperty("side").GetString());
                Assert.Equal(Experiment.Start + 121, fills[1].GetProperty("second").GetInt64());
            }

            if (scenario == "recovery")
            {
                Assert.Equal("enter", decisions[4].GetProperty("Action").GetString());
            }
        }
    }
}
