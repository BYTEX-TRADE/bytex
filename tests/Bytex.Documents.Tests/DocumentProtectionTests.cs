using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class DocumentProtectionTests
{
    private sealed record Observation(DocumentStrategy Strategy, ICache Cache);

    private static Observation Run(string nodes, string edges,
        (decimal Open, decimal High, decimal Low, decimal Close)[] candles, bool repeat = true,
        IDictionary<string, byte[]>? saved = null, int minute = 1, Instrument? instrument = null, decimal balance = 10_000m,
        BarExecutionMode path = BarExecutionMode.OhlcPath)
    {
        string json = $$"""
            {
              "schemaVersion": "2.0", "id": "risk-probe", "name": "Risk probe",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                {{nodes}}
              ],
              "edges": [ {{edges}} ],
              "repeat": { "enabled": {{(repeat ? "true" : "false")}} }
            }
            """;
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));
        instrument ??= Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "protection",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = saved is not null },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            BarExecution = path,
            StartingBalances = [new Money(balance, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        List<IData> data = [];
        foreach ((decimal open, decimal high, decimal low, decimal close) in candles)
        {
            UnixNanos timestamp = UnixNanos.FromSeconds(1_735_689_600 + 60 * minute++);
            data.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low),
                instrument.MakePrice(close), instrument.MakeQuantity(100m), timestamp, timestamp));
        }

        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Guard-001") });
        engine.AddStrategy(strategy);
        if (saved is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
        }

        engine.Run();
        return new Observation(strategy, engine.TradingRuntime.Cache);
    }

    private const string Signal = """
        { "id": "signal", "type": "cond.compare", "params": { "op": "gt", "value": "99.5" } },
        """;

    private const string Entry = """
        { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } } },
        { "id": "guard", "type": "risk.exit", "params": {
            "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "4" } },
            "target": { "unit": "percent", "value": "10" }, "trail": { "enabled": false }
        } }
        """;

    private const string Trigger = """
        { "from": "bars:close", "to": "signal:a" },
        { "from": "signal:out", "to": "buy:trigger" }
        """;

    private const string Guard = """
        { "from": "buy:position", "to": "guard:position" }
        """;

    private const string Bracket = """
        { "id": "stop", "type": "level.pinned", "params": { "price": "80" } },
        { "id": "target", "type": "level.pinned", "params": { "price": "110" } },
        { "id": "buy", "type": "act.bracket", "params": { "side": "buy", "sizing": { "mode": "fixed", "value": "1" } } }
        """;

    private const string Levels = """
        { "from": "stop:price", "to": "buy:stop" }, { "from": "target:price", "to": "buy:target" }
        """;

    [Fact]
    public void Finishing_a_single_run_cancels_the_unfilled_ladder_before_another_entry()
    {
        const string nodes = """
            { "id": "top", "type": "level.pinned", "params": { "price": "100" } },
            { "id": "bottom", "type": "level.pinned", "params": { "price": "90" } },
            { "id": "buy", "type": "act.ladder", "params": { "levels": 3, "side": "buy", "sizing": { "mode": "fixed", "value": "3" } } },
            { "id": "guard", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "4" } },
                "target": { "unit": "percent", "value": "5" }, "trail": { "enabled": false }
            } }
            """;
        const string limits = """
            { "from": "bottom:price", "to": "buy:from" }, { "from": "top:price", "to": "buy:to" }
            """;
        Observation run = Run(Signal + nodes, Trigger + ", " + Guard + ", " + limits,
            [(101, 101, 101, 101), (101, 101, 99, 100), (100, 106, 100, 106), (106, 106, 88, 88)], repeat: false);
        Assert.Equal("finished", run.Strategy.StopReason);
        Assert.Single(run.Cache.Positions());
        Assert.Empty(run.Cache.PositionsOpen());
        Assert.Empty(run.Cache.OrdersOpen());
        Assert.Equal(2, run.Cache.Orders().Count(order => order.IsBuy && order.Status == OrderStatus.Canceled));
    }

    [Theory]
    [InlineData("all", 3)]
    [InlineData("buys", 3)]
    [InlineData("exits", 5)]
    public void Cancel_scope_includes_the_local_twap_instruction(string scope, int expected)
    {
        string nodes = $$"""
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market",
                "sizing": { "mode": "fixed", "value": "5" },
                "work": { "algorithm": "twap", "horizonMinutes": "5", "intervalMinutes": "1" } } },
            { "id": "clock", "type": "flow.timer", "params": { "everyBars": 3 } },
            { "id": "takeBack", "type": "act.cancel", "params": { "scope": "{{scope}}" } }
            """;
        const string cancel = """{ "from": "clock:tick", "to": "takeBack:trigger" }""";
        Observation run = Run(Signal + nodes, Trigger + ", " + cancel,
            Enumerable.Repeat((100m, 100m, 100m, 100m), 7).ToArray());
        var parent = Assert.Single(run.Cache.Orders(), o => !o.IsSpawned);
        Assert.Equal(expected, run.Cache.OrdersForExecSpawn(parent.ClientOrderId).Count);
        Assert.Equal(expected, Assert.Single(run.Cache.PositionsOpen()).Quantity.Value);
    }

    [Fact]
    public void Connected_entry_rests_at_the_requested_limit()
    {
        Observation run = Run(Signal + """{ "id": "bid", "type": "level.pinned", "params": { "price": "90" } }, """ + Bracket,
            Trigger + ", " + Levels + """, { "from": "bid:price", "to": "buy:entry" }""", [(100, 100, 100, 100)]);
        Assert.Empty(run.Cache.Positions());
        Order entry = Assert.Single(run.Cache.OrdersOpen(), o => o.IsBuy);
        Assert.Equal(OrderType.Limit, entry.Type);
        Assert.Equal(90m, entry.Price?.Value);
    }

    [Fact]
    public void A_target_hit_before_the_signal_cannot_reopen_a_single_run()
    {
        Observation run = Run(Signal + Bracket, Trigger + ", " + Levels,
            [(100, 100, 100, 100), (100, 100, 99, 99), (99, 111, 99, 101)], repeat: false);
        Assert.Equal("finished", run.Strategy.StopReason);
        Assert.Single(run.Cache.Positions());
        Assert.Empty(run.Cache.PositionsOpen());
        Assert.Equal(3, run.Cache.Orders().Count);
        Assert.Single(run.Cache.Orders(), o => o.IsBuy && o.Type == OrderType.Market);
    }

    [Fact]
    public void Reentry_after_a_stop_is_protected_on_the_same_close()
    {
        Observation run = Run(Signal + Entry, Trigger + ", " + Guard,
            [(100, 100, 100, 100), (100, 100, 99, 99), (99, 101, 95, 101)]);
        Assert.Equal(2, run.Cache.Positions().Count);
        Assert.Single(run.Cache.PositionsOpen());
        Assert.Equal(true, run.Strategy.LastValues["guard:managing"]);
        Assert.Equal(true, run.Strategy.LastValues["guard:closed"]);
        Assert.Single(run.Cache.OrdersOpen(), o => o.IsReduceOnly && o.Type == OrderType.StopMarket);
        Assert.Single(run.Cache.OrdersOpen(), o => o.IsReduceOnly && o.Type == OrderType.Limit);
    }

    [Theory]
    [InlineData(95, 100, BarExecutionMode.TickSizePath, 2)]
    [InlineData(97, 111, BarExecutionMode.TickSizePath, 2)]
    [InlineData(95, 100, BarExecutionMode.OhlcPath, 1)]
    public void Exits_cover_the_entire_scale_in_during_one_bar(decimal low, decimal high, BarExecutionMode path, decimal expectedPeak)
    {
        const string add = """
            { "id": "add", "type": "act.dca", "params": { "count": 1, "firstStep": { "unit": "percent", "value": "2" }, "firstSize": "1" } }
            """;
        const string wire = """
            { "from": "signal:out", "to": "add:trigger" }, { "from": "buy:position", "to": "add:position" }
            """;
        Observation run = Run(Signal + Entry + ", " + add, Trigger + ", " + Guard + ", " + wire,
            [(100, 100, 100, 100), (100, high, low, high > 100m ? high : low)], path: path);
        Assert.Equal(expectedPeak, Assert.Single(run.Cache.Positions()).PeakQuantity.Value);
        Assert.Empty(run.Cache.PositionsOpen());
        Assert.Empty(run.Cache.OrdersOpen());
    }

    [Fact]
    public void Another_entry_filling_before_the_safety_orders_cannot_push_the_position_over_the_dca_cap()
    {
        const string nodes = """
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market",
                "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "bid", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "onlyWhenFlat": false,
                "offset": { "unit": "price", "value": "1" }, "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "add", "type": "act.dca", "params": { "count": 2, "firstStep": { "unit": "percent", "value": "2" },
                "stepScale": "2", "volumeScale": "1", "maxTotalSize": "3" } }
            """;
        const string wire = """
            { "from": "signal:out", "to": "bid:trigger" },
            { "from": "signal:out", "to": "add:trigger" }, { "from": "buy:position", "to": "add:position" }
            """;
        // The separate bid fills at 99. Both safety orders would then trade before the next frame.
        Observation run = Run(Signal + nodes, Trigger + ", " + wire,
            [(100, 100, 100, 100), (100, 100, 95, 95)], path: BarExecutionMode.TickSizePath);

        Assert.Equal(3m, Assert.Single(run.Cache.PositionsOpen()).PeakQuantity.Value);
        var orders = run.Cache.Orders();
        Assert.Equal(OrderStatus.Filled, Assert.Single(orders, o => o.Price?.Value == 99m).Status);
        Assert.Equal(OrderStatus.Filled, Assert.Single(orders, o => o.Price?.Value == 98m).Status);
        Assert.Equal(OrderStatus.Canceled, Assert.Single(orders, o => o.Price?.Value == 96m).Status);
    }

    [Fact]
    public void Loss_guard_preserves_the_breach_until_next_utc_day_across_restarts()
    {
        const string nodes = """
            { "id": "daily", "type": "risk.dailyLoss", "params": { "limit": "3" } },
            """ + Entry;
        const string edges = """{ "from": "daily:ok", "to": "buy:trigger" }, """ + Guard;
        Observation first = Run(nodes, edges, [(100, 100, 100, 100), (100, 100, 96, 96)]);
        Assert.Equal(false, first.Strategy.LastValues["daily:ok"]);
        Observation restart = Run(nodes, edges, [(101, 101, 101, 101)], saved: first.Strategy.Save(), minute: 3);
        Assert.Empty(restart.Cache.Positions());
        Assert.Equal(first.Strategy.LastValues["daily:todayPnl"], restart.Strategy.LastValues["daily:todayPnl"]);
        Assert.Equal(false, restart.Strategy.LastValues["daily:ok"]);
        Observation tomorrow = Run(nodes, edges, [(101, 101, 101, 101)], saved: restart.Strategy.Save(), minute: 1440);
        Assert.Equal(true, tomorrow.Strategy.LastValues["daily:ok"]);
        Assert.Single(tomorrow.Cache.Positions());
    }

    private static Observation Size(string parameters, decimal free)
    {
        CryptoPerpetual contract = new(new InstrumentSpec
        {
            Id = Fixtures.BtcUsdt().Id,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
            Multiplier = new Quantity(10m, 0),
        });
        string nodes = $$"""
            { "id": "level", "type": "level.pinned", "params": { "price": "95" } },
            { "id": "size", "type": "risk.sizing", "params": { "sizing": { {{parameters}} } } },
            {{Entry}}
            """;
        const string edges = """
            { "from": "bars:close", "to": "size:entry" }, { "from": "level:price", "to": "size:stop" },
            { "from": "size:ok", "to": "buy:trigger" }, { "from": "size:quantity", "to": "buy:quantity" },
            """ + Guard;
        return Run(nodes, edges, [(100, 100, 100, 100)], instrument: contract, balance: free);
    }

    [Theory]
    [InlineData("notional", 2000, "", "2")]
    [InlineData("percentOfBalance", 40, "", "4")]
    [InlineData("riskPercent", 1, "", "2")]
    [InlineData("fixed", 20, "", "9.95")]
    [InlineData("fixed", 7, ", \"maxNotional\": 3000", "3")]
    [InlineData("fixed", 8, ", \"maxPercentOfBalance\": 50", "5")]
    public void Contract_size_is_included_in_quote_and_risk_budgets(string mode, int value, string cap, string expected)
    {
        Observation run = Size($"\"mode\": \"{mode}\", \"value\": {value}{cap}", 10_000m);
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Assert.IsType<decimal>(run.Strategy.LastValues["size:quantity"]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(", \"maxPercentOfBalance\": 50")]
    public void Zero_free_funds_cannot_size_a_positive_order(string cap)
    {
        Observation run = Size("\"mode\": \"fixed\", \"value\": 1" + cap, 0m);
        Assert.Equal(false, run.Strategy.LastValues["size:ok"]);
        Assert.False(run.Strategy.LastValues.ContainsKey("size:quantity"));
        Assert.Empty(run.Cache.Orders());
    }
}
