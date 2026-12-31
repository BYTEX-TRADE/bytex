using System.Globalization;
using System.Text;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetHistoryTests
{
    [Fact]
    public async Task Issue4653_BatchTwo_OverlapDoesNotConsumeTheRequestedLimit()
    {
        int calls = 0;
        await using var server = new LoopbackServer(_ =>
        {
            int[] stamps = ++calls switch
            {
                1 => Enumerable.Repeat(3, BitgetVenue.FundingPage).ToArray(),
                2 => Enumerable.Range(0, BitgetVenue.FundingPage).Select(i => i == 0 ? 3 : 2).ToArray(),
                _ => [2, 1],
            };
            var list = stamps.Select(i => new { symbol = "BTCUSDT", fundingTime = FundingAt(i), fundingRate = "0.001" });
            return StubResponse.Json(BitgetPayloads.Envelope(System.Text.Json.JsonSerializer.Serialize(list)));
        });
        using var http = Http(server);
        var rates = await BitgetHistory.FetchFundingRatesAsync(http, _perp, null, null, 3);
        Assert.Equal(new[] { FundingAt(1), FundingAt(2), FundingAt(3) }, rates.Select(r => r.EventTime.ToMilliseconds()));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Issue5304_BatchTwo_HistoryExcludesAnInvertedRange()
    {
        string payload = BitgetPayloads.Envelope(FormattableString.Invariant(
            $"[[\"{OpenOf(0)}\",\"100\",\"99\",\"101\",\"100\",\"1\",\"0\"],[\"{OpenOf(1)}\",\"100\",\"103\",\"99\",\"102\",\"3\",\"0\"]]"));
        await using var server = new LoopbackServer(_ => StubResponse.Json(payload));
        using var http = Http(server);
        var bars = await BitgetHistory.FetchBarsAsync(http, Contract(), _candleSeries,
            UnixNanos.FromMilliseconds(OpenOf(0)), null, null, UnixNanos.FromMilliseconds(OpenOf(3)));
        var bar = Assert.Single(bars);
        Assert.Equal((100m, 103m, 99m, 102m), (bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value));
    }
}
