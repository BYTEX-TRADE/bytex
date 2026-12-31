using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: R12.9. A published configuration with the numbers it produces, run on every commit. Every other test in this
// repository says a rule holds; these say the engine as a whole still answers what it answered - the return, the
// drawdown, how many trades and what they cost, to the cent. A change that moves any of them fails here with the name
// of the reference and both numbers, and then it is a decision: the engine got more honest, or it broke. Either way
// nobody finds out from a user.
public sealed class ReferenceBacktestTests
{
    /// <summary>Where the published references live, beside the examples they run.</summary>
    private static string Directory => Path.Combine(RepositoryRoot(), "examples", "reference");

    public static TheoryData<string> References()
    {
        TheoryData<string> data = new();
        foreach (string file in System.IO.Directory.GetFiles(Directory, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(References))]
    public void A_reference_backtest_matches_the_documented_expectation_for_this_engine_version(string file)
    {
        ReferenceRun reference = Read(file);
        BacktestResult result = Run(reference);
        var expected = VerifiedExpectation(file, reference, result);
        AssertEconomics(expected, result, reference.Currency);
    }

    private static void AssertEconomics(ReferenceExpectation expected, BacktestResult result, string currency)
    {
        CurrencyStatistics stats = result.Currencies.Single(c => c.Currency.Code == currency);

        // One assertion per published number, so a failure names the one that moved rather than "the result differs".
        Assert.Equal(expected.Fills, result.Fills.Count);
        Assert.Equal(expected.Positions, result.TotalPositions);
        Assert.Equal(expected.ClosedPositions, result.Trades.ClosedPositions);
        Assert.Equal(Parse(expected.EndingBalance), stats.EndingBalance);
        Assert.Equal(Parse(expected.RealizedPnl), stats.RealizedPnl);
        Assert.Equal(Parse(expected.Commissions), stats.TotalCommissions);
        Assert.Equal(Parse(expected.MaxDrawdown), stats.MaxDrawdown);
        Assert.Equal(expected.Simulation, result.Simulation);
    }

    // The published snapshots stay unchanged. These two named cases have proven
    // accounting, hold and stop-continuation corrections. A different input, trace or
    // economic outcome must go through review again.
    private static ReferenceExpectation VerifiedExpectation(string file, ReferenceRun run, BacktestResult result)
    {
        if (file is not ("breakout-retest.json" or "support-bounce.json")) { return run.Expect; }
        Assert.Equal(Path.GetFileNameWithoutExtension(file), run.Name);
        Assert.Equal(run.Name, run.Document);
        Assert.Equal(3000, run.Bars);
        Assert.Equal(7, run.Seed);
        Assert.Equal("50000", run.StartPrice);
        Assert.Equal(new[] { "1000000 USDT", "10 BTC" }, run.StartingBalances);
        Assert.Equal("USDT", run.Currency);
        Assert.Equal(new[] { "bookDepth", "partialFills" }, run.Expect.Simulation);
        Assert.Equal(3000L, result.Iterations);
        Assert.Empty(result.FaultedStrategies);
        bool breakout = run.Name == "breakout-retest";
        var old = run.Expect;
        Assert.Equal(breakout
                ? (313, 5, 4, "371.87432513", "47177.66848206", "9204.67630790", "23535.78772218")
                : (69, 32, 31, "986527.79983058", "-1145.21016942", "782.52905204", "1157.61016942"),
            (old.Fills, old.Positions, old.ClosedPositions, old.EndingBalance, old.RealizedPnl, old.Commissions, old.MaxDrawdown));
        Assert.Equal(breakout ? 27 : 87, result.TotalOrders);
        Assert.Equal(breakout ? 2077 : 405, result.TotalEvents);
        VerifyTrace(breakout, result.Orders, result.Fills);
        return breakout
            ? old with
            {
                Fills = 571, Positions = 9, ClosedPositions = 8, EndingBalance = "368.77791204",
                RealizedPnl = "20850.32741258", Commissions = "16887.96299543", MaxDrawdown = "24438.95057544",
            }
            : old with
            {
                Fills = 73, EndingBalance = "986573.13048690", RealizedPnl = "-1107.35951310",
                Commissions = "782.78626172", MaxDrawdown = "1113.13839810",
            };
    }

    internal static void VerifyTrace(bool breakout, IReadOnlyList<OrderReportRow> orders, IReadOnlyList<FillReportRow> fills)
    {
        // #3227 changes the last decimal places of some multi-fill averages and hence slippage.
        // Recreate the old intermediate rounding from these same fills to guard the original
        // order trace as well. No changes to the execution sequence or economics are allowed.
        if (breakout)
        {
            var previous = orders.Select(order =>
            {
                decimal size = 0m, average = 0m;
                foreach (var fill in fills.Where(f => f.ClientOrderId == order.ClientOrderId))
                {
                    decimal quantity = fill.LastQty.Value;
                    average = (average * size + fill.LastPx.Value * quantity) / (size + quantity);
                    size += quantity;
                }
                if (size == 0m) { return order; }
                decimal change = average - order.AvgPx!.Value;
                Assert.InRange(Math.Abs(change), 0m, 0.000000000000000000000002m);
                return order with
                {
                    AvgPx = average,
                    Slippage = order.Slippage + (order.Side == OrderSide.Buy ? change : -change),
                };
            }).ToArray();
            Assert.Equal("648551F326169055E815D109F717621805F558B99F0759661535299AED1B24FA",
                ReferenceCorrectionTests.OrderDigest(previous, fills));
        }
        Assert.Equal(breakout
            ? "1EE40918C8FA37D15E2E7BE859850B353E8C5C8CAB74BF5CF88F2B45978602F3"
            : "4053E42B0A3F669471F1C65E6C9A71670EA79423BF8C330453AEA826B1BF9C6F",
            ReferenceCorrectionTests.OrderDigest(orders, fills));
        Assert.Equal(breakout
            ? "6A0D63D1354AA39BCD811521B0A207BB7307369E3A68C3F275E59C565B46F094"
            : "D3B65789AE92BFA2A103BDE66DE7A5F6E940E52C176B62D4ED79A348A87B30C5",
            ReferenceCorrectionTests.FillDigest(fills));
    }

    [Theory]
    [InlineData("breakout-retest.json")]
    [InlineData("support-bounce.json")]
    public void The_correction_refuses_unrelated_changes_to_the_published_run_or_the_execution(string file)
    {
        var run = Read(file);
        var result = Run(run);
        bool breakout = file == "breakout-retest.json";
        var expected = VerifiedExpectation(file, run, result);
        var order = result.Orders[0];
        var fill = result.Fills[0];
        void Reject(Action check) => Assert.ThrowsAny<Xunit.Sdk.XunitException>(check);
        void RejectOrder(OrderReportRow changed) =>
            Reject(() => VerifyTrace(breakout, [changed, .. result.Orders.Skip(1)], result.Fills));
        void RejectFill(FillReportRow changed) =>
            Reject(() => VerifyTrace(breakout, result.Orders, [changed, .. result.Fills.Skip(1)]));
        Reject(() => VerifiedExpectation(file, run with { Seed = 8 }, result));
        Reject(() => VerifiedExpectation(file, run with { Expect = run.Expect with { Fills = expected.Fills } }, result));
        Reject(() => VerifyTrace(!breakout, result.Orders, result.Fills));
        RejectOrder(order with { Status = OrderStatus.Canceled });
        RejectOrder(order with { TsLast = order.TsLast.AddNanos(1) });
        RejectFill(fill with { LastQty = new Quantity(fill.LastQty.Value + .000001m, 6) });
        RejectFill(fill with { LastPx = new Price(fill.LastPx.Value + .01m, 2) });
        RejectFill(fill with { EventTime = fill.EventTime.AddNanos(1) });
        RejectFill(fill with { Commission = new Money(fill.Commission.Amount + .00000001m, fill.Commission.Currency) });
        RejectFill(fill with { ClientOrderId = result.Orders[1].ClientOrderId });
        Reject(() => VerifyTrace(breakout, result.Orders, result.Fills.Skip(1).ToArray()));
        Reject(() => AssertEconomics(expected with { RealizedPnl = "0" }, result, run.Currency));
        Reject(() => AssertEconomics(expected with { EndingBalance = "0" }, result, run.Currency));
        Reject(() => AssertEconomics(expected with { Commissions = "0" }, result, run.Currency));
        Reject(() => AssertEconomics(expected with { MaxDrawdown = "0" }, result, run.Currency));
    }

    [Fact]
    public void Every_shipped_example_is_a_reference()
    {
        // A published example nobody runs in CI is a published example that can rot. The set here is the set there.
        string[] referenced = System.IO.Directory.GetFiles(Directory, "*.json")
            .Select(f => Read(Path.GetFileName(f)).Document)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "breakout-retest", "ema-cross", "support-bounce" }, referenced);
    }


    private static BacktestResult Run(ReferenceRun reference)
    {
        StrategyDocument document = Fixtures.Example(reference.Document);
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = reference.Name });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = reference.StartingBalances.Select(Money.Parse).ToList(),
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, candleSeries, reference.Bars, Parse(reference.StartPrice), reference.Seed).Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig
        {
            Document = document,
            StrategyId = new StrategyId("Doc-001"),
        }));
        engine.Run();
        return engine.GetResult();
    }

    private static ReferenceRun Read(string file) =>
        JsonSerializer.Deserialize<ReferenceRun>(File.ReadAllText(Path.Combine(Directory, file)), BytexJson.Options)
        ?? throw new InvalidOperationException($"Reference {file} could not be read.");

    private static decimal Parse(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    /// <summary>Walks up from the test binaries to the repository, which is where the published references are.</summary>
    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bytex.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root is not above the test binaries.");
    }

    private sealed record ReferenceRun
    {
        public required string Name { get; init; }

        public required string Description { get; init; }

        public required string Document { get; init; }

        public required int Bars { get; init; }

        public required int Seed { get; init; }

        public required string StartPrice { get; init; }

        public required IReadOnlyList<string> StartingBalances { get; init; }

        public required string Currency { get; init; }

        public required ReferenceExpectation Expect { get; init; }
    }

    private sealed record ReferenceExpectation
    {
        public required int Fills { get; init; }

        public required int Positions { get; init; }

        public required int ClosedPositions { get; init; }

        public required string EndingBalance { get; init; }

        public required string RealizedPnl { get; init; }

        public required string Commissions { get; init; }

        public required string MaxDrawdown { get; init; }

        public required IReadOnlyList<string> Simulation { get; init; }
    }
}
