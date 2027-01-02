using System.Globalization;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenHistoryTests
{
    public sealed class BatchTwo
    {
        private static string Ohlc(params (long At, decimal Open, decimal High, decimal Low, decimal Close)[] rows) =>
            KrakenPayloads.Envelope(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["XXBTZUSD"] = rows.Select(r => new object[] { r.At, r.Open, r.High, r.Low, r.Close, r.Close, 3, 1 }),
                ["last"] = rows.Length > 1 ? rows[^2].At : 0,
            }));

        [Fact]
        public async Task Issue3846_Spot_and_futures_cannot_return_trade_prices_for_a_mark_request()
        {
            await using LoopbackServer server = new(new Routes().On("GET", "/0/public/OHLC", KrakenPayloads.Ohlc).Handle);
            using KrakenHttp http = SpotHttp(server);
            foreach (var type in new[] { PriceType.Mark, PriceType.Ask, PriceType.Bid })
            {
                var series = new CandleSeries(_spotBars.MarketKey, new SamplingRule(1, SamplingMethod.Hour, type));
                await Assert.ThrowsAsync<ArgumentException>(() => KrakenHistory.FetchBarsAsync(http, Spot(), series, null, null, null, _spotNow));
            }
            Assert.Empty(server.Requests);
        }

        [Fact]
        public async Task Issue4557_Even_a_clock_past_close_cannot_commit_the_venues_last_row()
        {
            int call = 0;
            await using LoopbackServer server = new(new Routes().On("GET", "/0/public/OHLC", _ => StubResponse.Json(++call == 1
                ? Ohlc((3600,100,110,95,101), (7200,101,110,97,102))
                : Ohlc((3600,100,110,95,101), (7200,101,115,97,114), (10800,114,115,110,114)))) .Handle);
            using KrakenHttp http = SpotHttp(server);
            Task<IReadOnlyList<Bar>> Fetch() => KrakenHistory.FetchBarsAsync(http, Spot(), _spotBars, null, null, null, UnixNanos.FromSeconds(20000));
            Assert.Equal(101m, Assert.Single(await Fetch()).Close.Value);
            Assert.Equal(new[] {101m, 114m}, (await Fetch()).Select(b => b.Close.Value));
        }

        [Fact]
        public async Task Issue5298_An_inverted_committed_candle_is_dropped_from_spot_history()
        {
            await using LoopbackServer server = new(new Routes().On("GET", "/0/public/OHLC",
                Ohlc((3600,100,90,95,99),(7200,99,110,95,106),(10800,106,108,103,105))).Handle);
            using KrakenHttp http = SpotHttp(server);
            var bars = await KrakenHistory.FetchBarsAsync(http, Spot(), _spotBars, null, null, null, UnixNanos.FromSeconds(12000));
            Assert.Equal(106m, Assert.Single(bars).Close.Value);
        }
    }
}
