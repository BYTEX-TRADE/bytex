using Bytex.Backtest;
using Bytex.Community.FundingReversion.Prep;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.FundingReversion.Tests;

/// <summary>Deterministic market events through the same simulator and contract as the CLI run.</summary>
internal static class Scenario
{
    private static readonly UnixNanos _epoch = UnixNanos.Parse("2025-01-01T00:00:00Z");

    private static CryptoPerpetual Contract => Binance2025.Contract;

    public static FundingReversionConfig Settings => new()
    {
        MarketKey = Contract.Id,
        CandleSeries = Binance2025.Series,
        FundingWindow = 2,
        EmaPeriod = 9,
        AtrPeriod = 2,
        RsiPeriod = 2,
        AdxPeriod = 2,
        StretchAtr = 1m,
        MaxAdx = 55m,
        RetestAtr = 0.2m,
        RiskFraction = 0.01m,
        MaxNotional = 2_000m,
        StopAtr = 2m,
    };

    public static FundingRateUpdate Rate(int hour, decimal rate, int offsetMs = 0)
    {
        UnixNanos time = _epoch.AddNanos(hour * UnixNanos.NanosPerHour + offsetMs * UnixNanos.NanosPerMillisecond);
        return new FundingRateUpdate(Contract.Id, rate, null, time, time);
    }

    public static Bar Candle(int hour, decimal open = 10_000m, decimal high = 10_010m, decimal low = 9_990m,
        decimal close = 10_000m, decimal volume = 1_000m)
    {
        UnixNanos time = _epoch.AddNanos((hour + 1) * UnixNanos.NanosPerHour - UnixNanos.NanosPerMillisecond);
        return new Bar(Binance2025.Series, Contract.MakePrice(open), Contract.MakePrice(high), Contract.MakePrice(low),
            Contract.MakePrice(close), Contract.MakeQuantity(volume), time, time);
    }

    public static Bar Stretch(int hour, bool isLong = false) => isLong
        ? Candle(hour, 10_000m, 10_010m, 9_890m, 9_900m)
        : Candle(hour, 10_000m, 10_110m, 9_990m, 10_100m);

    public static Bar Fill(int hour, bool isLong = false, decimal volume = 1_000m) => isLong
        ? Candle(hour, 9_900m, 9_910m, 9_880m, 9_886m, volume)
        : Candle(hour, 10_100m, 10_120m, 10_090m, 10_114m, volume);

    public static List<IData> Baseline()
    {
        List<IData> data = [Rate(0, 0.00001m), Rate(8, -0.00001m, 15)];
        for (int hour = 0; hour < 16; hour++)
        {
            data.Add(Candle(hour));
        }

        return data;
    }

    // Before the shock, ATR = 20 and EMA = 10000. The shock gives TR = 120, ATR = 70,
    // EMA = 10000 +/- 20, RSI = 100 or 0, ADX = 50, and a 14-point retest offset.
    public static List<IData> Setup(bool isLong = false) =>
        [.. Baseline(), Rate(16, isLong ? -0.0002m : 0.0002m), Stretch(16, isLong)];

    public static BacktestEngine Engine(IEnumerable<IData> data, FundingReversionConfig? config = null)
    {
        var engine = new BacktestEngine(new BacktestEngineConfig { RunId = "offline", StopOnRuntimeModuleFault = true });
        engine.AddInstrument(Contract);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Contract.Venue,
            AccountType = AccountType.Margin,
            BaseCurrency = Currencies.USDT,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
            DefaultLeverage = 2m,
            BarVolumeShare = 0.01m,
            FillModel = new FillModel(0m, 1m, 0m, 2025),
        });
        engine.AddStrategy(new FundingReversion(config ?? Settings));
        engine.AddData(data);
        return engine;
    }

    public static BacktestResult Run(IEnumerable<IData> data, FundingReversionConfig? config = null)
    {
        using BacktestEngine engine = Engine(data, config);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        Assert.Empty(result.Liquidations);
        Assert.Empty(engine.Cache.OrdersOpen());
        Assert.Empty(engine.Cache.PositionsOpen());
        Assert.DoesNotContain(result.Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
        return result;
    }
}
