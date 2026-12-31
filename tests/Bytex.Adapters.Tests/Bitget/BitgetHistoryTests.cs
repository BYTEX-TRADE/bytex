using System.Globalization;
using System.Text;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bitget;

// Why: this venue has two candle endpoints per market and choosing the wrong one answers successfully with nothing.
// Measured on 2026-09-25, on one-minute BTCUSDT candles: market/candles serves up to a thousand rows and answered a
// window thirty days old in full, a window six months old with an EMPTY LIST, and a window a year old with an empty
// list - each time with code 00000. market/history-candles caps at two hundred and answered all three. So the helper
// uses the smaller endpoint, and the stub below behaves the way that endpoint was measured to behave:
//
//   - CLOSED candles only. Asked with an end inside the current minute it stopped at the previous one.
//   - startTime IGNORED. Asked for a year-old window with both ends it returned two hundred rows ENDING at the end
//     and BEGINNING BEFORE THE START; asked with a start alone it returned the newest rows it had.
//   - endTime bounds a candle's OPEN and excludes it. Asked to end exactly on a minute boundary it stopped at the
//     candle before.
//   - oldest first, two hundred to a page.
//
// And the funding endpoint takes no window at all: it pages by page NUMBER, newest first, and reduces a page size
// larger than a hundred SILENTLY - asked for 200 and for 500 it answered a hundred rows and code 00000 both times.
public sealed partial class BitgetHistoryTests
{
    /// <summary>A whole minute boundary, so a bar's open and close are exact.</summary>
    private const long FirstOpenMs = 1_700_000_040_000;

    private const long MinuteMs = 60_000;

    /// <summary>Eight hours, which is the settlement interval of most of this venue's contracts.</summary>
    private const long FundingIntervalMs = 8L * 60L * 60L * 1000L;

    private static readonly CandleSeries _candleSeries = CandleSeries.Parse("bx-candle:v2/BITGET/BTCUSDT-PERP/minute/1/last/provider");
    private static readonly MarketKey _perp = MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT-PERP");

    private static long OpenOf(int i) => FirstOpenMs + (i * MinuteMs);

    private static long FundingAt(int i) => FirstOpenMs + (i * FundingIntervalMs);

    private static Instrument Contract() => new CryptoPerpetual(new InstrumentSpec
    {
        Id = _perp,
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 4,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.0001m, 4),
    });

    /// <summary>
    /// The derivative history-candles endpoint as it was measured: closed candles only, oldest first, a start that is
    /// ignored, at most two hundred rows, and an end that bounds a candle by its CLOSE.
    ///
    /// <para>
    /// The close is the correction, and it cost a bar of every window until somebody counted. This stub read
    /// <c>endTime</c> as excluding only the candle that OPENS on it, which is what the helper above it assumed and
    /// what the comment in both said. Measured against the venue, <c>endTime=2026-09-18T04:00:00.001Z</c> answers
    /// with the candle opening at 03:00 and not the one opening at 04:00 - so the venue returns candles whose close
    /// is at or before the bound, and a recording that says otherwise makes every offline test agree with a helper
    /// that is one bar short.
    /// </para>
    ///
    /// <para>
    /// This is what R12.8 cannot do for itself: a recording is only as true as the day it was taken, and both halves
    /// of a wrong pair pass forever. Only asking the venue settles it.
    /// </para>
    /// </summary>
    private static StubResponse Candles(RecordedRequest request, int barsAtVenue)
    {
        long? end = request.Query("endTime") is { } e ? long.Parse(e, CultureInfo.InvariantCulture) : null;
        int limit = Math.Min(BitgetVenue.HistoryCandlePage, request.Query("limit") is { } l ? int.Parse(l, CultureInfo.InvariantCulture) : 100);

        // The start is deliberately not read. That is the venue's behaviour and the reason the helper does not send
        // one; a stub that honoured it would hide a fetch that depended on it.
        // By CLOSE, as the venue answers: a candle is in when the moment it closed is at or before the bound.
        List<int> page = [.. Enumerable.Range(0, barsAtVenue).Where(i => end is null || OpenOf(i) + MinuteMs <= end).TakeLast(limit)];
        StringBuilder rows = new();
        foreach (int i in page)
        {
            if (rows.Length > 0)
            {
                rows.Append(',');
            }

            // Seven columns, as the derivative endpoint really answers: open time, open, high, low, close, the volume
            // in base currency, and the turnover in quote currency.
            rows.Append(CultureInfo.InvariantCulture, $"[\"{OpenOf(i)}\",\"{100 + i}\",\"{101 + i}\",\"{99 + i}\",\"{100 + i}\",\"{i + 1}\",\"0\"]");
        }

        return StubResponse.Json(BitgetPayloads.Envelope($"[{rows}]"));
    }

    /// <summary>
    /// The funding endpoint as it was measured: newest first, paged by page number from one, and a page size larger
    /// than a hundred reduced without a word.
    /// </summary>
    private static StubResponse Funding(RecordedRequest request, int settlementsAtVenue)
    {
        int size = Math.Min(BitgetVenue.FundingPage, request.Query("pageSize") is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : 20);
        int page = request.Query("pageNo") is { } p ? int.Parse(p, CultureInfo.InvariantCulture) : 1;
        IEnumerable<int> rows = Enumerable.Range(0, settlementsAtVenue).Reverse().Skip((page - 1) * size).Take(size);
        StringBuilder body = new();
        foreach (int i in rows)
        {
            if (body.Length > 0)
            {
                body.Append(',');
            }

            body.Append(CultureInfo.InvariantCulture, $"{{\"symbol\":\"BTCUSDT\",\"fundingRate\":\"0.{i:D4}\",\"fundingTime\":\"{FundingAt(i)}\"}}");
        }

        return StubResponse.Json(BitgetPayloads.Envelope($"[{body}]"));
    }

    private static LoopbackServer Venue(int barsAtVenue = 0, int settlementsAtVenue = 0) => new(new Routes()
        .On("GET", BitgetHistory.FuturesHistoryCandlesPath, r => Candles(r, barsAtVenue))
        .On("GET", BitgetHistory.SpotHistoryCandlesPath, r => Candles(r, barsAtVenue))
        .On("GET", BitgetHistory.FundingHistoryPath, r => Funding(r, settlementsAtVenue))
        .Handle);

    private static BitgetHttp Http(LoopbackServer server, BitgetProductType type = BitgetProductType.UsdtFutures) =>
        new(new BitgetDataClientConfig { ProductType = type, BaseUrlHttp = server.HttpBase });

    [Fact]
    public async Task Start_anchors_a_limit_across_pages()
    {
        await using LoopbackServer server = Venue(barsAtVenue: 420, settlementsAtVenue: 237);
        using BitgetHttp http = Http(server);
        var bars = await BitgetHistory.FetchBarsAsync(http, Contract(), _candleSeries,
            UnixNanos.FromMilliseconds(OpenOf(12) + 1), null, 2, UnixNanos.FromMilliseconds(OpenOf(420)));
        Assert.Equal([OpenOf(13), OpenOf(14)], bars.Select(x => x.EventTime.ToMilliseconds()));
    }

    [Fact]
    public async Task Settlement_limit_keeps_the_anchored_end()
    {
        await using LoopbackServer server = Venue(settlementsAtVenue: 237);
        using BitgetHttp http = Http(server);
        var first = await BitgetHistory.FetchFundingRatesAsync(http, Contract().Id, FundingAt(13), null, 2);
        var last = await BitgetHistory.FetchFundingRatesAsync(http, Contract().Id, null, null, 2);
        Assert.Equal([FundingAt(13), FundingAt(14)], first.Select(x => x.EventTime.ToMilliseconds()));
        Assert.Equal([FundingAt(235), FundingAt(236)], last.Select(x => x.EventTime.ToMilliseconds()));
    }

    [Fact]
    public async Task Short_derivative_pages_can_have_earlier_days()
    {
        const long day = 86_400_000;
        const long epoch = 20_000 * day;
        var days = CandleSeries.Parse("bx-candle:v2/BITGET/BTCUSDT-PERP/day/1/last/provider");
        await using LoopbackServer server = new(new Routes()
            .On("GET", BitgetHistory.FuturesHistoryCandlesPath, r =>
            {
                long end = long.Parse(r.Query("endTime")!, CultureInfo.InvariantCulture);
                var rows = Enumerable.Range(0, 237).Select(i => epoch + (i * day))
                    .Where(t => t + day <= end).TakeLast(90)
                    .Select(t => FormattableString.Invariant($"[{t},100,101,97,99,2,198]"));
                return StubResponse.Json(BitgetPayloads.Envelope($"[{string.Join(",", rows)}]"));
            }).Handle);
        using BitgetHttp http = Http(server);
        var bars = await BitgetHistory.FetchBarsAsync(http, Contract(), days, null, null, 220,
            UnixNanos.FromMilliseconds(epoch + (237 * day)));
        Assert.Equal(220, bars.Count);
        Assert.Equal(epoch + (18 * day), bars[0].EventTime.ToMilliseconds());
        Assert.Equal(epoch + (237 * day), bars[^1].EventTime.ToMilliseconds());
    }

    // ----- bars -----

    [Fact]
    public async Task A_bar_is_stamped_at_its_close_and_not_at_its_open()
    {
        // The venue reports a candle by the time it OPENED. Everything above the adapter reads a bar's timestamp as
        // the moment it finished, so a history that kept the venue's stamp would place every bar one interval early.
        await using LoopbackServer server = Venue(barsAtVenue: 3);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http, Contract(), _candleSeries, null, null, null, UnixNanos.FromMilliseconds(OpenOf(3)));

        Assert.Equal(3, bars.Count);
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(0) + MinuteMs), bars[0].EventTime);
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(2) + MinuteMs), bars[^1].EventTime);
    }

    [Fact]
    public async Task Bars_come_back_oldest_first_with_the_columns_in_the_venues_order()
    {
        await using LoopbackServer server = Venue(barsAtVenue: 3);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http, Contract(), _candleSeries, null, null, null, UnixNanos.FromMilliseconds(OpenOf(3)));

        // open, high, low, close - and the volume from column five, which is the base-currency volume on both markets
        // even though the spot row has an extra column after it.
        Assert.Equal(100m, bars[0].Open.Value);
        Assert.Equal(101m, bars[0].High.Value);
        Assert.Equal(99m, bars[0].Low.Value);
        Assert.Equal(100m, bars[0].Close.Value);
        Assert.Equal(1m, bars[0].Volume.Value);
        Assert.True(bars[0].EventTime < bars[^1].EventTime);
    }

    [Fact]
    public async Task A_window_wider_than_a_page_is_walked_backwards_until_it_is_covered()
    {
        // Two hundred to a page and no way to ask for a start, so the only way to reach the beginning of a window is
        // to walk back from its end. Three pages contain the 450 bars. Since the oldest
        // open equals the requested start, a final probe must check for the bar closing there.
        const int atVenue = 450;
        await using LoopbackServer server = Venue(barsAtVenue: atVenue);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http,
            Contract(),
            _candleSeries,
            UnixNanos.FromMilliseconds(OpenOf(0)),
            UnixNanos.FromMilliseconds(OpenOf(atVenue - 1)),
            null,
            UnixNanos.FromMilliseconds(OpenOf(atVenue)));

        Assert.Equal(atVenue, bars.Count);
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(0) + MinuteMs), bars[0].EventTime);
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(atVenue - 1) + MinuteMs), bars[^1].EventTime);
        var requests = server.RequestsTo(BitgetHistory.FuturesHistoryCandlesPath);
        Assert.Equal(4, requests.Count);
        Assert.Equal(OpenOf(0).ToString(CultureInfo.InvariantCulture), requests[^1].Query("endTime"));
    }

    [Fact]
    public async Task A_start_with_no_limit_is_the_whole_window_and_not_one_page_of_it()
    {
        // The defect this rule exists for. The endpoint answers backwards from its end, so a page cap applied when a
        // start was given would return the LAST two hundred bars of a six-month window and drop the beginning -
        // successfully, which is what made it hard to see.
        const int atVenue = 300;
        await using LoopbackServer server = Venue(barsAtVenue: atVenue);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http, Contract(), _candleSeries, UnixNanos.FromMilliseconds(OpenOf(0)), null, null, UnixNanos.FromMilliseconds(OpenOf(atVenue)));

        Assert.Equal(atVenue, bars.Count);
    }

    [Fact]
    public async Task A_limit_with_no_start_is_the_newest_bars()
    {
        await using LoopbackServer server = Venue(barsAtVenue: 50);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http, Contract(), _candleSeries, null, null, 5, UnixNanos.FromMilliseconds(OpenOf(50)));

        Assert.Equal(5, bars.Count);
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(45) + MinuteMs), bars[0].EventTime);
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(49) + MinuteMs), bars[^1].EventTime);
    }

    /// <summary>
    /// A window with both ends given holds every bar that opens in it, which is the rule
    /// <see cref="BarWindow.Closed"/> states for every venue: a bar belongs to a window when it opens at or before
    /// the end, and when it closes at or after the start - so a bar that opened just before the start and closed
    /// inside it belongs too, and a window not anchored on the venue's first bar has one more than its opens.
    ///
    /// <para>
    /// Written because a live comparison had this venue answering one bar SHORT of Bybit over the same windows, 49
    /// against 50 and 24 against 25. It does not happen here: the counts are the rule's, and the bound this helper
    /// sends is computed with the same expression the shared rule uses. So either the venue's endTime behaves
    /// differently from the recording - which is what R12.10 exists to catch - or the two venues held different
    /// data for the window's last minute. The helper is not short of a bar.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(0, 49, 50)]
    [InlineData(0, 24, 25)]
    [InlineData(10, 59, 51)]
    public async Task A_window_holds_every_bar_that_opens_in_it(int firstOpen, int lastOpen, int expected)
    {
        await using LoopbackServer server = Venue(barsAtVenue: 200);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http,
            Contract(),
            _candleSeries,
            UnixNanos.FromMilliseconds(OpenOf(firstOpen)),
            UnixNanos.FromMilliseconds(OpenOf(lastOpen)),
            null,
            UnixNanos.FromMilliseconds(OpenOf(200)));

        Assert.Equal(expected, bars.Count);

        // The newest is the bar that OPENED at the end of the window, stamped at the close that follows it. That is
        // the bar a live run was said to be missing.
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(lastOpen) + MinuteMs), bars[^1].EventTime);
    }

    /// <summary>
    /// The bound sent reaches past the CLOSE of the last candle wanted.
    ///
    /// <para>
    /// Measured against the venue: endTime excludes by close, so a bound one millisecond past the last OPEN asks for
    /// the candle before the one asked for - and the newest bar of every window went missing, which is the bar a run
    /// is about to act on. This asserts the bound itself as well as the answer, because the answer alone passed
    /// against a recording that had the same assumption in it.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_end_sent_to_the_venue_is_past_the_close_of_the_last_candle_wanted()
    {
        await using LoopbackServer server = Venue(barsAtVenue: 10);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http,
            Contract(),
            _candleSeries,
            null,
            UnixNanos.FromMilliseconds(OpenOf(4)),
            null,
            UnixNanos.FromMilliseconds(OpenOf(10)));

        Assert.Equal(
            (OpenOf(4) + MinuteMs + 1).ToString(CultureInfo.InvariantCulture),
            server.RequestsTo(BitgetHistory.FuturesHistoryCandlesPath)[0].Query("endTime"));

        // And the bar that opened at the end of the window is in the answer.
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(4) + MinuteMs), bars[^1].EventTime);
    }

    [Fact]
    public async Task No_start_is_sent_because_the_venue_ignores_one()
    {
        // Sending a parameter a venue ignores is how a fetch comes to depend on behaviour that was never there. The
        // spot endpoint also refuses the request outright when a start is sent without an end.
        await using LoopbackServer server = Venue(barsAtVenue: 10);
        using BitgetHttp http = Http(server);

        await BitgetHistory.FetchBarsAsync(
            http, Contract(), _candleSeries, UnixNanos.FromMilliseconds(OpenOf(2)), null, null, UnixNanos.FromMilliseconds(OpenOf(10)));

        RecordedRequest asked = server.RequestsTo(BitgetHistory.FuturesHistoryCandlesPath)[0];
        Assert.Null(asked.Query("startTime"));
        Assert.Equal("200", asked.Query("limit"));
        Assert.Equal("1m", asked.Query("granularity"));
        Assert.Equal("USDT-FUTURES", asked.Query("productType"));
        Assert.Equal("BTCUSDT", asked.Query("symbol"));
    }

    [Fact]
    public async Task No_bar_that_has_not_closed_by_now_comes_back()
    {
        // The endpoint was measured never to return the candle being built, and the shared window rule says the same
        // thing from the other side. Both are asserted, because a caller storing history must not be given a bar
        // that says a candle closed when it has not.
        await using LoopbackServer server = Venue(barsAtVenue: 10);
        using BitgetHttp http = Http(server);

        // Now is inside the interval that opened at OpenOf(9), so that bar has not closed.
        UnixNanos now = UnixNanos.FromMilliseconds(OpenOf(9) + 30_000);
        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(http, Contract(), _candleSeries, null, null, null, now);

        Assert.All(bars, b => Assert.True(b.EventTime <= now));
        Assert.Equal(UnixNanos.FromMilliseconds(OpenOf(8) + MinuteMs), bars[^1].EventTime);
    }

    [Fact]
    public async Task The_spot_endpoint_is_asked_with_the_spelling_only_it_accepts()
    {
        // A one-minute candle is "1min" here and "1m" on the derivatives, and each endpoint refuses the other's
        // spelling with 400171.
        await using LoopbackServer server = Venue(barsAtVenue: 5);
        using BitgetHttp http = Http(server, BitgetProductType.Spot);
        Instrument pair = new CurrencyPair(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT"),
            RawSymbol = new Symbol("BTCUSDT"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 6,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.000001m, 6),
        });

        await BitgetHistory.FetchBarsAsync(
            http,
            pair,
            CandleSeries.Parse("bx-candle:v2/BITGET/BTCUSDT/minute/1/last/provider"),
            null,
            null,
            null,
            UnixNanos.FromMilliseconds(OpenOf(5)));

        RecordedRequest asked = server.RequestsTo(BitgetHistory.SpotHistoryCandlesPath)[0];
        Assert.Equal("1min", asked.Query("granularity"));

        // And no product type, because the spot endpoints refuse a parameter they do not know.
        Assert.Null(asked.Query("productType"));
    }

    [Fact]
    public async Task The_recorded_payloads_parse_into_the_bars_the_venue_really_sent()
    {
        // The stub above is this adapter's model of the venue; this is the venue's own answer, byte for byte, so the
        // model cannot be wrong about the shape of a row. Five one-minute candles, eight columns on spot and seven on
        // the derivatives, with the same six fields first.
        await using LoopbackServer server = new(new Routes()
            .On("GET", BitgetHistory.FuturesHistoryCandlesPath, BitgetPayloads.FuturesHistoryCandles)
            .Handle);

        using BitgetHttp http = Http(server);
        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http, Contract(), _candleSeries, null, null, null, UnixNanos.FromMilliseconds(1_790_358_960_000));

        Assert.Equal(5, bars.Count);
        Assert.Equal(83733.2m, bars[0].Open.Value);
        Assert.Equal(83709m, bars[0].Close.Value);
        Assert.Equal(0.7569m, bars[0].Volume.Value);

        // Close-stamped: the row said it opened at 1790358660000 and a minute is 60000.
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_720_000), bars[0].EventTime);
    }

    // ----- funding -----

    [Fact]
    public async Task Funding_comes_back_oldest_first_although_the_venue_answers_newest_first()
    {
        await using LoopbackServer server = Venue(settlementsAtVenue: 5);
        using BitgetHttp http = Http(server);

        IReadOnlyList<FundingRateUpdate> rates = await BitgetHistory.FetchFundingRatesAsync(http, _perp, null, null, null);

        Assert.Equal(5, rates.Count);
        Assert.Equal(UnixNanos.FromMilliseconds(FundingAt(0)), rates[0].EventTime);
        Assert.Equal(UnixNanos.FromMilliseconds(FundingAt(4)), rates[^1].EventTime);
        Assert.Equal(0.0000m, rates[0].Rate);
        Assert.Equal(0.0004m, rates[^1].Rate);
    }

    [Fact]
    public async Task Funding_is_walked_by_page_number_because_the_venue_takes_no_window()
    {
        // There is no start, no end and no cursor on this endpoint - only a page number - so a window is reached by
        // paging back until the page passes the start asked for.
        await using LoopbackServer server = Venue(settlementsAtVenue: 250);
        using BitgetHttp http = Http(server);

        IReadOnlyList<FundingRateUpdate> rates = await BitgetHistory.FetchFundingRatesAsync(http, _perp, null, null, null);

        Assert.Equal(250, rates.Count);

        // A hundred to a page, so three pages, asked for by number from one.
        Assert.Equal(["1", "2", "3"], server.RequestsTo(BitgetHistory.FundingHistoryPath).Select(r => r.Query("pageNo")!));
        Assert.All(server.RequestsTo(BitgetHistory.FundingHistoryPath), r => Assert.Equal("100", r.Query("pageSize")));
    }

    [Fact]
    public async Task Funding_outside_the_window_asked_for_is_left_out()
    {
        await using LoopbackServer server = Venue(settlementsAtVenue: 20);
        using BitgetHttp http = Http(server);

        IReadOnlyList<FundingRateUpdate> rates = await BitgetHistory.FetchFundingRatesAsync(
            http, _perp, FundingAt(5), FundingAt(8), null);

        Assert.Equal(4, rates.Count);
        Assert.Equal(UnixNanos.FromMilliseconds(FundingAt(5)), rates[0].EventTime);
        Assert.Equal(UnixNanos.FromMilliseconds(FundingAt(8)), rates[^1].EventTime);
    }

    [Fact]
    public async Task The_walk_stops_at_the_page_that_reaches_the_start()
    {
        // Paging by number has no natural end, so the walk has to decide for itself when to stop. Once a page holds a
        // settlement at or before the start, there is nothing older to want.
        await using LoopbackServer server = Venue(settlementsAtVenue: 250);
        using BitgetHttp http = Http(server);

        await BitgetHistory.FetchFundingRatesAsync(http, _perp, FundingAt(200), null, null);

        Assert.Single(server.RequestsTo(BitgetHistory.FundingHistoryPath));
    }

    [Fact]
    public async Task The_recorded_funding_payload_parses_into_the_settlements_the_venue_really_sent()
    {
        await using LoopbackServer server = new(new Routes()
            .On("GET", BitgetHistory.FundingHistoryPath, BitgetPayloads.FundingHistory)
            .Handle);

        using BitgetHttp http = Http(server);
        IReadOnlyList<FundingRateUpdate> rates = await BitgetHistory.FetchFundingRatesAsync(http, _perp, null, null, null);

        Assert.Equal(5, rates.Count);

        // Turned round: the venue's first row was the newest, at 1790352000000.
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_236_800_000), rates[0].EventTime);
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_352_000_000), rates[^1].EventTime);
        Assert.Equal(0.000078m, rates[^1].Rate);
    }

    [Fact]
    public async Task Funding_cannot_be_asked_of_the_spot_market()
    {
        // Spot pays no funding and the endpoint belongs to the derivative markets, so asking is a caller mistake
        // rather than something to answer with an empty list - an empty list would read as "this pair was never
        // charged anything", which is a different statement.
        await using LoopbackServer server = Venue();
        using BitgetHttp http = Http(server, BitgetProductType.Spot);

        ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(
            () => BitgetHistory.FetchFundingRatesAsync(http, MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT"), null, null, null));

        Assert.Contains("charged no funding", refused.Message, StringComparison.Ordinal);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_window_given_as_dates_reads_the_same_as_one_given_in_milliseconds()
    {
        // The overload a catalog download calls, which is the whole point of E7: no node, no clock, an http client
        // and an instrument.
        await using LoopbackServer server = Venue(settlementsAtVenue: 20);
        using BitgetHttp http = Http(server);

        IReadOnlyList<FundingRateUpdate> rates = await BitgetHistory.FetchFundingRatesAsync(
            http,
            _perp,
            DateTimeOffset.FromUnixTimeMilliseconds(FundingAt(5)),
            DateTimeOffset.FromUnixTimeMilliseconds(FundingAt(8)));

        Assert.Equal(4, rates.Count);
    }

    [Fact]
    public async Task Bars_can_be_fetched_with_dates_and_no_node_either()
    {
        await using LoopbackServer server = Venue(barsAtVenue: 10);
        using BitgetHttp http = Http(server);

        IReadOnlyList<Bar> bars = await BitgetHistory.FetchBarsAsync(
            http,
            Contract(),
            _candleSeries,
            DateTimeOffset.FromUnixTimeMilliseconds(OpenOf(0)),
            DateTimeOffset.FromUnixTimeMilliseconds(OpenOf(4)));

        Assert.Equal(5, bars.Count);
    }

    [Fact]
    public async Task Issue3293_Previous_page_includes_the_candle_closing_exactly_at_start()
    {
        await using LoopbackServer server = Venue(barsAtVenue: BitgetVenue.HistoryCandlePage + 1);
        using BitgetHttp http = Http(server);
        var start = UnixNanos.FromMilliseconds(OpenOf(1));
        var end = UnixNanos.FromMilliseconds(OpenOf(BitgetVenue.HistoryCandlePage));
        var bars = await BitgetHistory.FetchBarsAsync(http, Contract(), _candleSeries, start, end, null, end.Add(TimeSpan.FromMinutes(1)));
        Assert.Equal(start, bars[0].EventTime);
        Assert.Equal(BitgetVenue.HistoryCandlePage + 1, bars.Select(b => b.EventTime).Distinct().Count());
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Issue3052_Monthly_history_uses_the_calendar_for_request_bounds_and_close_times(int month)
    {
        var open = new DateTimeOffset(2024, month, 1, 0, 0, 0, TimeSpan.Zero);
        long expected = open.AddMonths(1).ToUnixTimeMilliseconds();
        await using LoopbackServer server = new(request =>
        {
            long until = long.Parse(request.Query("endTime")!, CultureInfo.InvariantCulture);
            string rows = until >= expected ? FormattableString.Invariant($"[[\"{open.ToUnixTimeMilliseconds()}\",\"10\",\"11\",\"9\",\"10\",\"1\",\"10\"]]") : "[]";
            return StubResponse.Json(BitgetPayloads.Envelope(rows));
        });
        using BitgetHttp http = Http(server);
        var series = _candleSeries with { Spec = new SamplingRule(1, SamplingMethod.Month, PriceType.Last) };
        var first = UnixNanos.FromDateTimeOffset(open);
        var close = UnixNanos.FromMilliseconds(expected);
        var bars = await BitgetHistory.FetchBarsAsync(http, Contract(), series, first, first, null, close);
        Assert.Equal(close, Assert.Single(bars).EventTime);
        Assert.Empty(await BitgetHistory.FetchBarsAsync(http, Contract(), series, first, first, null, close.AddNanos(-1)));
        Assert.Equal("1Mutc", server.Requests.First().Query("granularity"));
    }
}
