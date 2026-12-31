using System.Text.Json;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;

namespace Bytex.Adapters.Tests.Kraken;

// Why: Kraken spot takes one ohlc interval per symbol on a connection. Asked for a second on the same one it answers
// "Already subscribed to one ohlc interval on this symbol"; on another connection it accepts it. Measured 2027-01-01.
public sealed partial class KrakenDataClientTests
{
    private static readonly CandleSeries _fiveMinuteBars = CandleSeries.Parse("bx-candle:v2/KRAKEN/BTC-USD/minute/5/last/provider");

    private static async Task<JsonElement> NextRequestOnAsync(WsSession session)
    {
        while (true)
        {
            using JsonDocument doc = JsonDocument.Parse(await session.ReceiveTextAsync(Wait.Timeout));
            if (doc.RootElement.GetProperty("method").GetString() != "ping")
            {
                return doc.RootElement.Clone();
            }
        }
    }

    [Fact]
    public async Task A_second_bar_length_of_one_symbol_is_asked_for_on_its_own_connection()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        Assert.Equal(1, (await rig.NextRequestAsync()).GetProperty("params").GetProperty("interval").GetInt32());

        await rig.Client.SubscribeAsync(Commands.Bars(_fiveMinuteBars), CancellationToken.None);
        WsSession second = await rig.Server.NextSessionAsync(Wait.Timeout);
        JsonElement asked = await NextRequestOnAsync(second);
        Assert.Equal("subscribe", asked.GetProperty("method").GetString());
        Assert.Equal(5, asked.GetProperty("params").GetProperty("interval").GetInt32());

        await second.SendTextAsync(KrakenPayloads.Candle(
            "2026-09-25T17:45:00.000000000Z", "2026-09-25T17:50:00.000000Z", "83744.3", "83800.0", "83700.0", "83790.0", "1.5", interval: 5));
        await second.SendTextAsync(KrakenPayloads.Candle(
            "2026-09-25T17:50:00.000000000Z", "2026-09-25T17:55:00.000000Z", "83790.0", "83800.0", "83700.0", "83750.0", "0.5", interval: 5));
        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(_fiveMinuteBars, bar.CandleSeries);
        Assert.Equal(83790.0m, bar.Close.Value);

        await rig.Client.UnsubscribeAsync(new UnsubscribeBars(_fiveMinuteBars, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        JsonElement dropped = await NextRequestOnAsync(second);
        Assert.Equal("unsubscribe", dropped.GetProperty("method").GetString());
        Assert.Equal(5, dropped.GetProperty("params").GetProperty("interval").GetInt32());
    }

    [Fact]
    public async Task Both_bar_lengths_are_asked_for_again_after_the_client_is_reconnected()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextRequestAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_fiveMinuteBars), CancellationToken.None);
        await NextRequestOnAsync(await rig.Server.NextSessionAsync(Wait.Timeout));

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);

        List<int> intervals = [];
        for (int i = 0; i < 2; i++)
        {
            WsSession session = await rig.Server.NextSessionAsync(Wait.Timeout);
            intervals.Add((await NextRequestOnAsync(session)).GetProperty("params").GetProperty("interval").GetInt32());
        }

        Assert.Equal([1, 5], intervals.Order());
    }

    [Fact]
    public async Task A_bar_length_asked_for_during_an_outage_leaves_the_extra_connection_reconnecting()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextRequestAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_fiveMinuteBars), CancellationToken.None);
        WsSession second = await rig.Server.NextSessionAsync(Wait.Timeout);
        await NextRequestOnAsync(second);

        rig.Server.AcceptWebSockets = false;
        second.Drop();
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/KRAKEN/ETH-USD/minute/1/last/provider")), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/KRAKEN/ETH-USD/minute/5/last/provider")), CancellationToken.None);
        rig.Server.AcceptWebSockets = true;

        WsSession reopened = await rig.Server.NextSessionAsync(Wait.Timeout);
        List<string> asked = [];
        for (int i = 0; i < 2; i++)
        {
            JsonElement parameters = (await NextRequestOnAsync(reopened)).GetProperty("params");
            asked.Add($"{parameters.GetProperty("symbol")[0].GetString()} {parameters.GetProperty("interval").GetInt32()}");
        }

        Assert.Equal(["BTC/USD 5", "ETH/USD 5"], asked.Order());
    }
}
