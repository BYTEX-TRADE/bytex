using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenDataClientTests
{
    [Theory]
    [InlineData("")]
    [InlineData(",\"relative_funding_rate\":0")]
    public async Task Issue5450_Zero_funding_replaces_the_prior_rate_without_inventing_rates_on_partial_ticks(string rate)
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        await rig.Client.SubscribeAsync(new Core.Model.Commands.SubscribeFundingRates(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None);
        await rig.NextRequestAsync();

        const string prefix = """{"feed":"ticker","product_id":"PF_XBTUSD","time":1790362000000""";
        await rig.Session.SendTextAsync(prefix + ""","relative_funding_rate":0.00015}""");
        Assert.Equal(0.00015m, Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync()).Rate);

        await rig.Session.SendTextAsync(prefix + "}");
        await rig.Session.SendTextAsync(prefix + ""","relative_funding_rate":null,"next_funding_rate_time":1790362700000}""");
        await rig.Session.SendTextAsync(prefix + ""","next_funding_rate_time":1790362800000""" + rate + "}");
        var zero = Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(_perp, zero.MarketKey);
        Assert.Equal(0m, zero.Rate);
        Assert.Equal(UnixNanos.FromMilliseconds(1790362800000L), zero.NextFundingTime);
    }
}
