using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidHistoryTests
{
    [Fact]
    public async Task Issue3367_BatchTwo_RepeatedFullPageStopsWithoutRepeatingSettlements()
    {
        string page = JsonSerializer.Serialize(Enumerable.Range(0, HyperliquidVenue.FundingPage)
            .Select(i => new { time = FirstOpenMs + i, fundingRate = "0.001" }));
        int pages = 0;
        await using var rig = await new Rig(req =>
            req.Body.Contains("fundingHistory", StringComparison.Ordinal)
                ? StubResponse.Json(++pages <= 2 ? page : "[]")
                : StubResponse.Json(HyperliquidPayloads.Meta)).ReadyAsync();

        var rates = await HyperliquidHistory.FetchFundingRatesAsync(rig.Http, rig.Btc.Id, FirstOpenMs, NowMs);
        Assert.Equal(2, pages);
        Assert.Equal(HyperliquidVenue.FundingPage, rates.Select(r => r.EventTime).Distinct().Count());
        Assert.Equal(HyperliquidVenue.FundingPage, rates.Count);
    }

    [Fact]
    public async Task Issue4588_BatchTwo_SubmillisecondLowerBoundIsInclusiveAndPrecise()
    {
        await using var rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta),
            (HyperliquidReads.FundingHistory, HyperliquidPayloads.BtcFunding))).ReadyAsync();
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1790352000015L);
        var end = at.AddMinutes(61);
        var exact = await HyperliquidHistory.FetchFundingRatesAsync(rig.Http, rig.Btc.Id, at, end);
        var after = await HyperliquidHistory.FetchFundingRatesAsync(rig.Http, rig.Btc.Id, at.AddTicks(1000), end);
        Assert.Equal(2, exact.Count);
        Assert.Equal(exact[1].EventTime, Assert.Single(after).EventTime);
    }

    [Fact]
    public async Task Issue4677_BatchTwo_EmptyWindowsAvoidTheNetwork()
    {
        await using var rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta),
            (HyperliquidReads.CandleSnapshot, HyperliquidPayloads.BtcHourlyCandles))).ReadyAsync();
        var now = UnixNanos.FromMilliseconds(NowMs);
        Assert.Empty(await BarsAsync(rig, limit: 0));
        Assert.Empty(await BarsAsync(rig, now, UnixNanos.FromMilliseconds(NowMs - 1)));
        Assert.Empty(await BarsAsync(rig, UnixNanos.FromMilliseconds(NowMs + 1)));
        Assert.DoesNotContain(rig.Server.RequestsTo(HyperliquidVenue.InfoPath),
            r => r.Body.Contains("candleSnapshot", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Issue4735_BatchTwo_WindowKeepsOnlyMatchingInstrumentAndInterval()
    {
        string rows = JsonSerializer.Serialize(new[] { ("BTC", "1h"), ("ETH", "1h"), ("BTC", "1m") }
            .Select((pair, i) => new { s = pair.Item1, i = pair.Item2, t = FirstOpenMs + i * HourMs,
                o = "91", h = "93", l = "89", c = "92", v = "15" }));
        await using var rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta),
            (HyperliquidReads.CandleSnapshot, rows))).ReadyAsync();
        Assert.Equal(UnixNanos.FromMilliseconds(FirstOpenMs + HourMs), Assert.Single(await BarsAsync(rig)).EventTime);
    }

    [Fact]
    public async Task Issue3919_BatchTwo_HistoryCannotLabelTradesAsBids()
    {
        await using var rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta),
            (HyperliquidReads.CandleSnapshot, HyperliquidPayloads.BtcHourlyCandles))).ReadyAsync();
        Assert.NotEmpty(await BarsAsync(rig));
        var series = new CandleSeries(rig.Btc.Id, _hourly with { PriceType = PriceType.Bid });
        await Assert.ThrowsAsync<NotSupportedException>(() => HyperliquidHistory.FetchBarsAsync(
            rig.Http, rig.Btc, series, null, null, null, UnixNanos.FromMilliseconds(NowMs)));
    }
}
