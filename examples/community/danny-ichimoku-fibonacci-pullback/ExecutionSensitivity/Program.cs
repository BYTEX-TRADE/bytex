using Bytex.Backtest;
using Bytex.Community.IFP;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Data;

const int seed = 20260317;
const string strategyPath = "examples/community/danny-ichimoku-fibonacci-pullback";
const string catalogPath = strategyPath + "/synthetic-catalog";
Venue venue = new("SIM");
MarketKey market = new(new Symbol("BTCUSDT-PERP"), venue);
CandleSeries h1 = new(market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
MarketArchive archive = new(catalogPath);
Instrument instrument = archive.Instrument(market) ?? throw new InvalidOperationException($"Missing instrument {market} in {catalogPath}.");
IReadOnlyList<Bar> bars = await archive.BarsAsync(h1);
if (bars.Count != 166)
{
    throw new InvalidOperationException($"Expected 166 fixture bars, found {bars.Count}.");
}

var scenarios = new[]
{
    new Scenario("baseline", MarketSlip: false, HighFees: false, AdverseStop: false),
    new Scenario("market-entry-slippage", MarketSlip: true, HighFees: false, AdverseStop: false),
    new Scenario("higher-taker-fees", MarketSlip: false, HighFees: true, AdverseStop: false),
    new Scenario("adverse-stop", MarketSlip: false, HighFees: false, AdverseStop: true),
    new Scenario("combined-conservative", MarketSlip: true, HighFees: true, AdverseStop: true),
};

foreach (Scenario scenario in scenarios)
{
    string runId = "ifp-sensitivity-" + scenario.Name;
    using BacktestEngine engine = new(new BacktestEngineConfig
    {
        RunId = runId,
        TradingRuntime = new TradingRuntimeConfig
        {
            ModuleHostId = new ModuleHostId("BACKTESTER-IFP-SENSITIVITY"),
            Environment = TradingEnvironment.Backtest,
            LoadState = false,
            SaveState = false,
        },
    });
    engine.AddInstrument(instrument);
    engine.AddVenue(new SimulatedVenueConfig
    {
        Venue = venue,
        OmsType = OmsType.Netting,
        AccountType = AccountType.Margin,
        StartingBalances = [new Money(100_000m, Currencies.USDT)],
        DefaultLeverage = 5m,
        BarExecution = BarExecutionMode.OhlcPath,
        FillModel = new FillModel(
            probFillOnLimit: 1m,
            probFillOnStop: scenario.AdverseStop ? 0m : 1m,
            probSlippage: scenario.MarketSlip ? 1m : 0m,
            seed: seed),
        FeeModel = scenario.HighFees ? new RateFeeModel(makerRate: 0.0002m, takerRate: 0.001m) : new MakerTakerFeeModel(),
        LatencyModel = LatencyModel.Zero,
        RejectStopOrdersAtMarket = true,
        SupportContingentOrders = true,
        Liquidate = true,
        FillSizing = FillSizing.WholeFills,
        BarVolumeShare = 0.1m,
    });
    engine.AddData(bars.Cast<Bytex.Core.Model.Data.IData>());
    engine.AddStrategy(new IfpStrategy(new IfpStrategyConfig
    {
        MarketKey = market,
        CandleSeries = h1,
        StrategyId = new StrategyId("Ifp-Sensitivity-" + scenario.Name),
        RiskFraction = 0.01m,
        AtrBufferMultiple = 0.5m,
        RewardRiskMultiple = 2m,
    }));
    engine.Run();
    BacktestResult result = engine.GetResult();
    string output = Path.Combine(strategyPath, "sensitivity-reports", scenario.Name);
    ReportWriter.WriteAll(result, Path.Combine(output, runId));
    Console.WriteLine($"{scenario.Name}: orders={result.TotalOrders}, closed={result.Trades.ClosedPositions}, " +
        $"ending USDT={result.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance}");
}

record Scenario(string Name, bool MarketSlip, bool HighFees, bool AdverseStop);
