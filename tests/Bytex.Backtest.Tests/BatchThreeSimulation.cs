using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class BatchThreeSimulation
{
    private sealed class Statistic(string name) : IPerformanceStatistic
    {
        public string Name => name;
        public int Calls { get; private set; }

        public decimal? Compute(StatisticInput input)
        {
            Calls++;
            return input.StartingBalance;
        }
    }

    private sealed class Module(string name) : ISimulationModule
    {
        public string Name => name;
        public void OnTime(UnixNanos now, ISimulatedVenueState venue) { }
    }

    [Fact]
    public void Issue4483_RolloverNeverTreatsDecimalCommasAsGrouping()
    {
        var factory = new BuiltinSimulationModuleFactory();
        ISimulationModule Create(string buy, string sell) => factory.Create(SimulationCapabilities.RolloverInterest,
            new Dictionary<string, string>
            {
                ["longDailyRate"] = buy, ["shortDailyRate"] = sell, ["rolloverTimeOfDay"] = "01:00:00",
            });
        Assert.Throws<FormatException>(() => Create("0,015", "0.02"));
        Assert.Throws<FormatException>(() => Create("0.015", "0,02"));
        Assert.IsType<RolloverInterestModule>(Create("0.015", "0.02"));
    }

    [Fact]
    public void Issue4601_OnlyMarginActivityProducesALeverageRow()
    {
        static BacktestResult Trade(AccountType account)
        {
            // Both account types support spot. Derivatives already require a margin venue.
            using var sim = SimHarness.For(TestInstruments.Spot(), new SimOptions
            {
                AccountType = account, DefaultLeverage = 3m, StartingBalances = [Money.Parse("10000 USDT")],
            });
            sim.Quote(100, 100, 101).At(150, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
                .Quote(200, 101, 102).Run();
            var result = sim.Engine.GetResult();
            Assert.Single(result.Orders);
            Assert.Single(result.Fills);
            return result;
        }

        Assert.Empty(Trade(AccountType.Cash).Leverages);
        Assert.Equal(3m, Assert.Single(Trade(AccountType.Margin).Leverages).Requested);
    }

    [Fact]
    public void Issue4772_ReversedDirectRunLeavesNoStartOrIteration()
    {
        using var sim = SimHarness.Spot().Quote(200, 30, 31);
        var engine = sim.Engine;
        Assert.Throws<ArgumentException>(() => engine.Run(Scripted.Ms(300), Scripted.Ms(100)));
        Assert.Null(engine.RunStarted);
        Assert.Null(engine.BacktestStart);
        Assert.Null(engine.BacktestEnd);
        Assert.Equal(0, engine.Iteration);
        engine.Run(Scripted.Ms(100), Scripted.Ms(300));
        Assert.Equal(1, engine.Iteration);
    }

    [Fact]
    public void Issue4776_MalformedStatisticsStopBeforeFirstComputation()
    {
        var valid = new Statistic("initial");
        foreach (var bad in new Statistic?[] { new(null!), new("  "), null })
        {
            using var broken = SimHarness.Perp(new SimOptions { Statistics = [valid, bad!] }).Quote(100, 90, 91).Run();
            Assert.Throws<InvalidOperationException>(() => broken.Engine.GetResult());
            Assert.Equal(0, valid.Calls);
        }

        using var sim = SimHarness.Perp(new SimOptions { Statistics = [valid] }).Quote(100, 90, 91).Run();
        var figures = Assert.Single(sim.Engine.GetResult().Currencies);
        Assert.Equal(figures.StartingBalance, figures.Custom["initial"]);
        Assert.Equal(1, valid.Calls);
    }

    [Fact]
    public void Issue4791_OneUnderwaterSampleHasAVisibleLabeledPoint()
    {
        using var sim = SimHarness.Perp(new SimOptions { StartingBalances = [Money.Parse("1000 USDT")] })
            .Quote(100, 50, 51).Run();
        var result = sim.Engine.GetResult();
        var curves = Assert.IsAssignableFrom<IDictionary<Currency, IReadOnlyList<EquityPoint>>>(result.EquityCurves);
        curves[Currencies.USDT] = [new EquityPoint(Scripted.Ms(100), 950m)];
        var html = TearsheetWriter.ToHtml(result);
        var underwater = html.Split("class=\"chart underwater\"", StringSplitOptions.None)[1].Split("</svg>", StringSplitOptions.None)[0];
        Assert.Contains("<circle", underwater, StringComparison.Ordinal);
        Assert.Contains("-5%", underwater, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5018_VenueChecksWalkModulesAndLeverageOwnershipAtRegistration()
    {
        var venue = new SimulatedVenueConfig { Venue = TestInstruments.Sim };
        using var engine = new BacktestEngine();
        foreach (var bad in new[]
        {
            venue with { MaxBarWalkSteps = 0 }, venue with { MaxBarWalkSteps = -1 },
            venue with { Modules = [null!] },
            venue with { Leverages = new Dictionary<MarketKey, decimal> { [TestInstruments.Perp(TestInstruments.Alt).Id] = 2m } },
        })
        {
            Assert.ThrowsAny<ArgumentException>(() => engine.AddVenue(bad));
            Assert.Empty(engine.Exchanges);
        }

        engine.AddVenue(venue with { MaxBarWalkSteps = 2, Modules = [new Module("instrumentation")],
            Leverages = new Dictionary<MarketKey, decimal> { [TestInstruments.Perp().Id] = 2m } });
        Assert.Single(engine.Exchanges);
    }

    [Fact]
    public void Issue5059_DisposedEngineCannotBeRepopulatedOrEnded()
    {
        var engine = new BacktestEngine();
        var market = TestInstruments.Spot();
        var quote = Scripted.Quote(market, 10, 89, 90);
        engine.AddData([quote]);
        engine.Dispose();
        Assert.Throws<ObjectDisposedException>(() => engine.AddData([quote]));
        Assert.Throws<ObjectDisposedException>(() => engine.AddVenue(new SimulatedVenueConfig { Venue = market.Venue }));
        Assert.Throws<ObjectDisposedException>(() => engine.AddInstrument(market));
        Assert.Throws<ObjectDisposedException>(engine.ClearData);
        Assert.Throws<ObjectDisposedException>(engine.ClearStrategies);
        Assert.Throws<ObjectDisposedException>(engine.End);
        Assert.Single(engine.Data);
        Assert.Empty(engine.Exchanges);
        Assert.Null(engine.RunFinished);
    }

    [Fact]
    public void Issue5160_HistoricalOrdersRejectCrossedQuotesAndNullElements()
    {
        var spot = TestInstruments.Spot();
        using var input = new HistoricalInputs(new Dictionary<MarketKey, Instrument> { [spot.Id] = spot });
        var normal = input.Normalize(Scripted.Quote(spot, 10, 91, 92));
        var crossed = input.Normalize(Scripted.Quote(spot, 11, 94, 92));
        Assert.Throws<InvalidDataException>(() => input.Order([normal, crossed]));
        Assert.Throws<InvalidDataException>(() => input.Order([normal, null!]));
        Assert.Equal(normal, Assert.Single(input.Order([normal])));
    }

    [Fact]
    public void Issue5179_CapabilitiesRequireANameAndListEachDeclarationOnce()
    {
        var venue = new SimulatedVenueConfig { Venue = TestInstruments.Sim };
        Assert.Throws<ArgumentException>(() => SimulationCapabilities.Of(venue with { Modules = [null!] }));
        Assert.Throws<ArgumentException>(() => SimulationCapabilities.Of(venue with { Modules = [new Module(" ")] }));
        var capabilities = SimulationCapabilities.Of(venue with
        {
            Modules = [new Module("metrics"), new Module("metrics"), new Module(SimulationCapabilities.PartialFills)],
        });
        Assert.Single(capabilities, name => name == "metrics");
        Assert.Single(capabilities, name => name == SimulationCapabilities.PartialFills);
    }

    [Fact]
    public void Issue5183_WhitespaceDoesNotHideTheExitOrMarketFallback()
    {
        static string? Reason(params string[] tags)
        {
            using var sim = SimHarness.Perp();
            sim.Quote(100, 89, 90).At(110, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
                .At(120, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1), reduceOnly: true, tags: tags)))
                .Quote(150, 100, 101).Run();
            return Assert.Single(sim.Engine.GetResult().Positions).ExitReason;
        }
        Assert.Equal("signal", Reason("exit:  ", "exit: Signal ", "exit:other"));
        Assert.Equal("market", Reason("exit:  "));
    }

    [Fact]
    public void Issue5719_SessionConstructorAndFactoryAgreeOnFullDayAndBounds()
    {
        var day = TimeSpan.FromDays(1);
        var midnight = new UnixNanos(UnixNanos.NanosPerDay);
        foreach (var bad in new[] { -TimeSpan.FromTicks(1), day + TimeSpan.FromTicks(1) })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new TradingSession(bad));
            Assert.Throws<ArgumentOutOfRangeException>(() => TradingSession.EndingAt(bad));
        }

        var direct = new TradingSession(day);
        Assert.Equal(TradingSession.Continuous, direct);
        Assert.Equal(TradingSession.EndingAt(day).SessionOf(midnight), direct.SessionOf(midnight));
        Assert.Equal(TradingSession.Continuous, direct with { End = day });
    }

    [Fact]
    public void Issue5722_DirectFeeModelsRejectCreditsForTakersAndFlatCharges()
    {
        var negative = Money.Parse("-1 USDT");
        Assert.Throws<ArgumentOutOfRangeException>(() => new RateFeeModel(0m, -0.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PercentFeeModel(-0.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedQuoteFeeModel(-1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedFeeModel(negative));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PerContractFeeModel(negative));
        Assert.Equal(-0.001m, new RateFeeModel(-0.001m, 0.002m).MakerRate);
        using var sim = SimHarness.Perp(new SimOptions { FeeModel = new FixedFeeModel(Money.Parse("1 USDT")) });
        sim.Quote(100, 60, 61).At(110, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .Quote(120, 61, 62).Run();
        Assert.Equal(Money.Parse("1 USDT"), Assert.Single(sim.Engine.GetResult().Fills).Commission);
    }
}
