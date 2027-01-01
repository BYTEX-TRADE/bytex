using System.Globalization;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateHistoryTests
{
    public sealed class BatchTwo
    {
        private static UnixNanos At(long seconds) => UnixNanos.FromSeconds(seconds);
        private static string SpotRow(long open, bool closed, string high = "112") => FormattableString.Invariant(
            $"[\"{open}\",\"650\",\"105\",\"{high}\",\"97\",\"103\",\"2\",\"{closed.ToString().ToLowerInvariant()}\"]");

        [Theory]
        [InlineData(PriceType.Bid)]
        [InlineData(PriceType.Ask)]
        [InlineData(PriceType.Mark)]
        public async Task Issue3904_Trade_history_cannot_be_labeled_as_quote_or_mark_history(PriceType type)
        {
            await using LoopbackServer server = new(new Routes().On("GET", "/api/v4/spot/candlesticks", GatePayloads.SpotCandles).Handle);
            using GateHttp http = new(new GateDataClientConfig { BaseUrlHttp = server.HttpBase });
            var spot = Spot();
            var series = new CandleSeries(spot.Id, new SamplingRule(1, SamplingMethod.Minute, type));
            await Assert.ThrowsAsync<ArgumentException>(() => GateHistory.FetchBarsAsync(http, spot, series, At(FirstOpen), At(FirstOpen), 1, At(FirstOpen + Minute)));
            Assert.Empty(server.Requests);
        }

        [Fact]
        public async Task Issue3970_Explicit_unclosed_spot_row_waits_for_venue_confirmation()
        {
            bool closed = false;
            await using LoopbackServer server = new(new Routes().On("GET", "/api/v4/spot/candlesticks",
                _ => StubResponse.Json("[" + SpotRow(FirstOpen, closed) + "]")).Handle);
            using GateHttp http = new(new GateDataClientConfig { BaseUrlHttp = server.HttpBase });
            var spot = Spot();
            Task<IReadOnlyList<Bar>> Fetch() => GateHistory.FetchBarsAsync(http, spot, CandleSeriesFor(spot), At(FirstOpen), At(FirstOpen), 1, At(FirstOpen + 180));
            Assert.Empty(await Fetch());
            closed = true;
            Assert.Equal(105m, Assert.Single(await Fetch()).Close.Value);
        }

        [Fact]
        public async Task Issue4648_Gate_derivative_series_must_match_its_volume_instrument()
        {
            await using LoopbackServer server = new(new Routes().On("GET", "/api/v4/futures/usdt/candlesticks", GatePayloads.FuturesCandles).Handle);
            using GateHttp http = new(new GateDataClientConfig { ProductType = GateProductType.Futures, BaseUrlHttp = server.HttpBase });
            var foreign = Derivative("ETH_USDT", 3);
            await Assert.ThrowsAsync<ArgumentException>(() => GateHistory.FetchBarsAsync(http, foreign, CandleSeriesFor(Derivative()),
                At(FirstOpen), At(FirstOpen), 1, At(FirstOpen + Minute)));
            Assert.Empty(server.Requests);
        }

        [Fact]
        public async Task Issue4705_No_aligned_open_is_skipped_when_the_page_begins_off_grid()
        {
            long first = FirstOpen + 17;
            long boundary = FirstOpen + (GateVenue.SpotCandleSpan * Minute);
            await using LoopbackServer server = new(new Routes().On("GET", "/api/v4/spot/candlesticks", req =>
            {
                long from = long.Parse(req.Query("from")!, CultureInfo.InvariantCulture);
                long to = long.Parse(req.Query("to")!, CultureInfo.InvariantCulture);
                long[] candidates = [boundary - Minute, boundary, boundary + Minute];
                return StubResponse.Json("[" + string.Join(",", candidates.Where(t => t >= from && t <= to).Select(t => SpotRow(t, true))) + "]");
            }).Handle);
            using GateHttp http = new(new GateDataClientConfig { BaseUrlHttp = server.HttpBase });
            var spot = Spot();
            var result = await GateHistory.FetchBarsAsync(http, spot, CandleSeriesFor(spot), At(first), At(boundary + 120), null, At(boundary + 240));
            Assert.Equal(new[] { boundary, boundary + Minute, boundary + 2 * Minute }, result.Select(b => b.EventTime.ToSeconds()));
        }

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue5300_Inverted_history_row_cannot_survive_beside_a_valid_bar(GateProductType product)
        {
            var instrument = product == GateProductType.Spot ? Spot() : Derivative();
            string path = product == GateProductType.Spot ? "/api/v4/spot/candlesticks" : "/api/v4/futures/usdt/candlesticks";
            string json = product == GateProductType.Spot ? "[" + SpotRow(FirstOpen, true, "90") + "," + SpotRow(FirstOpen+60, true) + "]"
                : $$"""[{"t":{{FirstOpen}},"o":"103","h":"90","l":"97","c":"105","v":2},{"t":{{FirstOpen+60}},"o":"103","h":"112","l":"97","c":"105","v":2}]""";
            await using LoopbackServer server = new(new Routes().On("GET", path, json).Handle);
            using GateHttp http = new(new GateDataClientConfig { ProductType = product, BaseUrlHttp = server.HttpBase });
            var result = await GateHistory.FetchBarsAsync(http, instrument, CandleSeriesFor(instrument), At(FirstOpen), At(FirstOpen+60), null, At(FirstOpen+180));
            Assert.Equal(At(FirstOpen + 120), Assert.Single(result).EventTime);
        }

        [Fact]
        public async Task Issue5594_Upper_bound_allows_full_derivative_candle_to_be_read()
        {
            var contract = Derivative();
            await using LoopbackServer server = new(new Routes().On("GET", "/api/v4/futures/usdt/candlesticks", req =>
            {
                long to = long.Parse(req.Query("to")!, CultureInfo.InvariantCulture);
                int volume = to >= FirstOpen + Minute ? 50 : 2;
                return StubResponse.Json($$"""[{"t":{{FirstOpen}},"o":"100","h":"110","l":"90","c":"102","v":{{volume}}}]""");
            }).Handle);
            using GateHttp http = new(new GateDataClientConfig { ProductType = GateProductType.Futures, BaseUrlHttp = server.HttpBase });
            var result = await GateHistory.FetchBarsAsync(http, contract, CandleSeriesFor(contract), At(FirstOpen), At(FirstOpen), null, At(FirstOpen+120));
            Assert.Equal(.005m, Assert.Single(result).Volume.Value);
        }
    }
}
