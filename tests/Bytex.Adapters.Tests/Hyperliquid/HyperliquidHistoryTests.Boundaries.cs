using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Portfolios;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging.Abstractions;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidHistoryTests
{
    [Theory]
    [InlineData(2024, 2)]
    [InlineData(2025, 2)]
    [InlineData(2025, 10)]
    public async Task Issue2675_History_includes_the_whole_month_only_at_calendar_close(int year, int month)
    {
        var open = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);
        long from = open.ToUnixTimeMilliseconds();
        var end = open.AddMonths(1);
        string rows = $$"""
            [{"s":"BTC","i":"1M","t":{{from}},"T":{{end.ToUnixTimeMilliseconds() - 1}},
              "o":"21000","h":"22000","l":"20900","c":"21100","v":"2"}]
            """;
        await using Rig rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta),
            (HyperliquidReads.CandleSnapshot, rows))).ReadyAsync();
        var series = new CandleSeries(rig.Btc.Id, new SamplingRule(1, SamplingMethod.Month, PriceType.Last));
        var close = UnixNanos.FromDateTimeOffset(end);
        Assert.Empty(await HyperliquidHistory.FetchBarsAsync(rig.Http, rig.Btc, series, null, null, 2, close.AddNanos(-1)));
        var bar = Assert.Single(await HyperliquidHistory.FetchBarsAsync(rig.Http, rig.Btc, series, close, close, 1, close));
        Assert.Equal(close, bar.EventTime);
        using var request = JsonDocument.Parse(rig.Server.Requests.Last().Body);
        Assert.True(request.RootElement.GetProperty("req").GetProperty("startTime").GetInt64() <= from);
    }

    [Fact]
    public async Task Issue5454_Loaded_perpetual_constrains_quote_notional_independently_of_lot_size()
    {
        await using Rig rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta))).ReadyAsync();
        Assert.Equal(new Money(10m, Currency.FromCode("USDC", 8)), rig.Btc.MinNotional);
        Assert.Equal(rig.Btc.SizeIncrement, rig.Btc.MinQuantity);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public async Task Issue5454_Perp_limit_validated_before_venue_dispatch(int value, bool allowed)
    {
        await using Rig rig = await new Rig(Info((HyperliquidReads.Meta, HyperliquidPayloads.Meta))).ReadyAsync();
        var host = new ModuleHostId("CHECK-001");
        var clock = new TestClock(TestTradingRuntime.Now);
        var bus = new MessageBus(host);
        var cache = new Cache();
        cache.AddInstrument(rig.Btc);
        var policy = new OrderPolicy(bus, cache, new Portfolio(cache, bus));
        policy.Initialize(clock, NullLoggerFactory.Instance);
        List<object> commands = [];
        List<object> events = [];
        bus.Register(Endpoints.OrderCoordinatorExecute, commands.Add);
        bus.Register(Endpoints.OrderCoordinatorProcess, events.Add);
        var factory = new OrderFactory(host, new StrategyId("LIMIT-001"), clock);
        var order = factory.Limit(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.001m), rig.Btc.MakePrice(value * 1000m));
        bus.Send(Endpoints.OrderPolicyExecute, new SubmitOrder(host, order.StrategyId, order, null, null, null,
            Guid.NewGuid(), clock.Timestamp));
        if (allowed)
        {
            Assert.Same(order, Assert.IsType<SubmitOrder>(Assert.Single(commands)).Order);
            Assert.Empty(events);
        }
        else
        {
            Assert.Empty(commands);
            Assert.StartsWith("NOTIONAL_LESS_THAN_MIN", Assert.IsType<OrderDenied>(Assert.Single(events)).Reason, StringComparison.Ordinal);
        }
    }
}
