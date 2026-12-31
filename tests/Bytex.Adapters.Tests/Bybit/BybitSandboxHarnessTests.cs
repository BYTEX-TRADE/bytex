using System.Globalization;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Live.Sandbox;

namespace Bytex.Adapters.Tests.Bybit;

// Offline verification of the Bybit V5 spot public feed paired with local Sandbox cash execution:
// comma-decimal culture invariance, V5 error code surfacing, and exact simulated fill accounting.
public sealed class BybitSandboxHarnessTests
{
    private static readonly MarketKey SpotBtcUsdt = MarketKey.Parse("bx-market:v2/BYBIT/BTCUSDT");

    [Fact]
    public async Task Bybit_spot_instrument_and_public_stream_parse_identically_under_comma_decimal_culture()
    {
        (Instrument invariantInst, QuoteTick invariantQuote, TradeTick invariantTrade) = await ReadSpotSnapshotAndTradeAsync(useCommaCulture: false);
        (Instrument commaInst, QuoteTick commaQuote, TradeTick commaTrade) = await ReadSpotSnapshotAndTradeAsync(useCommaCulture: true);

        Assert.Equal(SpotBtcUsdt, invariantInst.Id);
        Assert.Equal(invariantInst.PriceIncrement, commaInst.PriceIncrement);
        Assert.Equal(invariantInst.SizeIncrement, commaInst.SizeIncrement);
        Assert.Equal(invariantInst.MinQuantity, commaInst.MinQuantity);
        Assert.Equal(0.01m, commaInst.PriceIncrement.Value);
        Assert.Equal(0.000001m, commaInst.SizeIncrement.Value);

        Assert.Equal(95_123.45m, commaQuote.Bid.Value);
        Assert.Equal(95_124.55m, commaQuote.Ask.Value);
        Assert.Equal(1.250000m, commaQuote.BidSize.Value);
        Assert.Equal(0.875000m, commaQuote.AskSize.Value);
        Assert.Equal(invariantQuote.Bid, commaQuote.Bid);
        Assert.Equal(invariantQuote.Ask, commaQuote.Ask);

        Assert.Equal(95_124.15m, commaTrade.Price.Value);
        Assert.Equal(0.012500m, commaTrade.Size.Value);
        Assert.Equal(AggressorSide.Buyer, commaTrade.Aggressor);
        Assert.Equal(invariantTrade.Price, commaTrade.Price);
        Assert.Equal(invariantTrade.Size, commaTrade.Size);
    }

    [Theory]
    [InlineData(10006, "Too many visits. Exceeded the API Rate Limit.")]
    [InlineData(10002, "invalid request, please check your server timestamp or recv_window param")]
    [InlineData(10009, "Access denied for restricted jurisdiction")]
    public async Task Bybit_v5_error_envelopes_surface_exact_retcode_and_message(int code, string message)
    {
        Routes routes = new Routes()
            .On("GET", "/v5/market/instruments-info", BybitPayloads.Error(code, message));
        await using LoopbackServer server = new(routes.Handle);
        using BybitHttp http = new(new BybitDataClientConfig
        {
            ProductType = BybitProductType.Spot,
            BaseUrlHttp = server.HttpBase,
        });

        BybitApiException error = await Assert.ThrowsAsync<BybitApiException>(
            () => http.GetPublicAsync("/v5/market/instruments-info", new Dictionary<string, string> { ["category"] = "spot" }));

        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.RetMsg);
        Assert.Contains(code.ToString(CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loading_an_unlisted_single_symbol_handles_bybit_10001_cleanly()
    {
        Routes routes = new Routes()
            .On("GET", "/v5/market/instruments-info", BybitPayloads.Error(BybitVenue.ErrorParamsInvalid, "params error: symbol invalid"));
        await using LoopbackServer server = new(routes.Handle);
        using BybitHttp http = new(new BybitDataClientConfig
        {
            ProductType = BybitProductType.Spot,
            BaseUrlHttp = server.HttpBase,
        });

        BybitInstrumentProvider provider = new(http, BybitProductType.Spot);
        MarketKey unknown = MarketKey.Parse("bx-market:v2/BYBIT/NOPEUSDT");
        await provider.LoadAsync(unknown, CancellationToken.None);

        Assert.Null(provider.Find(unknown));
    }

    [Fact]
    public async Task Bybit_spot_quote_drives_local_sandbox_cash_fill_with_exact_decimal_balances()
    {
        Routes routes = new Routes()
            .On("GET", "/v5/market/instruments-info", BybitPayloads.SpotInstruments);
        await using LoopbackServer server = new(routes.Handle);

        TestClock clock = new(UnixNanos.FromSeconds(1_735_689_600));
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);

        BybitDataClient dataClient = new(new ClientId("BYBIT"), new BybitDataClientConfig
        {
            ProductType = BybitProductType.Spot,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadIds = [SpotBtcUsdt] },
        }, runtime.Services);

        SandboxExecutionClient sandboxClient = new(new ClientId("BYBIT-SANDBOX"), new SandboxExecutionClientConfig
        {
            Venue = "BYBIT",
            AccountType = AccountType.Cash,
            StartingBalances = ["100000 USDT", "1 BTC"],
            MatchAgainstBook = false,
        }, runtime.Services);

        try
        {
            runtime.AddDataClient(dataClient);
            runtime.OrderCoordinator.RegisterClient(sandboxClient);

            FillRecorderStrategy strategy = new(SpotBtcUsdt);
            runtime.ModuleHost.AddStrategy(strategy);
            runtime.Start();

            await dataClient.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            WsSession ws = await server.NextSessionAsync();
            Assert.Equal("/v5/public/spot", ws.Path);

            await sandboxClient.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);

            Instrument? instrument = runtime.Cache.Instrument(SpotBtcUsdt);
            Assert.NotNull(instrument);

            // Subscribe and push a Bybit V5 spot top-of-book snapshot under a hostile comma culture.
            OrderFilled fill;
            using (new CommaDecimalCulture())
            {
                await ws.SendTextAsync("""
                    {"topic":"orderbook.1.BTCUSDT","type":"snapshot","ts":1735689601000,"data":{"s":"BTCUSDT","b":[["95000.00","2.500000"]],"a":[["95000.50","1.500000"]],"u":1,"seq":10}}
                    """);

                QuoteTick receivedQuote = await strategy.FirstQuote.WaitAsync(Wait.Timeout);
                Assert.Equal(95_000.00m, receivedQuote.Bid.Value);
                Assert.Equal(95_000.50m, receivedQuote.Ask.Value);

                strategy.Buy(instrument!.MakeQuantity(0.01m));
                fill = await strategy.FirstFill.WaitAsync(Wait.Timeout);
            }

            Assert.Equal(SpotBtcUsdt, fill.MarketKey);
            Assert.Equal(OrderSide.Buy, fill.OrderSide);
            Assert.Equal(0.01m, fill.LastQty.Value);
            Assert.Equal(95_000.50m, fill.LastPx.Value);

            decimal expectedNotional = 0.01m * 95_000.50m;
            decimal expectedCommission = fill.Commission.Amount;
            Account? account = runtime.Cache.AccountForVenue(BybitVenue.Venue);
            Assert.NotNull(account);
            Assert.Equal(1.01m, account!.Balance(Currencies.BTC)!.Total.Amount);
            Assert.Equal(100_000m - expectedNotional - expectedCommission, account.Balance(Currencies.USDT)!.Total.Amount);

            await dataClient.DisconnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            await sandboxClient.DisconnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
        }
        finally
        {
            dataClient.Dispose();
            sandboxClient.Dispose();
        }
    }

    private static async Task<(Instrument Instrument, QuoteTick Quote, TradeTick Trade)> ReadSpotSnapshotAndTradeAsync(bool useCommaCulture)
    {
        Routes routes = new Routes()
            .On("GET", "/v5/market/instruments-info", BybitPayloads.SpotInstruments);
        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime tradingRuntime = new();
        BybitDataClient client = new(new ClientId("BYBIT"), new BybitDataClientConfig
        {
            ProductType = BybitProductType.Spot,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadIds = [SpotBtcUsdt] },
        }, tradingRuntime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);

        IDisposable? cultureScope = useCommaCulture ? new CommaDecimalCulture() : null;
        try
        {
            await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            WsSession session = await server.NextSessionAsync();

            Instrument instrument = Assert.Single(client.Instruments.GetAll());

            await client.SubscribeAsync(Commands.Quotes(SpotBtcUsdt), CancellationToken.None).WaitAsync(Wait.Timeout);
            _ = await session.ReceiveTextAsync();
            await client.SubscribeAsync(Commands.Trades(SpotBtcUsdt), CancellationToken.None).WaitAsync(Wait.Timeout);
            _ = await session.ReceiveTextAsync();

            await session.SendTextAsync("""
                {"topic":"orderbook.1.BTCUSDT","type":"snapshot","ts":1735689601000,"data":{"s":"BTCUSDT","b":[["95123.45","1.250000"]],"a":[["95124.55","0.875000"]],"u":1,"seq":1}}
                """);
            QuoteTick quote = Assert.IsType<QuoteTick>(await sink.NextDataAsync());

            await session.SendTextAsync("""
                {"topic":"publicTrade.BTCUSDT","type":"snapshot","ts":1735689602000,"data":[{"T":1735689602000,"s":"BTCUSDT","S":"Buy","v":"0.012500","p":"95124.15","L":"PlusTick","i":"tr-1","BT":false}]}
                """);
            TradeTick trade = Assert.IsType<TradeTick>(await sink.NextDataAsync());

            return (instrument, quote, trade);
        }
        finally
        {
            cultureScope?.Dispose();
            client.Dispose();
        }
    }

    private sealed class FillRecorderStrategy : Strategy
    {
        private readonly MarketKey _marketKey;
        private readonly TaskCompletionSource<QuoteTick> _firstQuote = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<OrderFilled> _firstFill = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FillRecorderStrategy(MarketKey marketKey)
            : base(new StrategyConfig { StrategyId = new StrategyId("BybitSandboxProbe-001") })
        {
            _marketKey = marketKey;
        }

        public Task<QuoteTick> FirstQuote => _firstQuote.Task;

        public Task<OrderFilled> FirstFill => _firstFill.Task;

        protected override void OnStart() => SubscribeQuoteTicks(_marketKey);

        protected override void OnQuoteTick(QuoteTick tick) => _firstQuote.TrySetResult(tick);

        public void Buy(Quantity quantity) => SubmitOrder(OrderFactory.Market(_marketKey, OrderSide.Buy, quantity));

        protected override void OnOrderFilled(OrderFilled e) => _firstFill.TrySetResult(e);
    }
}
