using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Okx;

public sealed class OkxRecentTradeWindowTests
{
    private static readonly MarketKey _btc = OkxVenue.ToMarketKey("BTC-USDT");

    private sealed class Rig : IDisposable
    {
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingDataSink Sink { get; } = new();
        public OkxDataClient Client { get; }
        public List<Uri> TradeCalls { get; } = [];
        public Func<Uri, string> Reply { get; set; } = _ => OkxPayloads.Envelope("[]");

        public Rig()
        {
            Client = new OkxDataClient(new ClientId("OKX"), new OkxDataClientConfig
            {
                InstrumentType = OkxInstrumentType.Spot,
                BaseUrlHttp = OfflineVenue.Origin,
            }, Runtime.Services);
            Client.AttachSink(Sink);
            OkxHttp http = OfflineVenue.Read<OkxHttp>(Client, "_http");
            OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Respond = (request, _) =>
                request.RequestUri!.AbsolutePath switch
                {
                    "/api/v5/public/instruments" => OkxPayloads.SpotInstruments,
                    "/api/v5/market/trades" => HandleTrades(request.RequestUri),
                    _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri.AbsolutePath}"),
                };
        }

        private string HandleTrades(Uri uri)
        {
            TradeCalls.Add(uri);
            return Reply(uri);
        }

        public void Dispose()
        {
            Client.Dispose();
            Runtime.Dispose();
        }
    }

    private static int QueryLimit(Uri uri) =>
        int.Parse(
            uri.Query.TrimStart('?').Split('&').Single(p => p.StartsWith("limit=", StringComparison.Ordinal))[6..],
            CultureInfo.InvariantCulture);

    private static string TradesEnvelope(params (string Id, long TimeMs)[] rows) =>
        OkxPayloads.Envelope(JsonSerializer.Serialize(rows.Select(r => new
        {
            tradeId = r.Id,
            px = "83770.0",
            sz = "0.01",
            side = "buy",
            ts = r.TimeMs.ToString(CultureInfo.InvariantCulture),
        })));

    [Theory]
    [InlineData(true, new[] { "101", "102" })]
    [InlineData(false, new[] { "102", "103" })]
    public async Task Windowed_trade_requests_fetch_the_full_venue_page_and_trim_from_the_anchored_end(
        bool withStart,
        string[] expectedIds)
    {
        using Rig rig = new();
        await rig.Client.Instruments.LoadAllAsync(CancellationToken.None);
        (string Id, long TimeMs)[] venueNewestFirst =
        [
            ("105", 1_700_000_005_000),
            ("104", 1_700_000_004_000),
            ("103", 1_700_000_003_000),
            ("102", 1_700_000_002_000),
            ("101", 1_700_000_001_000),
            ("100", 1_700_000_000_000),
        ];
        rig.Reply = uri => TradesEnvelope([.. venueNewestFirst.Take(QueryLimit(uri))]);

        UnixNanos? start = withStart ? UnixNanos.FromMilliseconds(1_700_000_001_000) : null;
        UnixNanos end = UnixNanos.FromMilliseconds(1_700_000_003_000);
        await rig.Client.RequestAsync(Commands.RequestTrades(_btc, start, end, limit: 2), CancellationToken.None);
        DataResponse response = await rig.Sink.NextResponseAsync();

        Assert.Null(response.Error);
        Assert.Equal(OkxVenue.TradePage, QueryLimit(Assert.Single(rig.TradeCalls)));
        Assert.Equal(expectedIds, response.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Non_positive_trade_limit_returns_empty_without_querying_the_venue(int limit)
    {
        using Rig rig = new();
        await rig.Client.Instruments.LoadAllAsync(CancellationToken.None);

        await rig.Client.RequestAsync(Commands.RequestTrades(_btc, limit: limit), CancellationToken.None);
        DataResponse response = await rig.Sink.NextResponseAsync();

        Assert.Null(response.Error);
        Assert.Empty(response.Data);
        Assert.Empty(rig.TradeCalls);
    }
}
