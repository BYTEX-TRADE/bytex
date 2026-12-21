using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bybit;

public sealed class BybitRecentTradeWindowTests
{
    private sealed class Rig : IDisposable
    {
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingDataSink Sink { get; } = new();
        public BybitDataClient Client { get; }
        public Instrument Instrument { get; }
        public List<Uri> Calls { get; } = [];
        public Func<Uri, string> Reply { get; set; } = _ => BybitPayloads.Envelope("""{"category":"linear","list":[]}""");

        public Rig(BybitProductType type = BybitProductType.Linear)
        {
            Instrument = type == BybitProductType.Spot ? BybitExecRig.Spot() : BybitExecRig.Perpetual();
            Runtime.TradingRuntime.Cache.AddInstrument(Instrument);
            Client = new BybitDataClient(new ClientId("BYBIT"), new BybitDataClientConfig
            {
                ProductType = type,
                BaseUrlHttp = OfflineVenue.Origin,
            }, Runtime.Services);
            Client.AttachSink(Sink);
            BybitHttp http = OfflineVenue.Read<BybitHttp>(Client, "_http");
            OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Respond = (request, _) =>
            {
                Calls.Add(request.RequestUri!);
                return Reply(request.RequestUri!);
            };
        }

        public void Dispose()
        {
            Client.Dispose();
            Runtime.Dispose();
        }
    }

    private static string RecentTradesEnvelope(params (string Id, long TimeMs)[] rows) =>
        BybitPayloads.Envelope(JsonSerializer.Serialize(new
        {
            category = "linear",
            list = rows.Select(r => new
            {
                execId = r.Id,
                symbol = "BTCUSDT",
                price = "50000.0",
                size = "0.010",
                side = "Buy",
                time = r.TimeMs.ToString(CultureInfo.InvariantCulture),
            }),
        }));

    private static int QueryLimit(Uri uri) =>
        int.Parse(
            uri.Query.TrimStart('?').Split('&').Single(p => p.StartsWith("limit=", StringComparison.Ordinal))[6..],
            CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(BybitProductType.Spot, 60, true, new[] { "e-1", "e-2" })]
    [InlineData(BybitProductType.Linear, 1000, true, new[] { "e-1", "e-2" })]
    [InlineData(BybitProductType.Linear, 1000, false, new[] { "e-2", "e-3" })]
    public async Task Windowed_recent_trades_fetch_full_venue_page_filter_bounds_and_anchor_limit(
        BybitProductType type,
        int expectedFetchLimit,
        bool withStart,
        string[] expectedIds)
    {
        using Rig rig = new(type);
        (string Id, long TimeMs)[] venueNewestFirst =
        [
            ("e-5", 1_700_000_005_000),
            ("e-4", 1_700_000_004_000),
            ("e-3", 1_700_000_003_000),
            ("e-2", 1_700_000_002_000),
            ("e-1", 1_700_000_001_000),
            ("e-0", 1_700_000_000_000),
        ];
        rig.Reply = uri => RecentTradesEnvelope([.. venueNewestFirst.Take(QueryLimit(uri))]);

        UnixNanos? start = withStart ? UnixNanos.FromMilliseconds(1_700_000_001_000) : null;
        UnixNanos end = UnixNanos.FromMilliseconds(1_700_000_003_000);
        await rig.Client.RequestAsync(Commands.RequestTrades(rig.Instrument.Id, start, end, limit: 2), CancellationToken.None);
        DataResponse response = await rig.Sink.NextResponseAsync();

        Assert.Null(response.Error);
        Assert.Equal(expectedFetchLimit, QueryLimit(Assert.Single(rig.Calls)));
        Assert.Equal(expectedIds, response.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
    }

    [Fact]
    public async Task Equal_millisecond_ties_and_out_of_order_timestamps_are_returned_chronologically()
    {
        using Rig rig = new();
        rig.Reply = _ => RecentTradesEnvelope(
            ("e-2b", 1_700_000_002_000),
            ("e-2a", 1_700_000_002_000),
            ("e-3", 1_700_000_003_000),
            ("e-1", 1_700_000_001_000));

        await rig.Client.RequestAsync(Commands.RequestTrades(rig.Instrument.Id), CancellationToken.None);
        DataResponse response = await rig.Sink.NextResponseAsync();

        Assert.Equal(["e-1", "e-2a", "e-2b", "e-3"], response.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Non_positive_trade_limit_returns_empty_without_querying_the_venue(int limit)
    {
        using Rig rig = new();

        await rig.Client.RequestAsync(Commands.RequestTrades(rig.Instrument.Id, limit: limit), CancellationToken.None);
        DataResponse response = await rig.Sink.NextResponseAsync();

        Assert.Null(response.Error);
        Assert.Empty(response.Data);
        Assert.Empty(rig.Calls);
    }
}
