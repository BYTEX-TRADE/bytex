using Bytex.Community.IFP;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.IFP.Tests;

public sealed class ComponentsTests
{
    private static readonly CandleSeries Series = new(MarketKey.Parse("bx-market:v2/SIM/BTCUSDT-PERP"), new SamplingRule(60, SamplingMethod.Minute, PriceType.Last));
    private static Bar Bar(decimal high = 101m, decimal low = 99m, bool revision = false) => new(Series, new(100m, 1), new(high, 1), new(low, 1), new(100m, 1), new(1m, 3), default, default, revision);
    private static ConfirmedFractal Swing(FractalKind kind, int index, decimal price) => new(kind, index, price, index + 5);

    [Fact]
    public void Fractal_appears_after_five_subsequent_bars_only()
    {
        ConfirmedFractalDetector d = new();
        for (int i = 0; i < 5; i++) Assert.Empty(d.Add(Bar()));
        Assert.Empty(d.Add(Bar(110m, 99m)));
        for (int i = 0; i < 4; i++) Assert.Empty(d.Add(Bar()));
        Assert.Equal(5, Assert.Single(d.Add(Bar())).CandleIndex);
    }

    [Fact]
    public void Fractal_ties_choose_earliest_and_ignore_revision()
    {
        ConfirmedFractalDetector d = new();
        for (int i = 0; i < 5; i++) d.Add(Bar());
        d.Add(Bar(110m, 90m));
        d.Add(Bar(110m, 90m));
        for (int i = 0; i < 3; i++) d.Add(Bar());
        Assert.Empty(d.Add(Bar(revision: true)));
        Assert.Contains(d.Add(Bar()), x => x.Kind == FractalKind.High && x.CandleIndex == 5);
    }

    [Fact]
    public void Bullish_impulse_zone_and_break_invalidation()
    {
        FibonacciImpulseTracker t = new();
        t.Add(Swing(FractalKind.Low, 1, 100m));
        FibonacciImpulse p = t.Add(Swing(FractalKind.High, 12, 200m))!;
        Assert.Equal(121.4m, p.ZoneLow);
        Assert.Equal(138.2m, p.ZoneHigh);
        Assert.True(p.IsInvalidatedBy(Swing(FractalKind.Low, 23, 99m)));
    }

    [Fact]
    public void Bearish_impulse_zone_and_break_invalidation()
    {
        FibonacciImpulseTracker t = new();
        t.Add(Swing(FractalKind.High, 1, 200m));
        FibonacciImpulse p = t.Add(Swing(FractalKind.Low, 12, 100m))!;
        Assert.Equal(161.8m, p.ZoneLow);
        Assert.Equal(178.6m, p.ZoneHigh);
        Assert.True(p.IsInvalidatedBy(Swing(FractalKind.High, 23, 201m)));
    }

    [Fact]
    public void Risk_sizer_includes_fees_and_instrument_limits()
    {
        CryptoPerpetual instrument = Perp();
        Quantity noFee = RiskSizer.Calculate(instrument, new(10000m, Currencies.USDT), new(0m, Currencies.USDT), new(100m, 1), new(90m, 1), true, estimatedFeeRate: 0m)!.Value;
        Quantity fee = RiskSizer.Calculate(instrument, new(10000m, Currencies.USDT), new(0m, Currencies.USDT), new(100m, 1), new(90m, 1), true)!.Value;
        Assert.True(fee.Value < noFee.Value);
        Assert.Null(RiskSizer.Calculate(instrument, new(0.01m, Currencies.USDT), new(0m, Currencies.USDT), new(100m, 1), new(99.9m, 1), true));
        Assert.Null(RiskSizer.Calculate(Perp(min: 100m), new(10000m, Currencies.USDT), new(0m, Currencies.USDT), new(100m, 1), new(90m, 1), true));
        Assert.Null(RiskSizer.Calculate(Perp(max: 0.01m), new(10000m, Currencies.USDT), new(0m, Currencies.USDT), new(100m, 1), new(90m, 1), true));
        Assert.Null(RiskSizer.Calculate(Perp(minNotional: 10000m), new(10000m, Currencies.USDT), new(0m, Currencies.USDT), new(100m, 1), new(90m, 1), true));
    }

    private static CryptoPerpetual Perp(decimal? min = null, decimal? max = null, decimal? minNotional = null) => new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT-PERP"), AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT,
        PricePrecision = 1, SizePrecision = 3, PriceIncrement = new(0.1m, 1), SizeIncrement = new(0.001m, 3),
        MinQuantity = min is { } mn ? new(mn, 3) : null, MaxQuantity = max is { } mx ? new(mx, 3) : null,
        MinNotional = minNotional is { } n ? new(n, Currencies.USDT) : null, TakerFee = 0.0005m,
    });
}
