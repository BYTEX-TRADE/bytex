using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class HistoricalInputsTests
{
    private const long Minute = 60_000_000_000;
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/OKX/BTC-USDT-SWAP/minute/1/last/provider");
    private static readonly MarketKey Key = Series.MarketKey;
    private static readonly UnixNanos Time = new(Minute);
    private static readonly UnixNanos Late = new(Minute + 180_000_000);

    private static Instrument Perpetual(MarketKey key, string symbol, string currency = "BTC") => new CryptoPerpetual(new InstrumentSpec
    {
        Id = key, RawSymbol = new Symbol(symbol),
        AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(currency, 8), QuoteCurrency = Currency.FromCode("USDT", 8),
        PricePrecision = 1, PriceIncrement = new Price(0.1m, 1),
        SizePrecision = 4, SizeIncrement = new Quantity(0.0001m, 4)
    });

    private static HistoricalInputs Inputs() => new(new Dictionary<MarketKey, Instrument> { [Key] = Perpetual(Key, Key.Symbol.Value) });
    private static Price P(decimal value) => new(value, 1);
    private static Quantity Q(decimal value) => new(value, 4);
    private static Bar Candle => new(Series, P(100), P(104), P(98), P(101), Q(5), Time, Late);
    private static FundingRateUpdate Rate => new(Key, 0.001m, new UnixNanos(3 * Minute), Time, Late);
    private static QuoteTick Quote => new(Key, P(99), P(101), Q(4), Q(5), Time, Late);
    private static TradeTick Trade => new(Key, P(100), Q(2), AggressorSide.Buyer, new TradeId("t|id\n"), Time, Late);
    private static OrderBookDepth Depth => new(Key,
        [new(P(99), Q(1), 2), new(P(98), Q(2), 3)], [new(P(101), Q(3))], RecordFlags.Snapshot, 2, Time, Late);
    private static OrderBookDelta Delta => new(Key, BookAction.Update, new BookOrder(OrderSide.Buy, P(99), Q(5), 42),
        RecordFlags.Last, 3, Time, Late);

    private static string Fingerprint(params IData[] data)
    {
        using var inputs = Inputs();
        foreach (var item in inputs.Order(data.Select(inputs.Normalize)))
        {
            inputs.Observe(item);
        }

        Assert.Equal(data.LongLength, inputs.Count);
        return inputs.Finish();
    }

    [Theory]
    [InlineData(false, false, "54FAADA743CF5924FC7A4302509793BD82B26D5F2304782F09F8B4E9E4B014EB")]
    [InlineData(true, false, "54FAADA743CF5924FC7A4302509793BD82B26D5F2304782F09F8B4E9E4B014EB")]
    [InlineData(true, true, "DDFB3CA1BC8275259ECAB31BEB0EED69C1DF57FD3ED0C981F48380090CB79CD7")]
    public void Confirmed_candles_match_the_phase_one_reference(bool delayed, bool zero, string expected)
    {
        const long start = 1_797_206_400_000_000_000;
        static decimal PriceAt(int minute) => 95000m + Math.Abs(minute % 160 - 80) * 15m;
        using var inputs = Inputs();
        for (int i = 0; i < 2082; i++)
        {
            decimal a = PriceAt(i), b = PriceAt(i + 1);
            long close = start + (i + 1) * Minute;
            var bar = new Bar(Series, P(a), P(Math.Max(a, b) + 1), P(Math.Min(a, b) - 1), P(b),
                Q(zero && i == 2081 ? 0m : (500m + i % 20) * 0.01m),
                new UnixNanos(close), new UnixNanos(delayed && i == 2081 ? close + 180_000_000 : close));
            Assert.Equal(start + i * Minute, HistoricalInputs.OpenTime(bar));
            inputs.Observe(inputs.Normalize(bar));
        }
        Assert.Equal(2082L, inputs.Count);
        Assert.Equal(expected, inputs.Finish());
    }

    [Fact]
    public void HistoricalReplayRejectsCrossedExecutableDepthInUnsortedLadders()
    {
        using var inputs = Inputs();
        var crossed = Depth with
        {
            Bids = [new(P(98), Q(1)), new(P(102), Q(2))],
            Asks = [new(P(104), Q(1)), new(P(101), Q(2))],
        };
        var book = new OrderBook(Key, BookType.L2);
        book.Apply(crossed);
        Assert.Equal(P(101), book.SimulateAveragePrice(OrderSide.Buy, Q(1)));
        Assert.Equal(P(102), book.SimulateAveragePrice(OrderSide.Sell, Q(1)));

        Assert.Throws<InvalidDataException>(() => inputs.Order([inputs.Normalize(crossed)]));
        var locked = crossed with { Bids = [new(P(101), Q(1)), new(P(102), Q(0))] };
        Assert.Single(inputs.Order([inputs.Normalize(locked)]));
        Assert.Single(inputs.Order([inputs.Normalize(crossed with { Asks = [] })]));
    }

    [Fact]
    public void Tied_candles_use_the_ordinal_native_series_even_if_internal_keys_sort_differently()
    {
        var eth = MarketKey.Parse("bx-market:v2/OKX/AAA");
        using var inputs = new HistoricalInputs(new Dictionary<MarketKey, Instrument>
        {
            [eth] = Perpetual(eth, "ETH-USDT-SWAP", "ETH"), [Key] = Perpetual(Key, Key.Symbol.Value)
        });
        var btc = Candle with { EventTime = new UnixNanos(2 * Minute) };
        var other = btc with { CandleSeries = new CandleSeries(eth, new SamplingRule(2, SamplingMethod.Minute, PriceType.Last)) };
        var ordered = inputs.Order([inputs.Normalize(other), inputs.Normalize(btc)]);
        Assert.Equal(Key, ordered[0].MarketKey);
        Assert.Equal(eth, ordered[1].MarketKey);
    }

    [Fact]
    public void Golden_mixed_digest_includes_every_stream_in_dispatch_order_and_ignores_arrival()
    {
        // Independent SHA-256 of bytex-historical-inputs-v1 followed by FUNDING, CANDLE, QUOTE,
        // TRADE (opaque ID dHxpZAo=), DEPTH and DELTA lines with a final LF.
        const string expected = "CEEBF6B9F4D3A638567B59630E03086BF9CB7729AF9289C75B2414D7C8732F6A";
        IData[] unordered = [Candle, Trade, Quote, Delta, Depth, Rate];
        using var inputs = Inputs();
        var ordered = inputs.Order(unordered.Select(inputs.Normalize));
        Assert.Equal(0L, inputs.Count);
        Assert.All(ordered, row => Assert.Equal(row.EventTime, row.CreatedTime));
        Assert.All(unordered, row => Assert.Equal(Late, row.CreatedTime));
        Assert.Equal(expected, Fingerprint(unordered));
        Assert.Equal(expected, Fingerprint(ordered.ToArray()));
        Assert.NotEqual(expected, Fingerprint(Candle));
        foreach (var row in ordered)
        {
            inputs.Observe(row);
        }

        Assert.Equal(expected, inputs.Finish());
        Assert.Equal(expected, inputs.Finish());
        Assert.Throws<InvalidOperationException>(() => inputs.Observe(ordered[0]));
    }

    [Fact]
    public void Late_non_candle_still_commits_the_warmup_and_only_observed_rows_count()
    {
        var funding = Rate with { EventTime = new UnixNanos(2 * Minute) };
        using var inputs = Inputs();
        var ordered = inputs.Order([inputs.Normalize(funding), inputs.Normalize(Candle)]);
        inputs.Observe(ordered[0]);
        Assert.Equal(1L, inputs.Count);
        Assert.Equal(Fingerprint(Candle), inputs.Finish());
        Assert.NotEqual(Fingerprint(Candle, funding), Fingerprint(Candle with { Close = P(102) }, funding));
        Assert.NotEqual(Fingerprint(Candle, funding), Fingerprint(funding));
    }

    [Fact]
    public void Numeric_fields_use_invariant_text_and_funding_time_distinguishes_null_from_zero()
    {
        var original = CultureInfo.CurrentCulture;
        string expected = Fingerprint(Quote, Trade, Rate);
        var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        try
        {
            CultureInfo.CurrentCulture = comma;
            Assert.Equal(expected, Fingerprint(Quote, Trade, Rate with { Rate = 0.00100m }));
            Assert.NotEqual(expected, Fingerprint(Quote, Trade, Rate with { Rate = -0.001m }));
            Assert.NotEqual(Fingerprint(Rate with { NextFundingTime = null }), Fingerprint(Rate with { NextFundingTime = UnixNanos.Zero }));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void Individual_tick_book_and_ladder_fields_are_bound()
    {
        static void Changes(IData original, params IData[] alternatives)
        {
            string baseline = Fingerprint(original);
            foreach (var alternative in alternatives)
            {
                Assert.NotEqual(baseline, Fingerprint(alternative));
            }
        }

        Changes(Trade, Trade with { Price = P(101) }, Trade with { Size = Q(3) }, Trade with { Aggressor = AggressorSide.Seller },
            Trade with { TradeId = new TradeId("t|id") }, Trade with { EventTime = new UnixNanos(Minute + 1) });
        Changes(Quote, Quote with { Ask = P(102) }, Quote with { Bid = P(98) }, Quote with { AskSize = Q(0) },
            Quote with { BidSize = Q(0) }, Quote with { Bid = new Price(99m, 2) });
        Changes(Delta, Delta with { Sequence = 4 }, Delta with { Flags = RecordFlags.None }, Delta with { Action = BookAction.Delete },
            Delta with { Order = Delta.Order with { Side = OrderSide.Sell } }, Delta with { Order = Delta.Order with { OrderId = 43 } },
            Delta with { Order = Delta.Order with { Price = P(98) } }, Delta with { Order = Delta.Order with { Size = Q(3) } });
        Changes(Depth, Depth with { Sequence = 3 }, Depth with { Flags = RecordFlags.None }, Depth with { Bids = Depth.Bids.Reverse().ToArray() },
            Depth with { Asks = [] }, Depth with { Bids = [Depth.Bids[0], Depth.Bids[1] with { Count = 2 }] },
            Depth with { Asks = [new(P(101), Q(1))] });
    }

    [Fact]
    public void Book_sequence_precedes_record_form_and_explicit_clear_precedes_its_delta()
    {
        var snapshot = Depth with { Sequence = 5 };
        var clear = OrderBookDelta.Clear(Key, Delta.Sequence, Time, Late);
        using var inputs = Inputs();
        var rows = inputs.Order([inputs.Normalize(snapshot), inputs.Normalize(Delta), inputs.Normalize(clear)]);
        Assert.Equal(BookAction.Clear, Assert.IsType<OrderBookDelta>(rows[0]).Action);
        Assert.Equal(BookAction.Update, Assert.IsType<OrderBookDelta>(rows[1]).Action);
        Assert.IsType<OrderBookDepth>(rows[2]);
        foreach (var item in rows)
        {
            inputs.Observe(item);
        }

        Assert.Equal(3L, inputs.Count);
    }

    [Fact]
    public void Unknown_streams_duplicates_unsequenced_ties_and_reversed_dispatch_fail_closed()
    {
        using var inputs = Inputs();
        void Refuse(IData a, IData b) => Assert.Throws<InvalidDataException>(() => inputs.Order([inputs.Normalize(a), inputs.Normalize(b)]));
        Refuse(Candle, Candle with { Close = P(100) });
        Refuse(Rate, Rate with { Rate = 0.02m });
        Refuse(Quote, Quote with { Bid = P(98) });
        Refuse(Trade, Trade with { TradeId = new TradeId("next") });
        Refuse(Delta, Delta with { Order = Delta.Order with { OrderId = 43 } });
        Refuse(Depth, Delta with { Sequence = Depth.Sequence });
        Refuse(Depth with { Sequence = 0 }, Delta);
        Assert.Throws<InvalidDataException>(() => inputs.Normalize(new MarkPriceUpdate(Key, P(10), Time, Late)));
        Assert.Throws<InvalidDataException>(() => inputs.Observe(Candle));
        inputs.Observe(inputs.Normalize(Delta));
        Assert.Throws<InvalidDataException>(() => inputs.Observe(inputs.Normalize(Depth)));
    }

    [Fact]
    public void Same_time_quotes_and_trades_across_markets_use_native_identity_before_opaque_ids()
    {
        var eth = MarketKey.Parse("bx-market:v2/OKX/AAA");
        using var inputs = new HistoricalInputs(new Dictionary<MarketKey, Instrument>
        {
            [eth] = Perpetual(eth, "ETH-USDT-SWAP", "ETH"), [Key] = Perpetual(Key, Key.Symbol.Value)
        });
        var ethQuote = Quote with { MarketKey = eth };
        var btcTrade = Trade with { TradeId = new TradeId("200") };
        var ethTrade = Trade with { MarketKey = eth, TradeId = new TradeId("1") };
        IData[] events = [ethTrade, btcTrade, ethQuote, Quote];
        var ordered = inputs.Order(events.Select(inputs.Normalize));
        Assert.Equal(inputs.Order(events.Reverse().Select(inputs.Normalize)).ToArray(), ordered.ToArray());
        Assert.Equal(Key, Assert.IsType<QuoteTick>(ordered[0]).MarketKey);
        Assert.Equal(Key, Assert.IsType<TradeTick>(ordered[1]).MarketKey);
        Assert.Equal(eth, Assert.IsType<QuoteTick>(ordered[2]).MarketKey);
        Assert.Equal(eth, Assert.IsType<TradeTick>(ordered[3]).MarketKey);
    }

    [Fact]
    public void Numeric_trade_ids_and_arrival_stamps_do_not_prove_same_market_sequence()
    {
        using var inputs = Inputs();
        var first = Trade with { TradeId = new TradeId("9"), CreatedTime = Time };
        var second = Trade with { TradeId = new TradeId("10") };
        Assert.Throws<InvalidDataException>(() => inputs.Order([inputs.Normalize(second), inputs.Normalize(first)]));
        var earlierQuote = Quote with { CreatedTime = Time, BidSize = Q(1) };
        Assert.Throws<InvalidDataException>(() => inputs.Order([inputs.Normalize(Quote), inputs.Normalize(earlierQuote)]));
    }

    [Fact]
    public void Warmup_close_can_precede_an_opening_quote_at_the_same_instant_and_is_bound_in_mixed_runs()
    {
        var warm = Candle with { CreatedTime = Time };
        using var boundary = Inputs();
        boundary.ObserveWarmup(warm);
        boundary.Observe(boundary.Normalize(Quote));
        Assert.Equal(2L, boundary.Count);
        Assert.NotEqual(Fingerprint(Quote), boundary.Finish());

        // With identical chronology, only the warm-up role distinguishes these two mixed runs.
        var later = Quote with { EventTime = new UnixNanos(Time.Value + 1) };
        using var mixed = Inputs();
        mixed.ObserveWarmup(warm);
        mixed.Observe(mixed.Normalize(later));
        Assert.NotEqual(Fingerprint(warm, later), mixed.Finish());

        using var candles = Inputs();
        candles.ObserveWarmup(warm);
        Assert.Equal(Fingerprint(warm), candles.Finish());
    }

    [Fact]
    public void Warmup_cannot_repeat_a_slot_cross_the_start_or_resume_during_dispatch()
    {
        var warm = Candle with { CreatedTime = Time };
        using var inputs = Inputs();
        inputs.ObserveWarmup(warm);
        Assert.Throws<InvalidDataException>(() => inputs.ObserveWarmup(warm));
        Assert.Throws<InvalidDataException>(() => inputs.Observe(warm));
        Assert.Throws<InvalidDataException>(() => inputs.Observe(inputs.Normalize(Quote with { EventTime = UnixNanos.Zero })));
        var overlapping = warm with
        {
            CandleSeries = new CandleSeries(Key, new SamplingRule(2, SamplingMethod.Minute, PriceType.Last)),
            EventTime = new UnixNanos(2 * Minute)
        };
        Assert.Throws<InvalidDataException>(() => inputs.Observe(inputs.Normalize(overlapping)));
        inputs.Observe(inputs.Normalize(Quote));
        Assert.Throws<InvalidDataException>(() => inputs.ObserveWarmup(warm with
        {
            EventTime = new UnixNanos(2 * Minute), CreatedTime = new UnixNanos(2 * Minute)
        }));
    }

    [Fact]
    public void Document_market_and_series_ranks_are_independent_and_ticks_are_paired_per_market()
    {
        var eth = MarketKey.Parse("bx-market:v2/OKX/ETH-USDT-SWAP");
        var other = Series with { MarketKey = eth };
        using var inputs = new HistoricalInputs(new Dictionary<MarketKey, Instrument>
        {
            [eth] = Perpetual(eth, eth.Symbol.Value, "ETH"), [Key] = Perpetual(Key, Key.Symbol.Value)
        });
        inputs.SetDocumentOrder([eth, Key], [Series, other]);
        IData[] expected =
        [
            Rate with { MarketKey = eth }, Rate,
            Candle, Candle with { CandleSeries = other },
            Quote with { MarketKey = eth }, Trade with { MarketKey = eth }, Quote, Trade,
            Depth with { MarketKey = eth }, Delta with { MarketKey = eth }, Depth, Delta
        ];
        var rows = inputs.Order(expected.Reverse().Select(inputs.Normalize));
        Assert.Equal(expected.Select(inputs.Normalize).ToArray(), rows.ToArray());
        foreach (var row in rows)
        {
            inputs.Observe(row);
        }

        Assert.Throws<InvalidOperationException>(() => inputs.SetDocumentOrder([Key], [Series]));
    }

    [Fact]
    public void Candle_only_v1_sorts_each_close_while_mixed_hashes_distinguish_actual_document_dispatch()
    {
        var eth = MarketKey.Parse("bx-market:v2/OKX/ETH-USDT-SWAP");
        var other = Series with { MarketKey = eth };
        var markets = new Dictionary<MarketKey, Instrument>
        {
            [eth] = Perpetual(eth, eth.Symbol.Value, "ETH"), [Key] = Perpetual(Key, Key.Symbol.Value)
        };
        var btcBar = Candle with { CreatedTime = Time };
        var ethBar = btcBar with { CandleSeries = other };
        const string expected = "A9610707C436226A804C5BAC9D979B65B3E0201D283FD369903DE6679C5933E0";

        string Dispatch(bool ethFirst, bool mixed)
        {
            using var inputs = new HistoricalInputs(markets);
            inputs.SetDocumentOrder([Key, eth], ethFirst ? [other, Series] : [Series, other]);
            var rows = inputs.Order([btcBar, ethBar]);
            Assert.Equal(ethFirst ? eth : Key, rows[0].MarketKey);
            foreach (var row in rows)
            {
                inputs.Observe(row);
            }

            if (mixed)
            {
                inputs.Observe(inputs.Normalize(Quote));
            }

            return inputs.Finish();
        }

        Assert.Equal(expected, Dispatch(ethFirst: false, mixed: false));
        Assert.Equal(expected, Dispatch(ethFirst: true, mixed: false));
        Assert.NotEqual(Dispatch(ethFirst: false, mixed: true), Dispatch(ethFirst: true, mixed: true));

        using var history = new HistoricalInputs(markets);
        history.SetDocumentOrder([eth, Key], [other, Series]);
        var warmup = history.OrderWarmup([ethBar, btcBar]);
        Assert.Equal(Key, warmup[0].MarketKey);
        Assert.Throws<InvalidDataException>(() => history.OrderWarmup([history.Normalize(Quote)]));
        // A primary-last callback can arrive in the opposite order to the canonical receipt.
        history.ObserveWarmup(ethBar);
        history.ObserveWarmup(btcBar);
        Assert.Throws<InvalidDataException>(() => history.ObserveWarmup(ethBar));
        Assert.Equal(expected, history.Finish());
    }

    [Fact]
    public void Equivalent_durations_cannot_hide_a_duplicate_slot_behind_different_declared_ranks()
    {
        var seconds = new CandleSeries(Key, new SamplingRule(60, SamplingMethod.Second, PriceType.Last));
        Assert.Equal(Minute, HistoricalInputs.Interval(seconds));
        Assert.Throws<InvalidDataException>(() => HistoricalInputs.Interval(
            new CandleSeries(Key, new SamplingRule(int.MaxValue, SamplingMethod.Week, PriceType.Last))));
        using var inputs = Inputs();
        inputs.SetDocumentOrder([Key], [Series, seconds]);
        var alias = Candle with { CandleSeries = seconds };
        Assert.Throws<InvalidDataException>(() => inputs.Order([inputs.Normalize(Candle), inputs.Normalize(alias)]));
    }

    [Fact]
    public void Invalid_candle_slots_identity_and_ranges_cannot_be_fingerprinted()
    {
        Bar[] invalid =
        [
            Candle with { IsRevision = true }, Candle with { EventTime = UnixNanos.Zero },
            Candle with { EventTime = new UnixNanos(Minute + 1) }, Candle with { Low = P(0) }, Candle with { High = P(99) },
            Candle with { CandleSeries = Series with { Source = CandleOrigin.Computed } },
            Candle with { CandleSeries = new CandleSeries(Key, new SamplingRule(int.MaxValue, SamplingMethod.Week, PriceType.Last)) },
            Candle with { CandleSeries = new CandleSeries(Key, new SamplingRule(1, SamplingMethod.Tick, PriceType.Last)) }
        ];
        foreach (var item in invalid)
        {
            Assert.Throws<InvalidDataException>(() => Fingerprint(item));
        }

        foreach (string name in new[] { "btc", "BTC|X", "BTC\nX" })
        {
            using var inputs = new HistoricalInputs(new Dictionary<MarketKey, Instrument> { [Key] = Perpetual(Key, name) });
            Assert.Throws<InvalidDataException>(() => inputs.Observe(inputs.Normalize(Candle)));
        }
        using var missing = new HistoricalInputs(new Dictionary<MarketKey, Instrument>());
        Assert.Throws<InvalidDataException>(() => missing.Observe(missing.Normalize(Candle)));
    }
}
