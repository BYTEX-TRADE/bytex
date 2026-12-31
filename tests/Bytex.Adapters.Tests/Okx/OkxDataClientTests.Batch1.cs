using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxDataClientTests
{
    [Fact]
    public async Task Issue4103_Reopened_routes_resume_their_own_feeds()
    {
        await using Rig rig = new();
        await rig.ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Quotes(_pair), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Bars(_pairBars), CancellationToken.None);
        await rig.Public.ReceiveTextAsync();
        await rig.Business.ReceiveTextAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.ConnectAsync();
        Assert.Contains("tickers", await rig.Public.ReceiveTextAsync(), StringComparison.Ordinal);
        Assert.Contains("candle1m", await rig.Business.ReceiveTextAsync(), StringComparison.Ordinal);
        await rig.Public.SendTextAsync(OkxPayloads.SpotTicker);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        await rig.Business.SendTextAsync(OkxPayloads.ClosedCandle);
        Assert.Equal(_pairBars, Assert.IsType<Bar>(await rig.Sink.NextDataAsync()).CandleSeries);
    }
}
