using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Timing;
using Bytex.Live.Sandbox;
using Bytex.Core.Adapters;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Sandbox;

// Why: sandbox mode is what users run before risking money. Orders must fill against the market data that
// flows through the tradingRuntime, at the prices that data implies, and balances must move accordingly - and the venue must
// be able to say which of that data a fill came out of, because a fill measured against a book, a quote and a bar
// are three different claims.
public sealed partial class SandboxExecutionClientTests
{
    [Fact]
    public async Task A_paper_venue_asks_for_the_book_of_an_instrument_it_already_had()
    {
        // The defect: the book was asked for only when an instrument ARRIVED, so an instrument already in the cache
        // when the venue connected - which is every instrument of a node that loads them before it connects - was
        // never asked about. Depth never came, and paper matched against bars while the release claimed otherwise.
        using Harness h = new();
        await h.ConnectAsync();

        MatchingAgainst row = Assert.Single(h.Client.Matching());
        Assert.True(row.WantsBook, "the paper venue is configured to match against a book by default");
        Assert.True(row.BookRequested, "the venue never asked its data client for the book of an instrument it held");
    }

    [Fact]
    public async Task A_paper_venue_told_not_to_use_the_book_asks_for_nothing()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE",
            StartingBalances = ["100000 USDT"],
            MatchAgainstBook = false,
        });
        await h.ConnectAsync();

        MatchingAgainst row = Assert.Single(h.Client.Matching());
        Assert.False(row.WantsBook);
        Assert.False(row.BookRequested, "a venue that does not match against the book should not be asking for depth");
    }

    [Fact]
    public async Task A_paper_venue_says_what_it_is_matching_against_and_changes_its_answer_when_the_book_arrives()
    {
        using Harness h = new();
        await h.ConnectAsync();

        // Nothing has arrived: the venue holds the instrument and would match nothing.
        MatchingAgainst nothing = Assert.Single(h.Client.Matching());
        Assert.Equal(h.Instrument.Id, nothing.MarketKey);
        Assert.Equal(MatchingAgainst.Nothing, nothing.Against);
        Assert.True(nothing.WantsBook, "the paper venue is configured to match against a book by default");

        // A quote, and no book yet: it would match at the touch, whatever it was configured to want.
        h.Quote(29_999.00m, 30_000.00m, 1);
        Assert.Equal(MatchingAgainst.Quotes, Assert.Single(h.Client.Matching()).Against);

        // The book arrives and the answer changes with it.
        h.Book(bid: 29_999.00m, bidSize: 3m, ask: 30_000.00m, askSize: 3m, secondsAfterStart: 2);
        Assert.Equal(MatchingAgainst.Book, Assert.Single(h.Client.Matching()).Against);
    }

    [Fact]
    public async Task A_paper_venue_told_not_to_match_against_the_book_says_quotes_even_with_a_book_in_the_cache()
    {
        // The dangerous case to get wrong: depth is flowing, the cache holds it, and this venue is not using it.
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE",
            StartingBalances = ["100000 USDT", "1 BTC"],
            MatchAgainstBook = false,
        });
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);
        h.Book(bid: 29_999.00m, bidSize: 3m, ask: 30_000.00m, askSize: 3m, secondsAfterStart: 2);

        MatchingAgainst row = Assert.Single(h.Client.Matching());
        Assert.Equal(MatchingAgainst.Quotes, row.Against);
        Assert.False(row.WantsBook, "this venue was told not to match against a book");
    }

    private static readonly UnixNanos _t0 = UnixNanos.FromSeconds(1_700_000_000);

    private sealed class Harness : IDisposable
    {
        public Harness(SandboxExecutionClientConfig? config = null)
        {
            Clock = new TestClock(_t0);
            TradingRuntime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, Clock);
            Instrument = TestInstruments.BtcUsdt();
            TradingRuntime.Cache.AddInstrument(Instrument);
            Client = new SandboxExecutionClient(new ClientId("BINANCE-SANDBOX"), config ?? new SandboxExecutionClientConfig { Venue = "BINANCE", StartingBalances = ["100000 USDT", "1 BTC"] }, TradingRuntime.Services);
            TradingRuntime.OrderCoordinator.RegisterClient(Client);
            Strategy = new ProbeStrategy();
            TradingRuntime.ModuleHost.AddStrategy(Strategy);
            TradingRuntime.Start();
        }

        public TestClock Clock { get; }

        public TradingRuntime TradingRuntime { get; }

        public CurrencyPair Instrument { get; }

        public SandboxExecutionClient Client { get; }

        public ProbeStrategy Strategy { get; }

        public Task ConnectAsync() => Client.ConnectAsync(CancellationToken.None);

        public void Quote(decimal bid, decimal ask, int secondsAfterStart)
        {
            UnixNanos ts = _t0.Add(TimeSpan.FromSeconds(secondsAfterStart));
            Clock.SetTime(ts);
            TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(Instrument, bid, ask, ts));
        }

        /// <summary>
        /// One level a side, the way a venue's depth stream builds a book: the deltas go through the data engine, so
        /// the cache maintains the book and the venue matches against what the cache holds - the same route a
        /// backtest takes.
        /// </summary>
        public void Book(decimal bid, decimal bidSize, decimal ask, decimal askSize, int secondsAfterStart)
        {
            UnixNanos ts = _t0.Add(TimeSpan.FromSeconds(secondsAfterStart));
            Clock.SetTime(ts);
            ulong sequence = (ulong)secondsAfterStart + 1UL;
            OrderBookDelta Level(OrderSide side, decimal price, decimal size, ulong id) =>
                new(Instrument.Id, BookAction.Update, new BookOrder(side, Instrument.MakePrice(price), Instrument.MakeQuantity(size), id), RecordFlags.None, sequence, ts, ts);

            TradingRuntime.MarketDataService.OnData(new OrderBookDeltas(
                Instrument.Id,
                [Level(OrderSide.Buy, bid, bidSize, 1), Level(OrderSide.Sell, ask, askSize, 2)],
                RecordFlags.None,
                sequence,
                ts,
                ts));
        }


        public decimal Total(Currency currency)
        {
            Account account = TradingRuntime.Cache.Account(Client.AccountId) ?? throw new InvalidOperationException("sandbox account missing from the cache");
            return account.LastEvent.Balances.Single(b => b.Currency.Equals(currency)).Total.Amount;
        }

        public void Dispose() => TradingRuntime.Dispose();
    }

    [Fact]
    public async Task Resumed_paper_rebuilds_only_fresh_levels_even_when_the_shared_book_is_republished()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(97.29m, 97.30m, 1);
        h.Book(97.29m, 10, 97.30m, 10, 2);
        var cutoff = _t0.Add(TimeSpan.FromHours(1));
        h.Clock.SetTime(cutoff);
        h.Client.RequireFreshMarket();
        var market = h.Instrument;
        void Buy() => h.Strategy.Submit(h.Strategy.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1)));
        var data = h.TradingRuntime.MarketDataService;
        data.OnData(TestInstruments.Quote(market, 97.29m, 97.30m, cutoff));
        Assert.Equal(MatchingAgainst.Nothing, Assert.Single(h.Client.Matching()).Against);
        Buy();
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
        var ts = cutoff.Add(TimeSpan.FromSeconds(1));
        h.Clock.SetTime(ts);
        data.OnData(new OrderBookDelta(market.Id, BookAction.Update,
            new BookOrder(OrderSide.Buy, market.MakePrice(99.99m), market.MakeQuantity(10), 1), RecordFlags.None, 4, ts, ts));
        var shared = h.TradingRuntime.Cache.OrderBook(market.Id)!;
        Assert.Equal(97.30m, shared.BestAskPrice!.Value.Value);
        h.TradingRuntime.Services.MessageBus.Publish(Topics.BookSnapshots(market.Id), shared);
        Buy();
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
        ts = cutoff.Add(TimeSpan.FromSeconds(2));
        h.Clock.SetTime(ts);
        data.OnData(new OrderBookDepth(market.Id, [new BookLevel(market.MakePrice(99.99m), market.MakeQuantity(10))],
            [new BookLevel(market.MakePrice(100m), market.MakeQuantity(10))], RecordFlags.Snapshot, 5, ts, ts));
        Buy();
        Assert.Equal(100m, Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>()).LastPx.Value);
    }

    [Fact]
    public async Task Legacy_restore_keeps_balances_without_reusing_a_preexisting_cache_price()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["10000 USDT"], Restore = new SandboxRestoreConfig(),
        });
        h.Quote(97.29m, 97.30m, 1);
        h.Book(97.29m, 10, 97.30m, 10, 2);
        h.Clock.SetTime(_t0.Add(TimeSpan.FromHours(1)));
        await h.ConnectAsync();
        void Buy() => h.Strategy.Submit(h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1)));
        Buy();
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(10000m, h.Total(Currencies.USDT));
        h.Quote(99.99m, 100m, 3601);
        Buy();
        Assert.Equal(100m, Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>()).LastPx.Value);
    }

    [Fact]
    public async Task Computed_time_bars_cannot_reintroduce_pre_pause_prices()
    {
        using Harness h = new();
        await h.ConnectAsync();
        var market = h.Instrument;
        CandleSeries series = new(market.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Computed);
        h.Clock.SetTime(_t0.Add(TimeSpan.FromSeconds(30)));
        h.Client.RequireFreshMarket();

        void Publish(int minute, decimal volume)
        {
            var at = _t0.Add(TimeSpan.FromMinutes(minute));
            h.Clock.SetTime(at);
            var price = market.MakePrice(100m);
            h.TradingRuntime.MarketDataService.OnData(new Bar(series, price, price, price, price, market.MakeQuantity(volume), at, at));
        }

        Publish(1, 5m); // The only trade may have arrived before the pause.
        Assert.Equal(MatchingAgainst.Nothing, Assert.Single(h.Client.Matching()).Against);
        Publish(2, 0m); // The aggregator can carry forward the previous close.
        Assert.Equal(MatchingAgainst.Nothing, Assert.Single(h.Client.Matching()).Against);
        h.Strategy.Submit(h.Strategy.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1m)));
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Publish(3, 5m);
        Assert.Equal(MatchingAgainst.Bars, Assert.Single(h.Client.Matching()).Against);
        h.Strategy.Submit(h.Strategy.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1m)));
        Assert.Equal(100m, Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>()).LastPx.Value);
    }

    [Fact]
    public async Task Native_provider_candles_fill_only_on_the_exact_sandbox_venue()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], MatchAgainstBook = false,
        });
        var other = TestInstruments.BtcUsdt("BINANCE_US");
        h.TradingRuntime.Cache.AddInstrument(other);
        await h.ConnectAsync();
        void Publish(CurrencyPair instrument, decimal value, int minute)
        {
            var time = _t0.Add(TimeSpan.FromMinutes(minute));
            h.Clock.SetTime(time);
            CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
            var price = instrument.MakePrice(value);
            h.TradingRuntime.MarketDataService.OnData(new Bar(series, price, price, price, price, instrument.MakeQuantity(2m), time, time));
        }

        Publish(other, 50m, 1);
        Assert.Equal(MatchingAgainst.Nothing, Assert.Single(h.Client.Matching()).Against);
        Publish(h.Instrument, 100m, 2);
        Publish(other, 49m, 3);
        h.Strategy.Submit(h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1m)));
        var fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(h.Instrument.Id, fill.MarketKey);
        Assert.Equal(100m, fill.LastPx.Value);
    }

    // ----- The book (0.6 Depth) -----

    [Fact]
    public async Task A_paper_venue_matches_against_the_book_the_venue_is_streaming()
    {
        // The point of paper trading: it is the step before somebody risks money, and the question it exists to
        // answer - would this have filled, and at what - is the one a book answers. Until now the book went past the
        // venue untouched while it matched against quotes and bars.
        using Harness h = new();
        await h.ConnectAsync();
        h.Book(bid: 29_999.00m, bidSize: 3m, ask: 30_000.00m, askSize: 3m, secondsAfterStart: 1);

        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(0.5m));
        h.Strategy.Submit(order);

        OrderFilled fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(30_000.00m, fill.LastPx.Value);
        Assert.Equal(0.5m, fill.LastQty.Value);
    }

    [Theory]
    [InlineData(MatchingAgainst.Bars, 101.00, 1.00)]
    [InlineData(MatchingAgainst.Quotes, 100.50, 0.00)]
    [InlineData(MatchingAgainst.Book, 100.75, 0.00)]
    public async Task A_paper_market_buy_on_a_published_candle_uses_the_available_market(
        string source, decimal expectedPrice, decimal expectedSlippage)
    {
        using Harness h = new();
        CandleSeries series = new(h.Instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(0.5m));
        h.TradingRuntime.Services.MessageBus.Subscribe(Topics.Bars(series), _ => h.Strategy.Submit(order));
        await h.ConnectAsync();

        if (source == MatchingAgainst.Quotes)
        {
            h.Quote(99.50m, 100.25m, 1);
            h.Quote(99.50m, 100.50m, 2);
        }
        else if (source == MatchingAgainst.Book)
        {
            h.Book(99.50m, 2m, 100.75m, 2m, 1);
        }

        UnixNanos time = _t0.Add(TimeSpan.FromMinutes(1));
        h.Clock.SetTime(time);
        h.TradingRuntime.MarketDataService.OnData(new Bar(series,
            h.Instrument.MakePrice(99m), h.Instrument.MakePrice(102m), h.Instrument.MakePrice(98m),
            h.Instrument.MakePrice(100m), h.Instrument.MakeQuantity(5m), time, time));

        OrderFilled fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(expectedPrice, fill.LastPx.Value);
        Assert.Equal(expectedSlippage, order.Slippage);
    }

    [Fact]
    public async Task What_the_book_has_bounds_a_paper_fill()
    {
        // The whole reason to match against a book rather than a quote: three on the offer, five wanted, three filled.
        using Harness h = new();
        await h.ConnectAsync();
        h.Book(bid: 29_999.00m, bidSize: 0.3m, ask: 30_000.00m, askSize: 0.3m, secondsAfterStart: 1);

        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(2m));
        h.Strategy.Submit(order);

        // Three tenths on the offer against two whole units wanted: what the book had, and the rest given up, because
        // a market order rests nowhere.
        Assert.Equal(0.3m, order.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, order.Status);
    }

    [Fact]
    public async Task A_paper_venue_asks_the_data_client_for_the_book_it_means_to_match_against()
    {
        // A venue that matched against a book nobody subscribed to would quietly go on matching against quotes, and
        // the node would look like it was modelling depth while doing nothing of the kind.
        using Harness h = new();

        await h.ConnectAsync();
        h.TradingRuntime.MarketDataService.OnInstrument(h.Instrument);

        Assert.Contains(h.TradingRuntime.MarketDataService.SubscribedTopics, t => t.Contains("book.deltas", StringComparison.Ordinal) && t.Contains("BTCUSDT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_venue_told_not_to_match_against_the_book_neither_asks_for_it_nor_uses_it()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE",
            StartingBalances = ["100000 USDT", "1 BTC"],
            MatchAgainstBook = false,
        });
        await h.ConnectAsync();
        h.TradingRuntime.MarketDataService.OnInstrument(h.Instrument);
        h.Book(bid: 29_999.00m, bidSize: 0.3m, ask: 30_000.00m, askSize: 0.3m, secondsAfterStart: 1);

        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(2m));
        h.Strategy.Submit(order);

        // No subscription asked for, and the book that arrived anyway was not matched against: with no quote and no
        // bar behind it, the venue has no market to fill against at all.
        Assert.DoesNotContain(h.TradingRuntime.MarketDataService.SubscribedTopics, t => t.Contains("book.deltas", StringComparison.Ordinal));
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
    }

    [Fact]
    public async Task Connecting_publishes_the_starting_balances_under_the_venue_sandbox_account()
    {
        using Harness h = new();

        await h.ConnectAsync();

        Assert.Equal(new AccountId("BINANCE-SANDBOX"), h.Client.AccountId);
        Assert.True(h.Client.IsConnected);
        Assert.Equal(100_000m, h.Total(Currencies.USDT));
        Assert.Equal(1m, h.Total(Currencies.BTC));
    }

    [Fact]
    public async Task A_market_buy_fills_at_the_ask_of_the_latest_quote_and_moves_both_balances()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);

        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(0.5m));
        h.Strategy.Submit(order);

        OrderFilled fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(30_000.00m, fill.LastPx.Value);
        Assert.Equal(0.5m, fill.LastQty.Value);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
        Assert.Equal(new AccountId("BINANCE-SANDBOX"), fill.AccountId);
        Assert.Equal(100_000m - 15_000m, h.Total(Currencies.USDT));
        Assert.Equal(1.5m, h.Total(Currencies.BTC));
    }

    [Fact]
    public async Task A_market_sell_fills_at_the_bid()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);

        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Sell, h.Instrument.MakeQuantity(1m));
        h.Strategy.Submit(order);

        OrderFilled fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(29_999.00m, fill.LastPx.Value);
        Assert.Equal(100_000m + 29_999m, h.Total(Currencies.USDT));
        Assert.Equal(0m, h.Total(Currencies.BTC));
    }

    [Fact]
    public async Task A_resting_limit_buy_stays_open_until_a_later_quote_crosses_its_price()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);
        LimitOrder order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1m), h.Instrument.MakePrice(29_500.00m));
        h.Strategy.Submit(order);

        h.Quote(29_600.00m, 29_601.00m, 2);
        OrderStatus afterNearMiss = order.Status;
        h.Quote(29_499.00m, 29_500.00m, 3);

        Assert.Equal(OrderStatus.Accepted, afterNearMiss);
        Assert.Equal(OrderStatus.Filled, order.Status);
        OrderFilled fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(29_500.00m, fill.LastPx.Value);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
        Assert.Equal(100_000m - 29_500m, h.Total(Currencies.USDT));
    }

    [Fact]
    public async Task An_order_larger_than_the_cash_balance_is_rejected_and_balances_do_not_move()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);

        MarketOrder order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(10m));
        h.Strategy.Submit(order);

        Assert.Contains(order.Status, new[] { OrderStatus.Rejected, OrderStatus.Denied });
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(100_000m, h.Total(Currencies.USDT));
        Assert.Equal(1m, h.Total(Currencies.BTC));
    }

    [Fact]
    public async Task Cancelling_a_resting_order_produces_a_cancel_event_and_removes_it_from_the_venue()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);
        LimitOrder order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1m), h.Instrument.MakePrice(29_000.00m));
        h.Strategy.Submit(order);
        int openBefore = h.Client.Exchange.OpenOrderCount;

        await h.Client.CancelOrderAsync(new Core.Model.Commands.CancelOrder(h.TradingRuntime.ModuleHostId, h.Strategy.StrategyId, h.Instrument.Id, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp), CancellationToken.None);

        Assert.Equal(1, openBefore);
        Assert.Equal(0, h.Client.Exchange.OpenOrderCount);
        Assert.Equal(OrderStatus.Canceled, order.Status);
    }

    [Fact]
    public async Task Quotes_received_after_disconnect_no_longer_fill_orders()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);
        LimitOrder order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1m), h.Instrument.MakePrice(29_500.00m));
        h.Strategy.Submit(order);

        await h.Client.DisconnectAsync(CancellationToken.None);
        h.Quote(29_000.00m, 29_001.00m, 2);

        Assert.False(h.Client.IsConnected);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public async Task Instruments_published_on_the_bus_after_connecting_become_tradable()
    {
        using Harness h = new();
        await h.ConnectAsync();
        CurrencyPair late = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("ETHUSDT"), new Venue("BINANCE")),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.ETH,
            PricePrecision = 2,
            SizePrecision = 4,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.0001m, 4),
        });

        h.TradingRuntime.MarketDataService.OnInstrument(late);

        Assert.Contains(late.Id, h.Client.Exchange.Instruments.Keys);
    }

    [Fact]
    public async Task Mass_status_lists_resting_orders_so_a_restarted_node_can_reconcile()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);
        LimitOrder order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Sell, h.Instrument.MakeQuantity(0.25m), h.Instrument.MakePrice(31_000.00m));
        h.Strategy.Submit(order);

        ExecutionMassStatus? status = await h.Client.GenerateMassStatusAsync(null, CancellationToken.None);

        Assert.NotNull(status);
        OrderStatusReport report = Assert.Single(status.OrderReports);
        Assert.Equal(order.ClientOrderId, report.ClientOrderId);
        Assert.Equal(OrderSide.Sell, report.OrderSide);
        Assert.Equal(0.25m, report.Quantity.Value);
        Assert.Equal(31_000.00m, report.Price!.Value.Value);
        Assert.Empty(status.PositionReports);
    }

    [Fact]
    public async Task Mass_status_is_reported_under_the_sandbox_account_and_client()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(29_999.00m, 30_000.00m, 1);
        h.Strategy.Submit(h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Sell, h.Instrument.MakeQuantity(0.25m), h.Instrument.MakePrice(31_000.00m)));

        ExecutionMassStatus? status = await h.Client.GenerateMassStatusAsync(null, CancellationToken.None);

        Assert.NotNull(status);
        Assert.Equal(h.Client.AccountId, status.AccountId);
        Assert.Equal(h.Client.ClientId, status.ClientId);
        Assert.All(status.OrderReports, r => Assert.Equal(h.Client.AccountId, r.AccountId));
    }

    [Fact]
    public void The_factory_is_registered_as_SANDBOX_and_builds_a_client_for_the_configured_venue()
    {
        using TradingRuntime tradingRuntime = new(new TradingRuntimeConfig(), new TestClock(_t0));
        SandboxExecutionClientFactory factory = new();

        Core.Adapters.IExecutionClient client = factory.Create(new ClientId("BYBIT-SANDBOX"), new SandboxExecutionClientConfig { Venue = "BYBIT", AccountType = AccountType.Margin, OmsType = OmsType.Hedging }, tradingRuntime.Services);

        Assert.Equal("SANDBOX", factory.Name);
        Assert.Equal(typeof(SandboxExecutionClientConfig), factory.ConfigType);
        Assert.Equal(new Venue("BYBIT"), client.Venue);
        Assert.Equal(new AccountId("BYBIT-SANDBOX"), client.AccountId);
        Assert.Equal(AccountType.Margin, client.AccountType);
        Assert.Equal(OmsType.Hedging, client.OmsType);
    }

    [Fact]
    public async Task Repeated_instrument_publication_preserves_a_resting_order_and_its_queue()
    {
        using Harness h = new();
        await h.ConnectAsync();
        h.Quote(99m, 100m, 1);
        var order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1), h.Instrument.MakePrice(95m));
        h.Strategy.Submit(order);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        h.TradingRuntime.MarketDataService.OnInstrument(TestInstruments.BtcUsdt());
        Assert.Equal(1, h.Client.Exchange.OpenOrderCount);
        h.Quote(94m, 95m, 2);
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clearing_and_the_portfolio_use_the_client_leverage_or_the_legacy_default(bool specified)
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["10000 USDT"],
            DefaultLeverage = 2m, Leverage = specified ? 5m : null,
        });
        await h.ConnectAsync();
        h.Quote(29999m, 30000m, 1);
        var order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1m));
        h.Strategy.Submit(order);
        var account = Assert.IsType<MarginAccount>(h.TradingRuntime.Cache.Account(h.Client.AccountId));
        Assert.Equal(specified ? 5m : 2m, account.DefaultLeverage);
        Assert.Equal(specified ? OrderStatus.Filled : OrderStatus.Denied, order.Status);
    }

    [Fact]
    public async Task Funding_is_applied_once_per_published_update_only_while_connected()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["10000 USDT"],
        });
        var swap = new CryptoPerpetual(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT, SettlementCurrency = Currencies.USDT,
            PricePrecision = 2, PriceIncrement = new Price(.01m, 2), SizePrecision = 3, SizeIncrement = new Quantity(.001m, 3),
            MakerFee = 0m, TakerFee = 0m,
        });
        h.TradingRuntime.Cache.AddInstrument(swap);
        await h.ConnectAsync();
        await h.ConnectAsync();
        h.Client.Exchange.RestorePosition(swap.Id, 1m, 100m);
        void Publish(int seconds)
        {
            var when = _t0.Add(TimeSpan.FromSeconds(seconds));
            h.Clock.SetTime(when);
            h.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(swap, 99m, 101m, when));
            h.TradingRuntime.MarketDataService.OnData(new FundingRateUpdate(swap.Id, .01m, null, when, when));
        }
        Publish(1);
        Assert.Single(h.Client.Exchange.FundingPayments);
        const decimal afterFunding = 10000m - (99m * .01m); // The venue values a quote at the bid.
        Assert.Equal(afterFunding, h.Total(Currencies.USDT));
        await h.Client.DisconnectAsync(CancellationToken.None);
        Publish(2);
        Assert.Single(h.Client.Exchange.FundingPayments);
        Assert.Equal(afterFunding, h.Total(Currencies.USDT));
    }

    [Fact]
    public async Task A_failed_restore_is_unpublished_and_retry_recovers_the_whole_venue_once()
    {
        var btc = TestInstruments.BtcUsdt();
        var eth = TestInstruments.Spot("BINANCE", "ETHUSDT");
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["100000 USDT"],
            Restore = new SandboxRestoreConfig
            {
                Positions = [new() { MarketKey = btc.Id.Value, Side = PositionSide.Long, Quantity = .3m, AvgPx = 99m }],
                Orders = [new() { MarketKey = eth.Id.Value, ClientOrderId = "O-ETH", Side = OrderSide.Buy,
                    Type = OrderType.Limit, Price = 23m, Quantity = .5m }],
            },
        });
        var topics = h.TradingRuntime.MessageBus.Topics.Order().ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(h.ConnectAsync);
        Assert.False(h.Client.IsConnected);
        Assert.Equal(0m, h.Client.Exchange.NetPosition(btc.Id));
        Assert.Equal(topics, h.TradingRuntime.MessageBus.Topics.Order());
        h.TradingRuntime.Cache.AddInstrument(eth);
        await h.ConnectAsync();
        Assert.Equal(.3m, h.Client.Exchange.NetPosition(btc.Id));
        ExecutionMassStatus restored = (await h.Client.GenerateMassStatusAsync(null, CancellationToken.None))!;
        Assert.Single(restored.FillReports);
        Assert.Equal(2, restored.OrderReports.Count);
        Assert.Equal("V-1", Assert.Single(restored.OrderReports, r => r.MarketKey == eth.Id).VenueOrderId.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Venue_and_reconciliation_share_the_restored_lot_quantity(bool shortPosition)
    {
        var btc = TestInstruments.BtcUsdt();
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["100000 USDT"],
            Restore = new SandboxRestoreConfig
            {
                Positions = [new() { MarketKey = btc.Id.Value, Side = shortPosition ? PositionSide.Short : PositionSide.Long,
                    Quantity = .100005m, AvgPx = 99m }],
            },
        });
        await h.ConnectAsync();
        var mass = (await h.Client.GenerateMassStatusAsync(null, CancellationToken.None))!;
        decimal quantity = Assert.Single(mass.FillReports).LastQty.Value;
        Assert.Equal(.1m, quantity);
        Assert.Equal(shortPosition ? -quantity : quantity, h.Client.Exchange.NetPosition(btc.Id));
    }

    [Fact]
    public async Task Latency_fills_on_the_clock_before_the_next_market_publication()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], Latency = TimeSpan.FromMilliseconds(100),
        });
        await h.ConnectAsync();
        h.Quote(29999m, 30000m, 1);
        var order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(.5m));
        h.Strategy.Submit(order);
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
        UnixNanos due = h.Clock.Timestamp.Add(TimeSpan.FromMilliseconds(100));
        var pending = h.Clock.AdvanceTime(_t0.Add(TimeSpan.FromSeconds(2)), setTime: false);
        foreach (var timer in pending)
        {
            h.Clock.SetTime(timer.Event.EventTime);
            timer.Handle();
        }
        Assert.Equal(OrderStatus.Filled, order.Status);
        OrderFilled fill = Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Assert.Equal(due, fill.EventTime);
        Assert.Equal(30000m, fill.LastPx.Value);
        Assert.Null(h.Client.Exchange.NextDueTime);
        h.Quote(30999m, 31000m, 60);
        Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
    }

    [Fact]
    public async Task A_delayed_clock_callback_preserves_each_command_due_time()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], Latency = TimeSpan.FromMilliseconds(100),
        });
        await h.ConnectAsync();
        h.Quote(29999m, 30000m, 1);
        UnixNanos start = h.Clock.Timestamp;
        void Submit() => h.Strategy.Submit(h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(.1m)));
        Submit();
        h.Clock.SetTime(start.Add(TimeSpan.FromMilliseconds(50)));
        Submit();
        foreach (var timer in h.Clock.AdvanceTime(start.Add(TimeSpan.FromSeconds(1))))
        {
            timer.Handle();
        }
        var expected = new[] { start.Add(TimeSpan.FromMilliseconds(100)), start.Add(TimeSpan.FromMilliseconds(150)) };
        Assert.Equal(expected, h.Strategy.OrderEvents.OfType<OrderFilled>().Select(e => e.EventTime));
        Assert.Null(h.Client.Exchange.NextDueTime);
    }

    [Fact]
    public async Task A_latency_timer_cancels_resting_orders_without_a_second_tick()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], Latency = TimeSpan.FromMilliseconds(100),
        });
        await h.ConnectAsync();
        h.Quote(29999m, 30000m, 1);
        var order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1), h.Instrument.MakePrice(29000m));
        h.Strategy.Submit(order);
        void Fire()
        {
            foreach (var timer in h.Clock.AdvanceTime(h.Clock.Timestamp.Add(TimeSpan.FromMilliseconds(100))))
            {
                timer.Handle();
            }
        }
        Fire();
        Assert.Equal(OrderStatus.Accepted, order.Status);
        await h.Client.CancelOrderAsync(new CancelOrder(h.TradingRuntime.ModuleHostId, h.Strategy.StrategyId, h.Instrument.Id,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp), CancellationToken.None);
        Fire();
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Null(h.Client.Exchange.NextDueTime);
    }

    [Fact]
    public async Task Disconnect_invalidates_a_dispatched_but_unhandled_latency_timer()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], Latency = TimeSpan.FromMilliseconds(100),
        });
        await h.ConnectAsync();
        h.Quote(29999m, 30000m, 1);
        h.Strategy.Submit(h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(.5m)));
        var callbacks = h.Clock.AdvanceTime(h.Clock.Timestamp.Add(TimeSpan.FromMilliseconds(100)));
        Assert.NotEmpty(callbacks);
        await h.Client.DisconnectAsync(CancellationToken.None);
        foreach (var timer in callbacks) { timer.Handle(); }
        Assert.Empty(h.Strategy.OrderEvents.OfType<OrderFilled>());
    }

    [Theory]
    [InlineData("post-only")]
    [InlineData("self")]
    [InlineData("absent")]
    public async Task Issue4916_Validate_order_links_and_post_only_before_adopting_any_order(string fault)
    {
        var key = TestInstruments.BtcUsdt().Id.Value;
        SandboxRestoredOrder first = new()
        {
            MarketKey = key, ClientOrderId = "O-A", Side = OrderSide.Buy, Price = 90,
            Type = OrderType.Limit, Quantity = 1, LinkedOrderIds = ["O-B"],
        };
        var second = first with { ClientOrderId = "O-B", Price = 89, LinkedOrderIds = ["O-A"] };
        Harness Build(SandboxRestoredOrder tail) => new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["10000 USDT"],
            Restore = new SandboxRestoreConfig { Orders = [first, tail] },
        });
        using Harness valid = Build(second);
        await valid.ConnectAsync();
        var state = await valid.Client.GenerateMassStatusAsync(null, default);
        Assert.Equal(2, state!.OrderReports.Count);
        var coordinator = valid.TradingRuntime.OrderCoordinator;
        coordinator.RegisterExternalOrderClaims(valid.Strategy.StrategyId, [valid.Instrument.Id]);
        coordinator.ReconcileMassStatus(state);
        valid.Quote(99m, 100m, 1);
        Assert.Equal(2, valid.Client.Exchange.OpenOrderCount);
        // Only O-A can trade at this ask. O-B must leave the book through the restored link.
        valid.Quote(89.49m, 89.50m, 2);
        Assert.Equal("O-A", Assert.Single(valid.Strategy.OrderEvents.OfType<OrderFilled>()).ClientOrderId.Value);
        Assert.Equal("O-B", Assert.Single(valid.Strategy.OrderEvents.OfType<OrderCanceled>()).ClientOrderId.Value);
        Assert.Equal(0, valid.Client.Exchange.OpenOrderCount);
        Assert.Empty(valid.TradingRuntime.Cache.OrdersOpen());

        using Harness invalid = Build(fault switch
        {
            "post-only" => second with { Type = OrderType.StopMarket, Price = null, TriggerPrice = 120, PostOnly = true },
            "self" => second with { LinkedOrderIds = ["O-B"] },
            _ => second with { LinkedOrderIds = ["O-C"] },
        });
        await Assert.ThrowsAsync<InvalidOperationException>(invalid.ConnectAsync);
        Assert.False(invalid.Client.IsConnected);
        Assert.Empty(invalid.TradingRuntime.Cache.OrdersOpen());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3008_First_buy_can_use_an_existing_quote_without_waiting_for_new_depth(bool useBook)
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], MatchAgainstBook = useBook,
        });
        h.Quote(29999m, 30000m, 1);
        await h.ConnectAsync();
        Assert.Equal(MatchingAgainst.Quotes, Assert.Single(h.Client.Matching()).Against);
        h.Strategy.Submit(h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(.1m)));
        Assert.Equal(30000m, Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>()).LastPx.Value);
    }

    private sealed class DepthSubscriptionProbe(Venue venue, TradingRuntimeServices services)
        : DataClientBase(new ClientId("DEPTH-PROBE"), venue, services)
    {
        public List<(MarketKey Market, bool Subscribe)> Calls { get; } = [];

        public override Task SubscribeAsync(SubscribeCommand command, CancellationToken ct)
        {
            if (command is SubscribeOrderBookDeltas depth) { Calls.Add((depth.MarketKey, true)); }
            return Task.CompletedTask;
        }

        public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
        {
            if (command is UnsubscribeOrderBookDeltas depth) { Calls.Add((depth.MarketKey, false)); }
            return Task.CompletedTask;
        }

        public override Task RequestAsync(RequestCommand command, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Issue3190_Detach_releases_one_depth_subscription_and_reconnect_reacquires_it()
    {
        using Harness h = new();
        var service = h.TradingRuntime.MarketDataService;
        var market = h.Instrument.Id;
        var provider = new DepthSubscriptionProbe(market.Venue, h.TradingRuntime.Services);
        service.RegisterClient(provider);
        var other = new SubscribeOrderBookDeltas(market, BookType.L2, 0, null, Guid.NewGuid(), h.Clock.Timestamp);
        bool Watching() => service.SubscribedTopics.Any(t => t.Contains("book.deltas", StringComparison.Ordinal));
        var start = (market, true);
        var stop = (market, false);

        // Only the first owner starts the provider. The second keeps it alive
        // after Paper detaches. The final owner releases the feed exactly once.
        await h.ConnectAsync();
        Assert.True(Watching());
        Assert.True(Assert.Single(h.Client.Matching()).BookRequested);
        Assert.Equal(new[] { start }, provider.Calls);
        service.Execute(other);
        Assert.Equal(new[] { start }, provider.Calls);
        await h.Client.DisconnectAsync(CancellationToken.None);
        Assert.True(Watching());
        Assert.False(Assert.Single(h.Client.Matching()).BookRequested);
        Assert.Equal(new[] { start }, provider.Calls);
        service.Execute(new UnsubscribeOrderBookDeltas(market, null, Guid.NewGuid(), h.Clock.Timestamp));
        Assert.False(Watching());
        Assert.Equal(new[] { start, stop }, provider.Calls);

        await h.ConnectAsync();
        Assert.True(Watching());
        Assert.True(Assert.Single(h.Client.Matching()).BookRequested);
        Assert.Equal(new[] { start, stop, start }, provider.Calls);
        await h.Client.DisconnectAsync(CancellationToken.None);
        Assert.False(Watching());
        Assert.False(Assert.Single(h.Client.Matching()).BookRequested);
        Assert.Equal(new[] { start, stop, start, stop }, provider.Calls);
    }

    [Fact]
    public async Task Issue3346_Timed_display_does_not_delay_or_replenish_paper_depth()
    {
        using Harness h = new();
        await h.ConnectAsync();
        var market = h.Instrument;
        var runtime = h.TradingRuntime;
        int displays = 0;
        runtime.Services.MessageBus.Subscribe(Topics.BookSnapshots(market.Id), _ => displays++);
        runtime.MarketDataService.Execute(new SubscribeOrderBookSnapshots(market.Id, BookType.L2, 5,
            TimeSpan.FromSeconds(5), null, Guid.NewGuid(), h.Clock.Timestamp));
        var at = h.Clock.Timestamp;
        var half = market.MakeQuantity(.5m);
        runtime.MarketDataService.OnData(new OrderBookDepth(market.Id,
            [new BookLevel(market.MakePrice(99m), half)], [new BookLevel(market.MakePrice(100m), half)],
            RecordFlags.Snapshot, 1, at, at));
        Assert.Equal(0, displays);
        void Buy() => h.Strategy.Submit(h.Strategy.Orders.Market(market.Id, OrderSide.Buy, half));
        Buy();
        Assert.Equal(100m, Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>()).LastPx.Value);
        foreach (var timer in h.Clock.AdvanceTime(at.Add(TimeSpan.FromSeconds(5)))) { timer.Handle(); }
        Assert.Equal(1, displays);
        Buy();
        Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3190_Reconnect_cannot_reuse_consumed_depth_or_a_cached_quote(bool depth)
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["100000 USDT"], MatchAgainstBook = depth,
        });
        var id = h.Instrument.Id;
        void Offer(int second)
        {
            if (depth) { h.Book(99m, .5m, 100m, .5m, second); }
            else
            {
                var t = _t0.Add(TimeSpan.FromSeconds(second));
                h.Clock.SetTime(t);
                h.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(h.Instrument, 99m, 100m, t)
                    with { AskSize = h.Instrument.MakeQuantity(.5m) });
            }
        }
        void Buy() => h.Strategy.Submit(h.Strategy.Orders.Market(id, OrderSide.Buy, h.Instrument.MakeQuantity(.5m)));
        await h.ConnectAsync();
        Offer(1);
        Buy();
        Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        await h.Client.DisconnectAsync(CancellationToken.None);
        await h.ConnectAsync();
        Buy();
        Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        Offer(2);
        Buy();
        Assert.Equal(1m, h.Strategy.OrderEvents.OfType<OrderFilled>().Sum(f => f.LastQty.Value));
    }
}
