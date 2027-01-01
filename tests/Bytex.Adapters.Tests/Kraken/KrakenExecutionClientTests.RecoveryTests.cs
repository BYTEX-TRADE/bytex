using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Fact]
    public async Task Issue4297_Cancel_all_targets_only_orders_of_the_requesting_strategy()
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        var runtime = rig.TradingRuntime;
        var owner = new StrategyId("First-001");
        foreach (var (strategy, client, venue) in new[] { (owner, "FirstOrder", "101"), (new StrategyId("Other-002"), "OtherOrder", "202") })
        {
            var factory = new OrderFactory(runtime.Services.ModuleHostId, strategy, runtime.Clock);
            var order = factory.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Instrument.MakeQuantity(0.05m), rig.Instrument.MakePrice(85000m), clientOrderId: new ClientOrderId(client));
            TrackedOrders.Accept(order, rig.Client.AccountId, venue);
            runtime.TradingRuntime.Cache.AddOrder(order);
        }
        int before = rig.Server.Requests.Count;
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(runtime.Services.ModuleHostId, owner, rig.Instrument.Id,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        var request = Assert.Single(rig.Server.Requests.Skip(before));
        string transmitted = request.Path + request.Body + request.RawQuery;
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Issue3354_Cached_only_contract_receives_configured_leverage()
    {
        await using FuturesRig rig = new(leverage: 2m);
        var contract = new CryptoPerpetual(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/KRAKEN/PF_ALTUSD"), RawSymbol = new Symbol("PF_ALTUSD"),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USD, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USD,
            PricePrecision = 2, SizePrecision = 2, PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.01m, 2), MaxLeverage = 3,
        });
        rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(contract);

        await rig.ConnectAsync();
        Assert.Single(rig.Server.RequestsTo("/derivatives/api/v3/leveragepreferences"), r => Form(r)["symbol"] == "PF_ALTUSD" && Form(r)["maxLeverage"] == "2");
    }

    [Fact]
    public async Task Leverage_for_more_contracts_than_one_window_allows_is_refused_before_any_is_sent()
    {
        await using FuturesRig rig = new(leverage: 2m, provider: new InstrumentProviderConfig { LoadAll = true });
        AddCachedContracts(rig, 50);

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => rig.Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout));

        Assert.Contains("instrumentProvider.loadIds", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/derivatives/api/v3/leveragepreferences"));
    }

    [Fact]
    public async Task Contracts_named_in_load_ids_are_set_when_more_are_cached_than_one_window_allows()
    {
        await using FuturesRig rig = new(leverage: 2m);
        AddCachedContracts(rig, 200);

        await rig.ConnectAsync();

        RecordedRequest sent = Assert.Single(rig.Server.RequestsTo("/derivatives/api/v3/leveragepreferences"));
        Assert.Equal("PF_XBTUSD", Form(sent)["symbol"]);
    }

    [Fact]
    public async Task Load_ids_that_name_none_of_too_many_contracts_refuse_the_start()
    {
        await using FuturesRig rig = new(leverage: 2m,
            provider: new InstrumentProviderConfig { LoadIds = [MarketKey.Parse("bx-market:v2/KRAKEN/PF_NOSUCHUSD")] });
        AddCachedContracts(rig, 51);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => rig.Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout));

        Assert.Empty(rig.Server.RequestsTo("/derivatives/api/v3/leveragepreferences"));
    }

    [Fact]
    public async Task A_full_window_of_leverage_changes_stays_inside_the_venue_budget()
    {
        // The venue allows a cost of 500 every ten seconds: a leverage change costs 10 and an account read 2.
        // The stand-in forgets a charge half a second early, so that delivery jitter cannot fail the test.
        await using FuturesRig rig = new(leverage: 2m);
        AddCachedContracts(rig, 49);
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Queue<(TimeSpan At, int Cost)> spent = new();
        int refused = 0;
        StubResponse Charge(int cost, string body)
        {
            lock (spent)
            {
                while (spent.TryPeek(out var oldest) && clock.Elapsed - oldest.At >= TimeSpan.FromSeconds(9.5))
                {
                    spent.Dequeue();
                }

                if (spent.Sum(s => s.Cost) + cost > 500)
                {
                    refused++;
                    return StubResponse.Json("""{"result":"error","error":"apiLimitExceeded"}""");
                }

                spent.Enqueue((clock.Elapsed, cost));
                return StubResponse.Json(body);
            }
        }

        rig.Routes
            .On("PUT", "/derivatives/api/v3/leveragepreferences", _ => Charge(10, KrakenPayloads.LeveragePreferenceSet))
            .On("GET", "/derivatives/api/v3/accounts", _ => Charge(2, KrakenPayloads.Accounts));

        await rig.ConnectAsync();

        Assert.Equal(50, rig.Server.RequestsTo("/derivatives/api/v3/leveragepreferences").Count());
        Assert.Equal(0, refused);
    }

    private static void AddCachedContracts(FuturesRig rig, int count)
    {
        for (int i = 0; i < count; i++)
        {
            string symbol = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"PF_A{i}USD");
            rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(new CryptoPerpetual(new InstrumentSpec
            {
                Id = MarketKey.Parse($"bx-market:v2/KRAKEN/{symbol}"), RawSymbol = new Symbol(symbol),
                AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
                QuoteCurrency = Currencies.USD, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USD,
                PricePrecision = 2, SizePrecision = 2, PriceIncrement = new Price(0.01m, 2),
                SizeIncrement = new Quantity(0.01m, 2), MaxLeverage = 3,
            }));
        }
    }
}
