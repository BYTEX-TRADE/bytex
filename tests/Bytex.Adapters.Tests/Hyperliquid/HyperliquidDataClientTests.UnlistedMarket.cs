using System.Text.Json;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Hyperliquid;

// Why: the venue answers a subscription to a coin it does not list by closing the connection, so one mistyped market
// would take the streams of every other market with it, and again after each reconnect.
public sealed partial class HyperliquidDataClientTests
{
    private static readonly MarketKey _unlisted = MarketKey.Parse("bx-market:v2/HYPERLIQUID/NOSUCH-PERP");

    public static TheoryData<string> StreamedKinds => ["quotes", "trades", "book", "bars", "mark", "index", "funding"];

    private static SubscribeCommand Streamed(string kind, MarketKey id) => kind switch
    {
        "quotes" => Commands.Quotes(id),
        "trades" => new SubscribeTradeTicks(id, null, Guid.NewGuid(), TestTradingRuntime.Now),
        "book" => Commands.Book(id),
        "bars" => Commands.Bars(new CandleSeries(id, _minute)),
        "mark" => new SubscribeMarkPrices(id, null, Guid.NewGuid(), TestTradingRuntime.Now),
        "index" => new SubscribeIndexPrices(id, null, Guid.NewGuid(), TestTradingRuntime.Now),
        _ => new SubscribeFundingRates(id, null, Guid.NewGuid(), TestTradingRuntime.Now),
    };

    [Theory]
    [MemberData(nameof(StreamedKinds))]
    public async Task A_market_the_venue_does_not_list_is_refused_and_never_sent(string kind)
    {
        await using Rig rig = await new Rig().ConnectAsync();

        SubscribeCommand unlisted = Streamed(kind, _unlisted);
        await rig.Client.SubscribeAsync(unlisted, CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Quotes(rig.Btc), CancellationToken.None);

        // The first thing on the wire is the listed market, so nothing was sent for the other.
        JsonElement sent = await rig.NextSubscriptionAsync();
        Assert.Equal("BTC", sent.GetProperty("subscription").GetProperty("coin").GetString());
        (SubscribeCommand failed, string reason) = Assert.Single(rig.Sink.SubscriptionFailures);
        Assert.Same(unlisted, failed);
        Assert.Contains("NOSUCH-PERP", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listed_market_that_was_not_loaded_is_looked_up_and_subscribed()
    {
        await using Rig rig = await new Rig(loadAll: false).ConnectAsync();
        Assert.Empty(rig.Sink.Instruments);

        await rig.Client.SubscribeAsync(Commands.Quotes(rig.Btc), CancellationToken.None);

        JsonElement sent = await rig.NextSubscriptionAsync();
        Assert.Equal("BTC", sent.GetProperty("subscription").GetProperty("coin").GetString());
        Assert.Equal(rig.Btc, Assert.Single(rig.Sink.Instruments).Id);
        Assert.Empty(rig.Sink.SubscriptionFailures);

        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
    }
}
