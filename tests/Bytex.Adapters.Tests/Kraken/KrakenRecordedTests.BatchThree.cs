using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenRecordedTests
{
    [Fact]
    public async Task Rejected_history_row_does_not_consume_the_corrected_fill_id()
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(default);
        f.Reply = (uri, _) =>
        {
            bool second = uri.Query.Contains("lastFillTime=", StringComparison.Ordinal);
            var fills = (second ? Enumerable.Range(98, 3) : Enumerable.Range(0, 100)).Select(i => new
            {
                symbol = "PF_XBTUSD", fill_id = $"F-{i}", order_id = "901", side = "buy", size = 0.1m,
                price = !second && i == 99 ? 0m : 50200m,
                fillTime = DateTimeOffset.FromUnixTimeSeconds(1700000000 - (i == 99 ? 98 : i))
                    .ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            });
            return JsonSerializer.Serialize(new { result = "success", fills });
        };

        var reports = await f.Client.GenerateFillReportsAsync(null, null, null, null, default);

        var recovered = Assert.Single(reports, r => r.TradeId.Value == "F-99");
        Assert.Equal(50200m, recovered.LastPx.Value);
        Assert.Single(reports, r => r.TradeId.Value == "F-98");
        Assert.Equal(101, reports.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5071_BatchThree_OnlyFillsWithPositivePriceAndVolumeSurvive(bool futures)
    {
        using Fixture f = new(futures);
        await f.Instruments.LoadAllAsync(default);
        var rows = new[] { ("zero", 0m, 99m), ("free", 1m, 0m), ("real", 1m, 99m) };
        f.Reply = (_, _) => futures
            ? JsonSerializer.Serialize(new
            {
                result = "success",
                fills = rows.Select(r => new { symbol = "PF_XBTUSD", fill_id = r.Item1, order_id = "901", side = "buy",
                    size = r.Item2, price = r.Item3, fillTime = "2023-10-01T10:01:02Z" }),
            })
            : KrakenPayloads.Envelope(JsonSerializer.Serialize(new
            {
                trades = rows.ToDictionary(r => r.Item1, r => new { pair = "BTC/USD", ordertxid = "901", type = "buy",
                    ordertype = "limit", time = 1696154462, vol = r.Item2, price = r.Item3, fee = "0.01" }),
            }));
        var reports = await f.Client.GenerateFillReportsAsync(null, null, null, TestTradingRuntime.Now, default);
        var report = Assert.Single(reports);
        Assert.Equal(("real", 1m, 99m), (report.TradeId.Value, report.LastQty.Value, report.LastPx.Value));
    }
}
