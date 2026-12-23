using Bytex.Adapters.Bitget;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests;

// Why: SamplingRule.IntervalNanos THROWS InvalidOperationException for a tick, volume or value series. A guard written
// as `long interval = candleSeries.Spec.IntervalNanos; if (interval <= 0) throw new ArgumentException(...)` therefore
// never reaches its throw: the caller of a "time bars only" history gets InvalidOperationException ("Tick is not time
// based.") instead of the ArgumentException the API promises for an unsupported series. KrakenHistory checks
// IsTimeAggregated BEFORE reading IntervalNanos; Bitget, OKX, Gate and KuCoin (spot and futures) did not.
public sealed class HistoryNonTimeSeriesTests
{
    private const string Unreachable = "http://127.0.0.1:1";

    private static Instrument Spot(string venue, string symbol) => new CurrencyPair(new InstrumentSpec
    {
        Id = MarketKey.Parse($"bx-market:v2/{venue}/{symbol}"),
        RawSymbol = new Symbol(symbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode("BTC"),
        QuoteCurrency = Currency.FromCode("USDT"),
        SettlementCurrency = Currency.FromCode("USDT"),
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        EventTime = TestTradingRuntime.Now,
        CreatedTime = TestTradingRuntime.Now,
    });

    private static CandleSeries Tick(string venue, string symbol) =>
        CandleSeries.Parse($"bx-candle:v2/{venue}/{symbol}/tick/100/last/provider");

    [Fact]
    public async Task Bitget_history_refuses_a_tick_series_with_ArgumentException()
    {
        using BitgetHttp http = new(new BitgetDataClientConfig
        {
            ProductType = BitgetProductType.Spot,
            BaseUrlHttp = Unreachable,
        });

        await Assert.ThrowsAsync<ArgumentException>(() => BitgetHistory.FetchBarsAsync(
            http, Spot("BITGET", "BTCUSDT"), Tick("BITGET", "BTCUSDT"),
            null, null, 10, TestTradingRuntime.Now));
    }

    [Fact]
    public async Task Okx_history_refuses_a_tick_series_with_ArgumentException()
    {
        using OkxHttp http = new(new OkxDataClientConfig
        {
            InstrumentType = OkxInstrumentType.Spot,
            BaseUrlHttp = Unreachable,
        });

        await Assert.ThrowsAsync<ArgumentException>(() => OkxHistory.FetchBarsAsync(
            http, Spot("OKX", "BTC-USDT"), Tick("OKX", "BTC-USDT"),
            null, null, 10, TestTradingRuntime.Now));
    }

    [Fact]
    public async Task Gate_history_refuses_a_tick_series_with_ArgumentException()
    {
        using GateHttp http = new(new GateDataClientConfig
        {
            ProductType = GateProductType.Spot,
            BaseUrlHttp = Unreachable,
        });

        await Assert.ThrowsAsync<ArgumentException>(() => GateHistory.FetchBarsAsync(
            http, Spot("GATE", "BTC_USDT"), Tick("GATE", "BTC_USDT"),
            null, null, 10, TestTradingRuntime.Now));
    }

    [Fact]
    public async Task Kucoin_spot_history_refuses_a_tick_series_with_ArgumentException()
    {
        using KucoinHttp http = new(new KucoinDataClientConfig
        {
            ProductType = KucoinProductType.Spot,
            BaseUrlHttp = Unreachable,
        });

        await Assert.ThrowsAsync<ArgumentException>(() => KucoinHistory.FetchBarsAsync(
            http, Spot("KUCOIN", "BTC-USDT"), Tick("KUCOIN", "BTC-USDT"),
            null, null, 10, TestTradingRuntime.Now));
    }

    [Fact]
    public async Task Kucoin_futures_history_refuses_a_tick_series_with_ArgumentException()
    {
        using KucoinHttp http = new(new KucoinDataClientConfig
        {
            ProductType = KucoinProductType.Futures,
            BaseUrlHttp = Unreachable,
        });

        await Assert.ThrowsAsync<ArgumentException>(() => KucoinHistory.FetchBarsAsync(
            http, Spot("KUCOIN", "BTC-USDT"), Tick("KUCOIN", "BTC-USDT"),
            null, null, 10, TestTradingRuntime.Now));
    }
}
