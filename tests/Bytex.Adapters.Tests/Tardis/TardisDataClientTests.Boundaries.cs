using System.IO.Compression;
using System.Text;
using Bytex.Adapters.Tardis;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Tardis;

public sealed partial class TardisDataClientTests
{
    [Theory]
    [InlineData("trades", "1,buy,6400,1")]
    [InlineData("quotes", "1,6401,6400,2")]
    [InlineData("book_snapshot_25", "6401,1,6400,2")]
    public async Task Issue5448_Exchange_close_precedes_midnight_but_the_receipt_belongs_to_tomorrow(string feed, string values)
    {
        const string header = "exchange,symbol,timestamp,local_timestamp,a,b,c,d\n";
        var csv = header + $"binance-futures,BTCUSDT,1585785599990000,1585785600010000,{values}\n"
            + $"binance-futures,BTCUSDT,1585785600001000,1585785600011000,{values}\n";
        await using LoopbackServer server = new(r => StubResponse.Binary(Gzip(
            r.Path.Contains("/2020/04/02/", StringComparison.Ordinal) ? csv : header)));
        var (runtime, client, _) = Client(server);
        using var lifetime = runtime;
        var end = _dayStart.Add(TimeSpan.FromDays(1)).AddNanos(-1000);
        var rows = feed switch
        {
            "trades" => await client.LoadTradesAsync(_perpId, _dayStart, end, null, default),
            "quotes" => await client.LoadQuotesAsync(_perpId, _dayStart, end, null, default),
            _ => await client.LoadBookSnapshotsAsync(_perpId, _dayStart, end, null, default),
        };
        var row = Assert.Single(rows);
        Assert.Equal(UnixNanos.FromMicroseconds(1585785599990000L), row.EventTime);
        Assert.Equal(UnixNanos.FromMicroseconds(1585785600010000L), row.CreatedTime);
        Assert.Equal(2, server.Requests.Count);
    }
}
