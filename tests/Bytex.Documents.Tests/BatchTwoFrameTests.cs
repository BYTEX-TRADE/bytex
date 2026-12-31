using System.Reflection;
using System.Text;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Annotations;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public partial class DocumentFrameTests
{
    public sealed class BatchTwoFrameTests
    {
        private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;

        private static object? Invoke(DocumentStrategy strategy, string name, params object?[] args) =>
            typeof(DocumentStrategy).GetMethod(name, Internal)!.Invoke(strategy, args);

        private static IDictionary<string, byte[]> Save(DocumentStrategy strategy) =>
            (IDictionary<string, byte[]>)Invoke(strategy, "OnSave")!;

        [Fact]
        public void Issue3491_AProducerMustBeEnabledInTheSourcePhase()
        {
            var d = Pulses() with
            {
                Phases = [new PhaseDef { Id = "entry", Initial = true }, new PhaseDef { Id = "again", Nodes = ["clock"] }],
                Transitions = [new TransitionDef { From = "entry", To = "again", On = "clock:tick" }],
            };
            var validator = new DocumentValidator();
            Assert.Contains(validator.Validate(d).Blocks, x => x.Code == Codes.TransitionInvalid);
            var fixedDocument = d with { Phases = [d.Phases[0] with { Nodes = ["clock"] }, d.Phases[1]] };
            Assert.DoesNotContain(validator.Validate(fixedDocument).Blocks, x => x.Code == Codes.TransitionInvalid);
        }

        [Fact]
        public void Issue3557_MissingRsiCannotTriggerANegatedEntry()
        {
            using NodeHarness h = new();
            var d = Document([Node("rsi", "ind.rsi", new { period = 3 }), Node("cmp", "cond.compare", new { op = "gt", value = 40 }), Node("inverse", "cond.not")],
                [Wire("bars:bars", "rsi:bars"), Wire("rsi:value", "cmp:a"), Wire("cmp:out", "inverse:in"), Wire("inverse:out", "buy:trigger")]);
            var cold = Run(d, [h.Candle(1, 100)]);
            Assert.Empty(cold.Result.Fills);
            Assert.Null(cold.Strategy.LastValues["cmp:out"]);
            Assert.Null(cold.Strategy.LastValues["inverse:out"]);
            Assert.False(Assert.Single(cold.Strategy.LastFrame!.Conditions, c => c.NodeId == "cmp").Output);
            var ready = Run(d, Enumerable.Range(1, 6).Select(i => (IData)h.Candle(i, 100 - i)));
            Assert.Equal(true, ready.Strategy.LastValues["rsi:ready"]);
            Assert.Equal(true, ready.Strategy.LastValues["inverse:out"]);
            Assert.Single(ready.Result.Fills);
        }

        [Theory]
        [InlineData("cross")]
        [InlineData("inBand")]
        [InlineData("engulfing")]
        [InlineData("divergence")]
        [InlineData("any")]
        [InlineData("all")]
        public void AConditionWithNothingToReadYetCannotBeNegatedIntoAnEntry(string condition)
        {
            using NodeHarness h = new();
            var nodes = new List<NodeDef> { Node("rsi", "ind.rsi", new { period = 3 }), Node("inverse", "cond.not") };
            var edges = new List<EdgeDef> { Wire("bars:bars", "rsi:bars"), Wire("cmp:out", "inverse:in"), Wire("inverse:out", "buy:trigger") };
            switch (condition)
            {
                case "cross":
                    nodes.Add(Node("cmp", "cond.cross"));
                    edges.AddRange([Wire("rsi:value", "cmp:value"), Wire("rsi:value", "cmp:reference")]);
                    break;
                case "inBand":
                    nodes.Add(Node("cmp", "cond.inBand"));
                    edges.AddRange([Wire("rsi:value", "cmp:value"), Wire("rsi:value", "cmp:lower"), Wire("rsi:value", "cmp:upper")]);
                    break;
                case "engulfing":
                    nodes.Add(Node("cmp", "cond.pattern.engulfing"));
                    edges.Add(Wire("bars:bars", "cmp:bars"));
                    break;
                case "divergence":
                    nodes.Add(Node("cmp", "cond.pattern.divergence", new { lookback = 3 }));
                    edges.AddRange([Wire("rsi:value", "cmp:price"), Wire("rsi:value", "cmp:oscillator")]);
                    break;
                default:
                    nodes.Add(Node("low", "cond.compare", new { op = "lt", value = 30 }));
                    nodes.Add(Node("cmp", "cond." + condition));
                    edges.AddRange([Wire("rsi:value", "low:a"), Wire("low:out", "cmp:a")]);
                    break;
            }

            var cold = Run(Document([.. nodes], [.. edges]), [h.Candle(1, 100)]);
            Assert.Null(cold.Strategy.LastValues["cmp:out"]);
            Assert.Null(cold.Strategy.LastValues["inverse:out"]);
            Assert.Empty(cold.Result.Fills);
            // The monitor goes on showing a cold condition as not met.
            Assert.False(Assert.Single(cold.Strategy.LastFrame!.Conditions, c => c.NodeId == "cmp").Output);
        }

        [Fact]
        public void Issue3586_AHistoryAboveTheTransportPageSizeMeetsTheLookback()
        {
            using NodeHarness h = new();
            var d = Document([Node("sma", "ind.sma", new { period = 1100 }), Node("cmp", "cond.compare", new { value = 5000 })],
                [Wire("bars:bars", "sma:bars"), Wire("sma:value", "cmp:a"), Wire("cmp:out", "buy:trigger")]);
            var history = Enumerable.Range(1, 1101).Select(i => h.Candle(i, i)).ToArray();
            var engine = Run(d, [h.Candle(1102, 1102)], history).Strategy;
            Assert.True(engine.IsWarmedUp);
            Assert.Equal(true, engine.LastValues["sma:ready"]);
            Assert.Equal(552.5m, engine.LastValues["sma:value"]);
        }

        [Fact]
        public void Issue3952_ReschedulingAnAnnotationReplacesTheOldWindow()
        {
            using NodeHarness h = new();
            using var engine = Engine();
            var d = Document([Node("gate", "risk.noEntryNear", new { before = 1, after = 1 }),
                Node("timer", "flow.timer", new { everyBars = 100 })], [Wire("timer:tick", "buy:trigger")]);
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
            engine.AddStrategy(strategy);
            strategy.Start();
            try
            {
                var old = h.Candle(10, 100);
                var revised = h.Candle(20, 100);
                Annotation item = new(Guid.NewGuid(), old.EventTime, default, null, [AnnotationScope.Global],
                    "news", AnnotationSeverity.Critical, "test", null, null, "fixture");
                Invoke(strategy, "OnData", item);
                Invoke(strategy, "OnData", item with { EventTime = revised.EventTime });
                Invoke(strategy, "ProcessBar", old, false);
                Assert.Equal(true, strategy.LastValues["gate:ok"]);
                Invoke(strategy, "ProcessBar", revised, false);
                Assert.Equal(false, strategy.LastValues["gate:ok"]);
            }
            finally
            {
                strategy.Stop();
            }
        }

        [Fact]
        public void Issue4345_ACompletedSingleRunRemainsCompleteAfterRecovery()
        {
            using NodeHarness h = new();
            var d = Document([Node("up", "cond.compare", new { op = "gt", value = 100 }),
                Node("down", "cond.compare", new { op = "lt", value = 100 }), Node("exit", "act.close")],
                [Wire("bars:close", "up:a"), Wire("bars:close", "down:a"), Wire("up:out", "buy:trigger"), Wire("down:out", "exit:trigger")])
                with { Repeat = Sample.Repeat with { Enabled = false } };
            var original = Run(d, [h.Candle(1, 105m), h.Candle(2, 95m)]);
            Assert.Equal(2, original.Result.Fills.Count);
            var restored = Run(d, [h.Candle(3, 95m), h.Candle(4, 105m)], saved: Save(original.Strategy));
            Assert.Empty(restored.Result.Fills);
        }

        [Fact]
        public void Issue4349_ARegisteredEntryActionCanBeTheOnlyEntry()
        {
            var catalog = new NodeCatalog(NodeCatalog.Default.Types);
            catalog.Register(NodeCatalog.Default.Find("act.order")! with { Type = "test.order" });
            var validator = new DocumentValidator(catalog);
            var s = Pulses();
            var plugin = s with { Nodes = s.Nodes.Select(n => n.Id == "buy" ? n with { Type = "test.order" } : n).ToList() };
            var result = validator.Validate(plugin);
            Assert.True(result.IsValid, string.Join(" / ", result.Blocks.Select(b => b.Message)));
            var none = s with
            {
                Nodes = s.Nodes.Where(n => n.Id != "buy").ToList(),
                Edges = s.Edges.Where(e => e.To != "buy:trigger").ToList(),
            };
            Assert.Contains(validator.Validate(none).Blocks, x => x.Code == Codes.NoEntry);
        }

        [Fact]
        public void Issue4487_AnUnknownSavedPhaseCannotDeactivateThePlan()
        {
            using var engine = Engine();
            var d = Sample with { Phases = [new PhaseDef { Id = "entry", Initial = true }] };
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
            engine.AddStrategy(strategy);
            strategy.Start();
            try
            {
                var data = new Dictionary<string, byte[]> { ["document"] = JsonSerializer.SerializeToUtf8Bytes(new { phase = "gone" }) };
                var error = Assert.Throws<TargetInvocationException>(() => Invoke(strategy, "OnLoad", data));
                Assert.Contains("gone", Assert.IsType<InvalidDataException>(error.InnerException).Message);
                Assert.Equal("entry", strategy.CurrentPhase);
            }
            finally
            {
                strategy.Stop();
            }
        }

        [Theory]
        [InlineData("""{"side":"sell","side":"buy","sizing":{"mode":"fixed","value":1}}""")]
        [InlineData("""{"side":"buy","sizing":{"mode":"fixed","value":1,"value":2}}""")]
        public void Issue4617_DuplicateActionParametersAreBlockingErrors(string json)
        {
            var sample = Pulses();
            var d = sample with { Nodes = sample.Nodes.Select(n => n.Id == "buy" ? n with { Params = JsonSerializer.Deserialize<JsonElement>(json) } : n).ToList() };
            Assert.Contains(new DocumentValidator().Validate(d).Blocks, x => x.Code == Codes.ParamInvalid && x.Message.Contains("duplicate", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("instrument", Codes.InstrumentMissing)]
        [InlineData("series", Codes.CandleSeriesMissing)]
        [InlineData("ref", Codes.CandleSeriesInvalid)]
        public void Issue4810_CompileDiagnosesMissingSources(string cause, string code)
        {
            using NodeHarness h = new();
            var d = cause switch
            {
                "instrument" => Sample with { Instruments = [] },
                "series" => Sample with { CandleSeriesDefinitions = [] },
                _ => Sample with { Nodes = [Node("bars", "data.bars", new { candleSeries = "unknown" }), .. Sample.Nodes.Skip(1)] },
            };
            var failure = Assert.Throws<InvalidOperationException>(() => EvaluationPlan.Compile(d, NodeCatalog.Default, null, h));
            Assert.Contains(code, failure.Message);
        }

        [Theory]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("null")]
        public void Issue4820_InvalidStateHasARecoveryDiagnosticBeforeStartup(string data)
        {
            using var engine = Engine();
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = Sample });
            engine.AddStrategy(strategy);
            var state = new Dictionary<string, byte[]> { ["document"] = Encoding.UTF8.GetBytes(data) };
            var error = Assert.Throws<TargetInvocationException>(() => Invoke(strategy, "OnLoad", state));
            Assert.Contains("checkpoint", Assert.IsType<InvalidDataException>(error.InnerException).Message);
            state["document"] = JsonSerializer.SerializeToUtf8Bytes(new { index = 27 });
            Invoke(strategy, "OnLoad", state);
            strategy.Start();
            Assert.Equal(27, strategy.BarIndex);
            strategy.Stop();
        }

        [Fact]
        public void Issue5349_AStaleFlatConditionCannotUndoAnEntryTransition()
        {
            using NodeHarness h = new();
            var d = Document([Node("pos", "data.position"), Node("flat", "cond.not"), Node("start", "cond.compare", new { value = 50 })],
                [Wire("pos:open", "flat:in"), Wire("bars:close", "start:a"), Wire("start:out", "buy:trigger")])
                with
                {
                    Phases = [new PhaseDef { Id = "entry", Initial = true, Nodes = ["buy"] }, new PhaseDef { Id = "manage" }],
                    Transitions = [new TransitionDef { From = "entry", To = "manage", On = "start:out" },
                        new TransitionDef { From = "manage", To = "entry", On = "flat:out" }],
                };
            var run = Run(d, [h.Candle(1, 80)]);
            Assert.Single(run.Result.Fills);
            Assert.Equal("manage", run.Strategy.CurrentPhase);
        }

        private static StrategyDocument WithSlowBars(int step = 5)
        {
            var d = Rolling();
            return d with
            {
                CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0], Sample.CandleSeriesDefinitions[0] with { Ref = "slow", Step = step }],
                Nodes = d.Nodes.Select(n => n.Id == "bars" ? Node("bars", "data.bars", new { candleSeries = "slow" }) : n).ToList(),
            };
        }

        [Fact]
        public void Issue5376_ReplayingTheCheckpointedSlowCloseDoesNotAdvanceHoldFor()
        {
            using NodeHarness h = new();
            var d = WithSlowBars();
            var slow = DocumentValidator.ToCandleSeries(d.CandleSeriesDefinitions[1], h.Market.Id);
            Bar Slow(int m) => h.Candle(m, 100 + m) with { CandleSeries = slow };
            var first = Run(d, [Slow(5), h.Candle(5, 120), Slow(10), h.Candle(10, 125)]);
            Assert.Equal(2m, first.Strategy.LastValues["hold:count"]);
            var saved = Save(first.Strategy);
            var held = Run(d, [h.Candle(11, 120), h.Candle(12, 125)], [Slow(10)], saved);
            Assert.Equal(2m, held.Strategy.LastValues["hold:count"]);
            Assert.Equal(false, held.Strategy.LastValues["hold:out"]);
            var advanced = Run(d, [h.Candle(11, 120), Slow(15), h.Candle(15, 125)], [Slow(10)], saved);
            Assert.Equal(3m, advanced.Strategy.LastValues["hold:count"]);
            Assert.Equal(true, advanced.Strategy.LastValues["hold:out"]);
        }

        [Theory]
        [InlineData(SamplingMethod.Week, 3, 10, 3, 3)]
        [InlineData(SamplingMethod.Month, 3, 1, 2, 1)]
        [InlineData(SamplingMethod.Month, 4, 1, 3, 1)]
        public void Issue5615_HistoryStopsAtTheActualUtcCalendarBoundary(SamplingMethod method, int month, int day, int priorMonth, int priorDay)
        {
            using NodeHarness h = new();
            var ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, month, day, 0, 0, 0, TimeSpan.Zero));
            var prior = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, priorMonth, priorDay, 0, 0, 0, TimeSpan.Zero));
            var series = new CandleSeries(h.Market.Id, new SamplingRule(1, method, PriceType.Last));
            var bar = h.Candle(1, 100) with { CandleSeries = series, EventTime = ts, CreatedTime = ts };
            var plan = typeof(DocumentStrategy).Assembly.GetType("Bytex.Documents.Runtime.WarmupPlan")!;
            var end = (UnixNanos)plan.GetMethod("RequestEnd")!.Invoke(null, [series, ts, bar])!;
            Assert.Equal(prior.AddNanos(-1_000_000L), end);
            var midway = prior.AddNanos(UnixNanos.NanosPerDay);
            var beforeLive = (UnixNanos)plan.GetMethod("RequestEnd")!.Invoke(null, [series, midway, bar])!;
            Assert.Equal(prior.AddNanos(-1_000_000L), beforeLive);
        }

        [Fact]
        public void Issue5904_WarmedSlowerSeriesMatchesContinuousFrameSampling()
        {
            using NodeHarness h = new();
            var d = WithSlowBars(30);
            var slow = DocumentValidator.ToCandleSeries(d.CandleSeriesDefinitions[1], h.Market.Id);
            List<Bar> all = [];
            for (int minute = 1; minute <= 120; minute++)
            {
                if (minute % 30 == 0) { all.Add(h.Candle(minute, 80 + minute) with { CandleSeries = slow }); }
                all.Add(h.Candle(minute, 115));
            }
            var live = h.Candle(121, 115);
            var warmed = Run(d, [live], all).Strategy;
            var continuous = Run(d, all.Append(live).Cast<IData>()).Strategy;
            Assert.Equal(true, warmed.LastValues["slope:ready"]);
            foreach (string output in new[] { "hold:count", "z:value", "slope:value" })
            {
                Assert.Equal(continuous.LastValues[output], warmed.LastValues[output]);
            }
        }

        [Fact]
        public void Issue5970_BufferedSecondaryPreservesTheSimultaneousPrimaryClose()
        {
            using NodeHarness h = new();
            var d = WithSlowBars();
            using var engine = Engine();
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
            engine.AddStrategy(strategy);
            strategy.Start();
            try
            {
                var history = (List<Bar>)typeof(DocumentStrategy).GetField("_warmupBars", Internal)!.GetValue(strategy)!;
                var held = (List<Bar>)typeof(DocumentStrategy).GetField("_heldBack", Internal)!.GetValue(strategy)!;
                held.Add(h.Candle(0, 120) with { CandleSeries = DocumentValidator.ToCandleSeries(d.CandleSeriesDefinitions[1], h.Market.Id) });
                held.Add(h.Candle(0, 101));
                history.Add(h.Candle(0, 101));
                Invoke(strategy, "FinishWarmup");
                var primary = Assert.Single(strategy.Warmup, w => w.CandleSeries == h.Candle(0, 101).CandleSeries);
                Assert.Equal(0, primary.FromHistory);
                Assert.Equal(1, primary.Received);
                Assert.Equal(1m, strategy.LastValues["hold:count"]);
            }
            finally
            {
                strategy.Stop();
            }
        }

        [Theory]
        [InlineData(2, 1)]
        [InlineData(4, 0)]
        public void Issue6022_InactiveBarsStillCountTowardsTheLossCooldown(int inactiveBars, int remaining)
        {
            using var engine = Engine();
            using NodeHarness h = new();
            var d = Document([Node("cool", "risk.cooldown", new { bars = 3 }), Node("timer", "flow.timer", new { everyBars = 100 })],
                [Wire("timer:tick", "buy:trigger")]) with
            {
                Phases = [new PhaseDef { Id = "disabled", Initial = true }, new PhaseDef { Id = "enabled", Nodes = ["cool", "buy"] }],
            };
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
            engine.AddStrategy(strategy);
            strategy.Start();
            try
            {
                Invoke(strategy, "OnPositionEvent", h.CloseEvent());
                for (int m = 1; m <= inactiveBars; m++) { Invoke(strategy, "ProcessBar", h.Candle(m, 100), false); }
                Invoke(strategy, "EnterPhase", "enabled", false);
                Invoke(strategy, "ProcessBar", h.Candle(inactiveBars + 1, 100), false);
                Assert.Equal((decimal)remaining, strategy.LastValues["cool:barsLeft"]);
                Assert.Equal(remaining == 0, strategy.LastValues["cool:ok"]);
            }
            finally
            {
                strategy.Stop();
            }
        }
    }
}
