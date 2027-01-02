using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidDataClientTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public async Task Issue2675_Live_successor_closes_calendar_month(int month)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(new CandleSeries(rig.Btc,
            new SamplingRule(1, SamplingMethod.Month, PriceType.Last))), default);
        await rig.NextSubscriptionAsync();
        var start = new DateTimeOffset(2024, month, 1, 0, 0, 0, TimeSpan.Zero);
        foreach (var date in new[] { start, start.AddMonths(1) })
        {
            await rig.Session.SendTextAsync($$"""
                {"channel":"candle","data":{"s":"BTC","i":"1M","t":{{date.ToUnixTimeMilliseconds()}},
                 "T":{{date.AddMonths(1).ToUnixTimeMilliseconds() - 1}},
                 "o":"21000","h":"22000","l":"20900","c":"21100","v":"2"} }
                """);
        }
        var bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(UnixNanos.FromDateTimeOffset(start.AddMonths(1)), bar.EventTime);
    }
}
