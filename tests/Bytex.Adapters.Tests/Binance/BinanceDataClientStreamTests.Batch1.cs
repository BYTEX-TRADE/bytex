using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceDataClientStreamTests
{
    [Fact]
    public async Task Issue4090_Reopening_restores_both_futures_routes()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        var bars = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/minute/1/last/provider");
        await rig.Client.SubscribeAsync(Commands.Bars(bars), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Quotes(_perpBtc), CancellationToken.None);
        await rig.NextControlMessageAsync(rig.Market);
        await rig.NextControlMessageAsync(rig.Session);

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        var first = await rig.Server.NextSessionAsync();
        var other = await rig.Server.NextSessionAsync();
        var (market, book) = first.Path.StartsWith("/market", StringComparison.Ordinal) ? (first, other) : (other, first);
        Assert.Equal("SUBSCRIBE btcusdt@bookTicker", await rig.NextControlMessageAsync(book));
        Assert.Equal("SUBSCRIBE btcusdt@kline_1m", await rig.NextControlMessageAsync(market));
        await market.SendTextAsync(BinancePayloads.KlineClosed);
        Assert.Equal(bars, Assert.IsType<Bar>(await rig.Sink.NextDataAsync()).CandleSeries);
    }

    [Fact]
    public async Task Issue4688_Spot_sequence_gap_refreshes_before_publishing()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        await rig.Client.SubscribeAsync(Commands.Book(_spotBtc), CancellationToken.None);
        Assert.True(Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync()).IsSnapshot);
        rig.Server.Handler = new Routes().On("GET", "/api/v3/depth",
            BinancePayloads.DepthSnapshot.Replace("1027024", "1027030", StringComparison.Ordinal)).Handle;
        await rig.Session.SendTextAsync(BinancePayloads.DepthUpdate.Replace("157,\"u\":160", "1027029,\"u\":1027030", StringComparison.Ordinal));

        var recovered = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.True(recovered.IsSnapshot);
        Assert.Equal(1027030UL, recovered.Sequence);
    }

    [Fact]
    public async Task Issue4688_Futures_previous_ID_must_match_after_bridging_the_snapshot()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.CoinMFutures);
        await rig.Client.SubscribeAsync(Commands.Book(_coinMBtc), CancellationToken.None);
        var snapshot = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        string next = BinancePayloads.CoinMDepthUpdate.Replace("11660059838224", "11660051107935", StringComparison.Ordinal);
        await rig.Session.SendTextAsync(next);
        var bridged = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.False(bridged.IsSnapshot);
        Assert.True(bridged.Sequence > snapshot.Sequence);
        rig.Server.Handler = new Routes().On("GET", "/dapi/v1/depth",
            BinancePayloads.CoinMDepthSnapshot.Replace("11660051107935", "11660059844306", StringComparison.Ordinal)).Handle;
        await rig.Session.SendTextAsync(next.Replace("11660051107935", "11660059844305", StringComparison.Ordinal)
            .Replace("11660059844303", "11660059844306", StringComparison.Ordinal));
        var recovered = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.True(recovered.IsSnapshot);
        Assert.Equal(11660059844306UL, recovered.Sequence);
    }

    [Fact]
    public async Task Issue5884_A_failed_snapshot_after_reconnect_is_retried()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        await rig.Client.SubscribeAsync(Commands.Book(_spotBtc), CancellationToken.None);
        await rig.Sink.NextDataAsync();
        int attempts = 0;
        rig.Server.Handler = new Routes().On("GET", "/api/v3/depth", _ =>
            Interlocked.Increment(ref attempts) == 1 ? StubResponse.Error(400, "{}") : StubResponse.Json(BinancePayloads.DepthSnapshot)).Handle;
        rig.Session.Drop();

        var snapshot = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.True(snapshot.IsSnapshot);
        Assert.True(Volatile.Read(ref attempts) >= 2);
        var restored = await rig.Server.NextSessionAsync();
        await restored.SendTextAsync(BinancePayloads.DepthUpdate.Replace("157,\"u\":160", "1027025,\"u\":1027028", StringComparison.Ordinal));
        var delta = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.False(delta.IsSnapshot);
        Assert.Equal(1027028UL, delta.Sequence);
    }
}
