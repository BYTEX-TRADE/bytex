using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using StressReplay;

namespace CascadeGuard.Tests;

public sealed class StressReplayTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private const string Plain = """
        {
          "schemaVersion": "2.0", "id": "plain", "name": "Plain",
          "metadata": { "runMode": "constant" },
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "onlyWhenFlat": true } }
          ],
          "edges": [ { "from": "bars:close", "to": "always:a" }, { "from": "always:out", "to": "buy:trigger" } ],
          "repeat": { "enabled": true }
        }
        """;

    private static EquityPoint Point(double hour, decimal equity) => new(UnixNanos.FromDateTimeOffset(Start.AddHours(hour)), equity);

    [Fact]
    public void Adding_the_guard_gates_every_buy_and_closes_on_a_trip()
    {
        StrategyDocument guarded = GuardWiring.Read(GuardWiring.Add(Plain));

        Assert.True(new DocumentValidator(Scenario.Catalog()).Validate(guarded).IsValid);
        EdgeDef trigger = Assert.Single(guarded.Edges, e => e.To == "buy:trigger");
        Assert.StartsWith("cascadeGuardGate_buy", trigger.From, StringComparison.Ordinal);
        Assert.Contains(guarded.Edges, e => e.From == "cascadeGuard:safe" && e.To == "cascadeGuardGate_buy:enable");
        Assert.Contains(guarded.Edges, e => e.From == "cascadeGuard:tripped" && e.To == "cascadeGuardClose:trigger");
    }

    [Fact]
    public void A_document_that_opens_shorts_is_refused()
    {
        string shorts = Plain.Replace("\"side\": \"buy\"", "\"side\": \"sell\"", StringComparison.Ordinal);

        Assert.Throws<NotSupportedException>(() => GuardWiring.Add(shorts));
    }

    [Fact]
    public void Switching_off_only_touches_the_trip_count()
    {
        string guarded = CascadeGuardPlugin.ExampleDocumentJson();
        StrategyDocument off = GuardWiring.Read(GuardWiring.SwitchOff(guarded));

        Assert.True(GuardWiring.HasGuard(guarded));
        Assert.False(GuardWiring.HasGuard(Plain));
        Assert.Equal(GuardWiring.Read(guarded).Edges, off.Edges);
        Assert.Equal("4", off.Nodes.Single(n => n.Id == "guard").Params!.Value.GetProperty("minSignals").ToString());
    }

    [Fact]
    public void Drawdown_and_time_underwater_are_measured_inside_the_slice()
    {
        EquityPoint[] curve = [Point(0, 200m), Point(1, 100m), Point(2, 110m), Point(3, 99m), Point(5, 104.5m), Point(6, 121m), Point(9, 50m)];

        SliceMetrics slice = Metrics.Slice(curve, Start.AddHours(1), Start.AddHours(6));

        Assert.Equal(21m, slice.ReturnPercent);
        Assert.Equal(10m, slice.MaxDrawdownPercent);
        Assert.Equal(60m, slice.UnderwaterPercent);
        Assert.Equal(3m, slice.LongestUnderwaterHours);
    }

    [Fact]
    public void Crash_windows_are_the_worst_days_and_never_overlap()
    {
        decimal[] closes = [100m, 101m, 100m, 90m, 82m, 83m, 84m, 85m, 86m, 87m, 88m, 81m, 82m, 83m, 84m, 85m, 86m];
        MarketKey key = new(new Symbol("BTCUSDT"), new Venue("SIM"));
        CandleSeries series = new(key, new SamplingRule(1, SamplingMethod.Day, PriceType.Last));
        Bar[] bars = [.. closes.Select((c, i) =>
        {
            UnixNanos at = UnixNanos.FromDateTimeOffset(Start.AddDays(i + 1));
            Price price = new(c, 2);
            return new Bar(series, price, price, price, price, new Quantity(1m, 0), at, at);
        })];

        IReadOnlyList<CrashWindow> windows = Metrics.CrashWindows(bars, 2, Start);

        Assert.Equal(["2026-01-04", "2026-01-12"], windows.Select(w => w.Day));
        Assert.Equal(-10m, windows[0].DayReturnPercent);
        Assert.Equal(Start.AddDays(2), windows[0].Start);
        Assert.Equal(Start.AddDays(7), windows[0].End);
    }
}
