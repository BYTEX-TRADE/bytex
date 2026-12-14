using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

public sealed class BinanceTradeWindowTests
{
    [Fact]
    public async Task Recent_trades_are_filtered_before_applying_the_limit()
    {
        // /trades returns the newest rows regardless of the requested time window.
        await using LoopbackServer server = new(new Routes().On("GET", "/api/v3/trades", r =>
        {
            int limit = int.Parse(r.Query("limit")!, CultureInfo.InvariantCulture);
            var rows = Enumerable.Range(1, 4).TakeLast(limit)
                .Select(i => new { id = i, price = "25000", qty = "1", time = i, isBuyerMaker = false });
            return StubResponse.Json(JsonSerializer.Serialize(rows));
        }).Handle);

        UnixNanos start = UnixNanos.FromMilliseconds(2);
        UnixNanos end = UnixNanos.FromMilliseconds(3);
        Assert.Equal([2L, 3L], await TimesAsync(server, false, start, end));
        Assert.Equal([2L], await TimesAsync(server, false, start, end, 1));
        Assert.Equal([3L], await TimesAsync(server, false, null, end, 1));
        Assert.Empty(await TimesAsync(server, false, UnixNanos.FromMilliseconds(5), null));
    }

    [Fact]
    public async Task An_aggregate_trade_before_a_fractional_millisecond_start_cannot_consume_the_limit()
    {
        await using LoopbackServer server = new(new Routes().On("GET", "/api/v3/aggTrades", r =>
        {
            long start = long.Parse(r.Query("startTime")!, CultureInfo.InvariantCulture);
            return StubResponse.Json($$"""[{"a":7,"p":"25000","q":"1","T":{{start}},"m":false}]""");
        }).Handle);

        UnixNanos start = UnixNanos.FromMilliseconds(2).AddNanos(1);
        Assert.Equal([3L], await TimesAsync(server, true, start, null, 1));
        Assert.Empty(await TimesAsync(server, true, start, start.AddNanos(1)));
        Assert.Single(server.RequestsTo("/api/v3/aggTrades"));
    }

    private static async Task<IReadOnlyList<long>> TimesAsync(LoopbackServer server, bool aggregate, UnixNanos? start, UnixNanos? end, int? limit = null)
    {
        using TestTradingRuntime runtime = new();
        CurrencyPair instrument = BinanceExecRig.Spot();
        runtime.TradingRuntime.Cache.AddInstrument(instrument);
        BinanceDataClient client = new(new ClientId("BINANCE"), new BinanceDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            UseAggTrades = aggregate,
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);

        try
        {
            await client.RequestAsync(Commands.RequestTrades(instrument.Id, start, end, limit), CancellationToken.None);
            DataResponse response = await sink.NextResponseAsync();
            Assert.False(response.IsError, response.Error);
            return [.. response.Data.Cast<TradeTick>().Select(t => t.EventTime.ToMilliseconds())];
        }
        finally
        {
            client.Dispose();
        }
    }
}
