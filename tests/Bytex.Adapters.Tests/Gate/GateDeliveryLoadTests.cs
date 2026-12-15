using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;

namespace Bytex.Adapters.Tests.Gate;

// Why: GateDeliveryInstrumentProvider.LoadAllAsync excludes non-linear (inverse) contracts because inverse contract
// quantities cannot be expressed in base units without a price. LoadAsync previously omitted that check and published
// an inverse delivery contract when requested by id.
public sealed class GateDeliveryLoadTests
{
    [Fact]
    public async Task Single_delivery_lookup_excludes_inverse_contracts_and_loads_linear_ones()
    {
        const string inverseDelivery = """
            {"name":"BTC_USD_20261009","type":"inverse","underlying":"BTC_USD","in_delisting":false,
             "expire_time":1791532800,"order_price_round":"0.1","quanto_multiplier":"0.0001",
             "order_size_min":1,"order_size_max":1000000,"leverage_max":"100","maintenance_rate":"0.005",
             "maker_fee_rate":"-0.00015","taker_fee_rate":"0.00025","cycle":"BI-WEEKLY"}
            """;
        const string linearDelivery = """
            {"name":"BTC_USDT_20261009","type":"direct","underlying":"BTC_USDT","in_delisting":false,
             "expire_time":1791532800,"order_price_round":"0.1","quanto_multiplier":"0.0001",
             "order_size_min":1,"order_size_max":1000000,"leverage_max":"100","maintenance_rate":"0.005",
             "maker_fee_rate":"-0.00015","taker_fee_rate":"0.00025","cycle":"BI-WEEKLY"}
            """;

        Routes routes = new Routes()
            .On("GET", "/api/v4/delivery/usdt/contracts/BTC_USD_20261009", inverseDelivery)
            .On("GET", "/api/v4/delivery/usdt/contracts/BTC_USDT_20261009", linearDelivery);

        await using LoopbackServer server = new(routes.Handle);
        GateDeliveryInstrumentProvider provider = new(
            new GateHttp(new GateDataClientConfig { ProductType = GateProductType.Delivery, BaseUrlHttp = server.HttpBase }));

        MarketKey inverseId = MarketKey.Parse("bx-market:v2/GATE/BTC_USD_20261009");
        MarketKey linearId = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT_20261009");

        await provider.LoadAsync(inverseId, CancellationToken.None);
        await provider.LoadAsync(linearId, CancellationToken.None);

        Assert.Null(provider.Find(inverseId));
        Assert.IsType<CryptoFuture>(provider.Find(linearId));
        Assert.Equal(1, provider.Count);
    }
}
