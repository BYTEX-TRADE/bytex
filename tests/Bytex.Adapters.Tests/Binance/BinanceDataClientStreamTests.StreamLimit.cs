using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceDataClientStreamTests
{
    // Why: Binance allows 1024 streams on one connection. Asked for one more it answers "Too many subscriptions", stops
    // sending and closes the connection, and a client that sends the same set again on reconnect is closed again, so
    // none of the streams delivers. The stream that does not fit has to be refused here and never reach the wire.
    private static MarketKey Numbered(int i) => MarketKey.Parse($"bx-market:v2/BINANCE/S{i}USDT");

    private static async Task<List<string>> FillAsync(Rig rig, int count)
    {
        for (int i = 0; i < count; i++)
        {
            await rig.Client.SubscribeAsync(Commands.Trades(Numbered(i)), CancellationToken.None);
        }

        List<string> sent = [];
        while (sent.Count < Math.Min(count, 1024))
        {
            sent.AddRange((await NextControlAsync(rig.Session)).Streams);
        }

        return sent;
    }

    private static async Task<(string Method, string[] Streams)> NextControlAsync(WsSession session)
    {
        using JsonDocument doc = JsonDocument.Parse(await session.ReceiveTextAsync());
        return (doc.RootElement.GetProperty("method").GetString()!,
            [.. doc.RootElement.GetProperty("params").EnumerateArray().Select(p => p.GetString()!)]);
    }

    [Fact]
    public async Task A_stream_past_the_connections_limit_is_refused_and_never_sent()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        List<string> sent = await FillAsync(rig, 1024);
        Assert.Empty(rig.Sink.SubscriptionFailures);

        SubscribeCommand[] extra =
        [
            Commands.Trades(Numbered(1024)),
            Commands.Quotes(_spotBtc),
            Commands.Book(_spotBtc),
            Commands.Bars(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider")),
        ];
        foreach (SubscribeCommand command in extra)
        {
            await rig.Client.SubscribeAsync(command, CancellationToken.None);
        }

        Assert.Equal(extra, rig.Sink.SubscriptionFailures.Select(f => f.Command));
        Assert.All(rig.Sink.SubscriptionFailures, f => Assert.Contains("1024", f.Reason));
        Assert.DoesNotContain(rig.Server.Requests, r => r.Path == "/api/v3/depth");
        Assert.Equal(1024, sent.Distinct().Count());

        // A stream already carried is not a new one.
        await rig.Client.SubscribeAsync(Commands.Trades(Numbered(0)), CancellationToken.None);
        Assert.Equal(extra.Length, rig.Sink.SubscriptionFailures.Count);

        // Giving one up makes room, and the venue has to hear of that before it is asked for the replacement. The
        // first of these two takes the last send the pacing window allows, so the next two wait and go out together.
        await rig.Client.UnsubscribeAsync(new UnsubscribeTradeTicks(Numbered(1), null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.UnsubscribeAsync(new UnsubscribeTradeTicks(Numbered(0), null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.SubscribeAsync(extra[0], CancellationToken.None);
        Assert.Equal(extra.Length, rig.Sink.SubscriptionFailures.Count);

        List<string> after = [];
        while (!after.Contains("SUBSCRIBE s1024usdt@trade"))
        {
            (string method, string[] streams) = await NextControlAsync(rig.Session);
            after.AddRange(streams.Select(s => method + " " + s));
        }

        Assert.Equal(["UNSUBSCRIBE s1usdt@trade", "UNSUBSCRIBE s0usdt@trade", "SUBSCRIBE s1024usdt@trade"], after);
    }

    [Fact]
    public async Task The_limit_is_counted_for_each_connection_on_its_own()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        await FillAsync(rig, 1024);

        await rig.Client.SubscribeAsync(Commands.Mark(_perpBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Quotes(_perpBtc), CancellationToken.None);

        Assert.Equal("SUBSCRIBE btcusdt@markPrice@1s", await rig.NextControlMessageAsync(rig.Market));
        Assert.IsType<SubscribeQuoteTicks>(Assert.Single(rig.Sink.SubscriptionFailures).Command);
    }
}
