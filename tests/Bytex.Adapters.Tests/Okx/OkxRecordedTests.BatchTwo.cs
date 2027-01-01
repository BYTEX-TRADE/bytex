using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
using Bytex.Core.Model.Data;
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxRecordedTests
{
    [Fact]
    public async Task Issue3357_BatchTwo_LiveReplayLeavesCancellationInFlight()
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add();
        order.Apply(new OrderPendingCancel(order.ModuleHostId, _strategy, _btc, order.ClientOrderId, order.VenueOrderId,
            f.Client.AccountId, Guid.NewGuid(), _now, _now));
        await f.Account(OkxPayloads.OrderLive(order.ClientOrderId.Value));
        Assert.Empty(f.Sink.AllOrderEvents);
        await f.Account(OkxPayloads.OrderCanceled(order.ClientOrderId.Value));
        Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData("0", 10)]
    [InlineData("", 10)]
    [InlineData("7", 7)]
    public async Task Issue3573_BatchTwo_OnlyPositiveTiersOverrideInstrumentCeiling(string tier, int expected)
    {
        using var f = new Fixture(OkxInstrumentType.Swap);
        var transport = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(f.Http, "_http"));
        transport.Respond = (r, _) => r.RequestUri!.AbsolutePath.EndsWith("/instruments", StringComparison.Ordinal)
            ? OkxPayloads.SwapInstruments.Replace("\"lever\":\"100\"", "\"lever\":\"10\"", StringComparison.Ordinal)
            : OkxPayloads.SwapTiers.Replace("\"maxLever\":\"100\",", tier.Length == 0 ? "" : $"\"maxLever\":\"{tier}\",", StringComparison.Ordinal);
        await f.Feed.Instruments.LoadAllAsync(default);
        var btc = f.Feed.Instruments.Find(_swap)!;
        Assert.Equal((decimal)expected, btc.MaxLeverage);
        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), btc.Info![OkxVenue.MaxLeverageInfo]);
    }

    [Fact]
    public async Task Issue4672_BatchTwo_SuspendedFamilyCannotPoisonACurrentTierRequest()
    {
        using var f = new Fixture(OkxInstrumentType.Swap);
        using var doc = JsonDocument.Parse(OkxPayloads.SwapInstruments);
        string live = doc.RootElement.GetProperty("data")[0].GetRawText();
        string suspended = doc.RootElement.GetProperty("data")[1].GetRawText().Replace("\"live\"", "\"suspend\"", StringComparison.Ordinal);
        string query = "";
        OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(f.Http, "_http")).Respond = (r, _) =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/instruments", StringComparison.Ordinal))
            {
                return OkxPayloads.Envelope("[" + live + "," + suspended + "]");
            }
            query = r.RequestUri.Query;
            return query.Contains("ETH-USDT", StringComparison.Ordinal) ? OkxPayloads.Error("51000", "suspended") : OkxPayloads.SwapTiers;
        };
        await f.Feed.Instruments.LoadAllAsync(default);
        Assert.Contains("BTC-USDT", query, StringComparison.Ordinal);
        Assert.DoesNotContain("ETH-USDT", query, StringComparison.Ordinal);
        Assert.Equal(0.01m, f.Feed.Instruments.Find(_swap)!.MarginInit);
    }

    [Fact]
    public async Task Issue3634_BatchTwo_EmptyEnvelopeCannotAcknowledgeAPlacement()
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => OkxPayloads.Envelope("[]");
        var order = f.Orders.Limit(_btc, OrderSide.Buy, Quantity.Parse("1"), Price.Parse("100"));
        await f.Client.SubmitOrderAsync(new SubmitOrder(order.ModuleHostId, _strategy, order, null, null, null, Guid.NewGuid(), _now), default);
        Assert.Single(f.Calls);
        Assert.Contains("acknowledge", Assert.IsType<OrderRejected>(f.Sink.AllOrderEvents.Last()).Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(f.Sink.AllOrderEvents, e => e is OrderAccepted);
    }

    [Fact]
    public async Task Issue3728_BatchTwo_ReapplyTheOriginalWindowAfterHistoryParsing()
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        var data = Enumerable.Range(0, 3).Select(i => new
        {
            instId = "BTC-USDT", ordId = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            state = "canceled", side = "buy", ordType = "limit", sz = "1", px = "100",
            cTime = Ms + i, uTime = Ms + i,
        });
        f.Reply = uri => uri.AbsolutePath.EndsWith("pending", StringComparison.Ordinal)
            ? OkxPayloads.Envelope("[]") : OkxPayloads.Envelope(JsonSerializer.Serialize(data));
        var all = await f.Client.GenerateOrderStatusReportsAsync(_btc, _now.AddNanos(1), _now.AddNanos(1999999), false, default);
        Assert.Equal("1", Assert.Single(all).VenueOrderId.Value);
    }

    [Fact]
    public async Task Issue4015_BatchTwo_BatchCancelUsesAdoptedVenueIdentity()
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Add("9000", client: new ClientOrderId("O-9000"));
        f.Reply = uri => uri.AbsolutePath.EndsWith("orders-pending", StringComparison.Ordinal)
            ? Page(false, 0, 1).Replace("\"C0\"", "\"O-9000\",\"tdMode\":\"cash\"", StringComparison.Ordinal)
            : OkxPayloads.Envelope("[]");
        await f.Client.CancelAllOrdersAsync(new CancelAllOrders(f.Runtime.Services.ModuleHostId, _strategy,
            _btc, null, null, Guid.NewGuid(), _now), default);
        // The empty acknowledgement also triggers a status read after the batch.
        var batch = Assert.Single(f.Calls, call => !string.IsNullOrEmpty(call.Body));
        using var doc = JsonDocument.Parse(batch.Body);
        var sent = doc.RootElement[0];
        Assert.False(sent.TryGetProperty("clOrdId", out _));
        Assert.Equal("9000", sent.GetProperty("ordId").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issue4114_BatchTwo_TriggerChangesAreNeverDiscarded(bool alsoPrice)
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        var o = f.Add();
        f.Reply = _ => OkxPayloads.Amended(o.ClientOrderId.Value);
        await f.Client.ModifyOrderAsync(new ModifyOrder(o.ModuleHostId, _strategy, _btc, o.ClientOrderId, o.VenueOrderId,
            null, alsoPrice ? Price.Parse("98") : null, Price.Parse("99"), null, Guid.NewGuid(), _now), default);
        Assert.Empty(f.Calls);
        Assert.IsType<OrderModifyRejected>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Issue4241_BatchTwo_CompleteReconciliationIncludesPendingAndClosedOrders()
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = uri => uri.AbsolutePath.EndsWith("pending", StringComparison.Ordinal)
            ? Page(false, 0, 1) : Page(false, 1, 1).Replace("\"live\"", "\"canceled\"", StringComparison.Ordinal);
        var all = await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, default);
        Assert.Equal(new[] { "8999", "9000" }, all.Select(r => r.VenueOrderId.Value).Order(StringComparer.Ordinal));
        Assert.Single(all, r => r.IsOpen);
    }

    [Fact]
    public async Task Issue4317_BatchTwo_MissingOkxCachePreservesRequestingStrategy()
    {
        using var f = new Fixture();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => OkxPayloads.Error("51000", "unknown order");
        await f.Client.ModifyOrderAsync(new ModifyOrder(f.Runtime.Services.ModuleHostId, _strategy, _btc,
            new ClientOrderId("Missing1"), null, null, Price.Parse("98"), null, null, Guid.NewGuid(), _now), default);
        Assert.NotEmpty(f.Sink.AllOrderEvents);
        Assert.All(f.Sink.AllOrderEvents, e => Assert.Equal(_strategy, e.StrategyId));
    }

    [Fact]
    public async Task Issue4824_BatchTwo_SettlementBelongsToTheRequestedSwap()
    {
        using var f = new Fixture(OkxInstrumentType.Swap);
        f.Reply = _ => OkxPayloads.Envelope("""
            [{"instId":"ETH-USDT-SWAP","fundingTime":"1699999200000","realizedRate":"0.05"},
             {"instId":"BTC-USDT-SWAP","fundingTime":"1699999200000","realizedRate":"0.02"}]
            """);
        var rows = await OkxHistory.FetchFundingRatesAsync(f.Http, _swap, DateTimeOffset.FromUnixTimeMilliseconds(Ms - 86400000),
            DateTimeOffset.FromUnixTimeMilliseconds(Ms));
        Assert.Equal(0.02m, Assert.Single(rows).Rate);
    }

    [Fact]
    public async Task Issue4939_BatchTwo_ZeroIsValidForFundingOnly()
    {
        using var f = new Fixture(OkxInstrumentType.Swap);
        await f.Feed.Instruments.LoadAllAsync(default);
        await f.Feed.SubscribeAsync(new SubscribeIndexPrices(_swap, null, Guid.NewGuid(), _now), default);
        foreach (var value in new[] { "", "0" })
        {
            await f.Market($$"""
                {"arg":{"channel":"mark-price","instId":"BTC-USDT-SWAP"},"data":[{"instId":"BTC-USDT-SWAP","markPx":"{{value}}","ts":"1700000000000"}]}
                """);
            await f.Market($$"""
                {"arg":{"channel":"index-tickers","instId":"BTC-USDT"},"data":[{"instId":"BTC-USDT","idxPx":"{{value}}","ts":"1700000000000"}]}
                """);
            await f.Market($$"""
                {"arg":{"channel":"funding-rate","instId":"BTC-USDT-SWAP"},"data":[{"instId":"BTC-USDT-SWAP","fundingRate":"{{value}}","ts":"1700000000000"}]}
                """);
        }
        Assert.Equal(0m, Assert.IsType<FundingRateUpdate>(Assert.Single(f.Data.TakeData())).Rate);
        await f.Market(OkxPayloads.IndexTick);
        await f.Market(OkxPayloads.MarkPriceTick);
        Assert.Collection(f.Data.TakeData(), e => Assert.IsType<IndexPriceUpdate>(e), e => Assert.IsType<MarkPriceUpdate>(e));
    }

    [Fact]
    public async Task Issue5079_BatchTwo_RejectsEachMissingQuoteComponent()
    {
        using var f = new Fixture();
        await f.Feed.Instruments.LoadAllAsync(default);
        var data = Enumerable.Range(0, 5).Select(i => new
        {
            instId = "BTC-USDT", ts = "1700000000000", bidPx = i == 0 ? "0" : "102", askPx = i == 1 ? "0" : "103",
            bidSz = i == 2 ? "0" : "1", askSz = i == 3 ? "0" : "2",
        });
        await f.Market(JsonSerializer.Serialize(new { arg = new { channel = "tickers", instId = "BTC-USDT" }, data }));
        var quote = Assert.IsType<QuoteTick>(Assert.Single(f.Data.TakeData()));
        Assert.Equal((102m, 103m, 1m, 2m), (quote.Bid.Value, quote.Ask.Value, quote.BidSize.Value, quote.AskSize.Value));
    }

    [Fact]
    public async Task Issue5229_BatchTwo_OnlyIncrementsCanDeleteLevels()
    {
        using var f = new Fixture();
        await f.Feed.Instruments.LoadAllAsync(default);
        await f.Feed.SubscribeAsync(Commands.Book(_btc), default);
        await f.Market("""
            {"arg":{"channel":"books","instId":"BTC-USDT"},"action":"snapshot","data":[{"seqId":31,"ts":"1700000000000",
             "bids":[["97","1"],["0","3"]],"asks":[["98","0"],["-1","1"]]}]}
            """);
        await f.Market("""
            {"arg":{"channel":"books","instId":"BTC-USDT"},"action":"update","data":[{"prevSeqId":31,"seqId":32,"ts":"1700000000001",
             "bids":[["97","0"]],"asks":[]}]}
            """);
        var updates = f.Data.TakeData().Cast<OrderBookDeltas>().ToArray();
        Assert.Equal(new[] { BookAction.Clear, BookAction.Add, BookAction.Delete }, updates.SelectMany(d => d.Deltas).Select(d => d.Action));
        Assert.Equal(97m, Assert.Single(updates[1].Deltas).Order.Price.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5270_BatchTwo_TradesRequirePositiveSizeAndPrice(bool socket)
    {
        using var f = new Fixture();
        await f.Feed.Instruments.LoadAllAsync(default);
        const string rows = """
            [{"instId":"BTC-USDT","px":"0","sz":"1","tradeId":"1","ts":"1700000000000"},
            {"instId":"BTC-USDT","px":"101","sz":"0","tradeId":"2","ts":"1700000000001"},
            {"instId":"BTC-USDT","px":"102","sz":"2","tradeId":"3","ts":"1700000000002"}]
            """;
        TradeTick tick;
        if (socket)
        {
            await f.Market($$"""{"arg":{"channel":"trades","instId":"BTC-USDT"},"data":{{rows}}}""");
            tick = Assert.IsType<TradeTick>(Assert.Single(f.Data.TakeData()));
        }
        else
        {
            f.Reply = _ => OkxPayloads.Envelope(rows);
            await f.Feed.RequestAsync(Commands.RequestTrades(_btc), default);
            tick = Assert.IsType<TradeTick>(Assert.Single((await f.Data.NextResponseAsync()).Data));
        }
        Assert.Equal(("3", 102m, 2m), (tick.TradeId.Value, tick.Price.Value, tick.Size.Value));
    }
}
