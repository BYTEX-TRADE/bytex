using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateRecordedDataTests
{
    [Fact]
    public async Task Issue3463_Internal_liquidation_transfer_never_enters_the_public_trade_series()
    {
        using Fixture f = new(GateProductType.Futures);
        await f.Instruments.LoadAllAsync(default);
        const string trades = """
            [{"id":511,"contract":"BTC_USDT","price":"41000","size":12,"create_time_ms":"1699999999.1","is_internal":true},
             {"id":512,"contract":"BTC_USDT","price":"35000","size":7,"create_time_ms":"1699999999.2","is_internal":false},
             {"id":513,"contract":"BTC_USDT","price":"35001","size":-4,"create_time_ms":"1699999999.3"}]
            """;
        await f.Messages($$"""{"channel":"futures.trades","event":"update","result":{{trades}} }""");
        string[] expected = ["512", "513"];
        Assert.Equal(expected, f.Sink.TakeData().Cast<TradeTick>().Select(t => t.TradeId.Value));
        f.Venue.Reply = _ => trades;
        await f.Client.RequestAsync(Commands.RequestTrades(_btc, UnixNanos.FromSeconds(1699999999), TestTradingRuntime.Now, 3), default);
        Assert.Equal(expected, (await f.Sink.NextResponseAsync()).Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
    }
}
