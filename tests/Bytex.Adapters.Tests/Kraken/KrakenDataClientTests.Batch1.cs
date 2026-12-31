using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenDataClientTests
{
    [Fact]
    public async Task Issue4462_Original_trade_interest_survives_reopening_Spotsession()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_btc), CancellationToken.None);
        await rig.Session.ReceiveTextAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        var reopened = await rig.Server.NextSessionAsync();
        Assert.Contains("trade", await reopened.ReceiveTextAsync(), StringComparison.Ordinal);
        await reopened.SendTextAsync(KrakenPayloads.Trade);
        Assert.Equal(_btc, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).MarketKey);
    }

    [Fact]
    public async Task Issue4462_Original_trade_interest_survives_reopening_Futuressession()
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_perp), CancellationToken.None);
        await rig.Session.ReceiveTextAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        var reopened = await rig.Server.NextSessionAsync();
        Assert.Contains("trade", await reopened.ReceiveTextAsync(), StringComparison.Ordinal);
        await reopened.SendTextAsync(KrakenPayloads.FuturesTrade);
        Assert.Equal(_perp, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).MarketKey);
    }

    [Fact]
    public async Task Issue3705_Depth_subscription_yields_snapshot_and_removal()
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_perp), CancellationToken.None);
        await rig.NextRequestAsync();
        await rig.Session.SendTextAsync(KrakenPayloads.FuturesBookSnapshot);
        await rig.Session.SendTextAsync(KrakenPayloads.FuturesBookRemovesTopAsk);

        var batches = new List<OrderBookDeltas>();
        while (batches.Count < 2)
        {
            if (await rig.Sink.NextDataAsync() is OrderBookDeltas batch) { batches.Add(batch); }
        }
        Assert.True(batches[0].IsSnapshot);
        Assert.Contains(batches[0].Deltas, d => d.Action == BookAction.Add && d.Order.Price.Value == 83999m);
        Assert.Contains(batches[1].Deltas, d => d.Action == BookAction.Delete && d.Order.Price.Value == 83999m);
    }
}
