using System.Globalization;
using Bytex.Adapters.Databento;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Databento;

public sealed partial class DatabentoDataClientTests
{
    public sealed class BatchTwo
    {
        private const long Open = 1_690_000_000_000_000_000;
        private static readonly CandleSeries Series = new(_instrument, new SamplingRule(1, SamplingMethod.Second, PriceType.Last));
        private const string BarHeader = "ts_event,open,high,low,close,volume\n";
        private static string GoodBar(long nanos) => FormattableString.Invariant($"{nanos},2000000000,4000000000,1000000000,3000000000,5\n");
        private static LoopbackServer Server(string csv) => new(new Routes().On("POST", "/v0/timeseries.get_range", csv).Handle);

        [Fact]
        public async Task Issue3358_Routed_bar_is_delivered_to_the_original_requester()
        {
            await using var server = Server(BarHeader + GoodBar(Open));
            var (owner, client) = Client(server);
            using var runtime = owner;
            try
            {
                var service = runtime.TradingRuntime.MarketDataService;
                service.RegisterClient(client);
                RuntimeModuleId requester = new("data-requester");
                TaskCompletionSource<DataResponse> reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
                runtime.TradingRuntime.MessageBus.Subscribe(Topics.DataResponses(requester), value => reply.TrySetResult((DataResponse)value));
                var request = new RequestBars(Series, new UnixNanos(Open), new UnixNanos(Open + UnixNanos.NanosPerSecond), 1, client.ClientId,
                    Guid.NewGuid(), runtime.Clock.Timestamp) { Requester = requester };
                runtime.TradingRuntime.MessageBus.Send(Endpoints.MarketDataServiceRequest, request);
                DataResponse response = await reply.Task.WaitAsync(Wait.Timeout);
                Assert.Equal(request.CommandId, response.CorrelationId);
                Assert.Null(response.Error);
                Assert.Equal(3m, Assert.IsType<Bar>(Assert.Single(response.Data)).Close.Value);
            }
            finally { client.Dispose(); }
        }

        [Fact]
        public async Task Issue4632_Mismatched_instrument_and_candle_market_stop_before_fetch()
        {
            await using var server = Server(BarHeader + GoodBar(Open));
            var other = new CandleSeries(MarketKey.Parse("bx-market:v2/DATABENTO/NQ"), Series.Spec);
            await Assert.ThrowsAsync<ArgumentException>(() => DatabentoHistory.FetchBarsAsync(Future(), other, "ES", "test",
                new UnixNanos(Open), apiKey: "test-key", baseUrl: server.HttpBase));
            Assert.Empty(server.Requests);
            Assert.Equal(3m, Assert.Single(await DatabentoHistory.FetchBarsAsync(Future(), Series, "ES", "test",
                new UnixNanos(Open), apiKey: "test-key", baseUrl: server.HttpBase)).Close.Value);
        }

        [Fact]
        public async Task Issue4704_Undefined_price_and_timestamp_rows_leave_the_valid_trade_readable()
        {
            await using var server = Server("ts_event,ts_recv,price,size,sequence\n1,2,,3,1\n18446744073709551615,2,1000000000,3,2\n3,4,2000000000,1,3\n");
            var (owner, client) = Client(server);
            using var runtime = owner;
            try
            {
                Assert.Equal(2m, Assert.Single(await client.LoadTradesAsync(_instrument, "ES", new(1), new(5))).Price.Value);
            }
            finally { client.Dispose(); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4717_Empty_windows_do_not_request_vendor_data(bool future)
        {
            await using var server = Server(BarHeader);
            long start = future ? UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow.AddDays(5)).Value : Open;
            var rows = await DatabentoHistory.FetchBarsAsync(Future(), Series, "ES", "test", new(start), new(start + (future ? 1 : -1)),
                apiKey: "test-key", baseUrl: server.HttpBase);
            Assert.Empty(rows);
            Assert.Empty(server.Requests);
        }

        [Fact]
        public async Task Issue5117_Sunday_search_returns_the_last_Friday_bar_with_bounded_requests()
        {
            var end = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 7, 12, 0, 0, TimeSpan.Zero));
            long friday = end.Add(TimeSpan.FromDays(-2)).Value;
            await using LoopbackServer server = new(new Routes().On("POST", "/v0/timeseries.get_range", request =>
            {
                var fields = request.Body.Split('&').Select(v => v.Split('=')).ToDictionary(v => v[0], v => v[1]);
                long first = long.Parse(fields["start"], CultureInfo.InvariantCulture);
                long until = long.Parse(fields["end"], CultureInfo.InvariantCulture);
                return StubResponse.Json(BarHeader + (first <= friday && friday < until ? GoodBar(friday) : ""));
            }).Handle);
            var bars = await DatabentoHistory.FetchBarsAsync(Future(), Series, "ES", "test", end: end, limit: 1,
                apiKey: "test-key", baseUrl: server.HttpBase);
            Assert.Equal(friday + UnixNanos.NanosPerSecond, Assert.Single(bars).EventTime.Value);
            Assert.InRange(server.Requests.Count, 1, 80);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue5140_Duplicate_columns_and_inconsistent_prices_cannot_create_a_bar(bool duplicate)
        {
            string csv = duplicate ? "ts_event,open,high,low,close,volume,high\n1,10,20,5,10,3,20\n"
                : BarHeader + $"{Open},4000000000,1000000000,3000000000,2000000000,1\n";
            await using var server = Server(csv);
            var (owner, client) = Client(server);
            using var runtime = owner;
            try
            {
                if (duplicate) { await Assert.ThrowsAsync<FormatException>(() => client.LoadBarsAsync(Series, "ES", new(1), new(Open + 1))); }
                else { Assert.Empty(await client.LoadBarsAsync(Series, "ES", new(1), new(Open + 1))); }
            }
            finally { client.Dispose(); }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue5165_Zero_trade_size_or_quote_price_does_not_hide_the_valid_row(bool trade)
        {
            string csv = trade ? "ts_event,ts_recv,price,size\n1,2,1000000000,0\n2,3,2000000000,2\n"
                : "ts_event,ts_recv,bid_px_00,ask_px_00,bid_sz_00,ask_sz_00\n1,2,0,2000000000,2,3\n2,3,1000000000,2000000000,2,3\n";
            await using var server = Server(csv);
            var (owner, client) = Client(server);
            using var runtime = owner;
            try
            {
                if (trade) { Assert.Equal(2m, Assert.Single(await client.LoadTradesAsync(_instrument, "ES", new(1), new(4))).Size.Value); }
                else { Assert.Equal(1m, Assert.Single(await client.LoadQuotesAsync(_instrument, "ES", new(1), new(4))).Bid.Value); }
            }
            finally { client.Dispose(); }
        }

        [Theory]
        [InlineData(" ", "raw_symbol")]
        [InlineData("ES", " ")]
        [InlineData("ES", "raw_symbol")]
        public async Task Issue5313_The_form_and_vendor_row_must_be_well_formed(string symbol, string symbolType)
        {
            await using var server = Server("ts_event,ts_recv,price,size\n1,2,1000000000,3,unexpected\n");
            using TestTradingRuntime runtime = new();
            runtime.TradingRuntime.Cache.AddInstrument(Future());
            DatabentoDataClient client = new(new ClientId("DATABENTO"), new DatabentoDataClientConfig
            { ApiKey = "test-key", Dataset = "test", BaseUrl = server.HttpBase, SymbolType = symbolType }, runtime.Services);
            try
            {
                Task Load() => client.LoadTradesAsync(_instrument, symbol, new(1), new(3));
                if (string.IsNullOrWhiteSpace(symbol) || string.IsNullOrWhiteSpace(symbolType))
                {
                    await Assert.ThrowsAsync<ArgumentException>(Load);
                    Assert.Empty(server.Requests);
                }
                else { await Assert.ThrowsAsync<FormatException>(Load); }
            }
            finally { client.Dispose(); }
        }
    }
}
