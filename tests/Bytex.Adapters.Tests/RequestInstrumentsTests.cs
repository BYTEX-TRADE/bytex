using Bytex.Adapters.Bitget;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;

namespace Bytex.Adapters.Tests;

public sealed class RequestInstrumentsTests
{
    [Theory]
    [InlineData("Bitget.spot", "bx-market:v2/BITGET/BTCUSDT")]
    [InlineData("Bybit.spot", "bx-market:v2/BYBIT/BTCUSDT")]
    [InlineData("Gate.spot", "bx-market:v2/GATE/BTC_USDT")]
    [InlineData("Gate.futures", "bx-market:v2/GATE/BTC_USDT")]
    [InlineData("Gate.delivery", "bx-market:v2/GATE/BTC_USDT_20261009")]
    [InlineData("Hyperliquid.perpetuals", "bx-market:v2/HYPERLIQUID/BTC-PERP")]
    [InlineData("Kraken.spot", "bx-market:v2/KRAKEN/BTC-USD")]
    [InlineData("Kraken.futures", "bx-market:v2/KRAKEN/PF_XBTUSD")]
    [InlineData("Kucoin.spot", "bx-market:v2/KUCOIN/BTC-USDT")]
    [InlineData("Kucoin.futures", "bx-market:v2/KUCOIN/XBTUSDT-PERP")]
    [InlineData("Okx.spot", "bx-market:v2/OKX/BTC-USDT")]
    public async Task Requesting_a_venues_instruments_announces_its_listing(string family, string listed)
    {
        await using LoopbackServer server = new(Listings().Handle);
        using TestTradingRuntime runtime = new();
        DataClientBase client = Client(family, server, runtime);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        Guid id = Guid.NewGuid();

        await client.RequestAsync(new RequestInstruments(client.Venue!.Value, null, id, TestTradingRuntime.Now), default);

        DataResponse response = await sink.NextResponseAsync();
        Assert.Equal(id, response.CorrelationId);
        Assert.Null(response.Error);
        Assert.Equal(typeof(Instrument), response.DataType);

        Assert.Contains(MarketKey.Parse(listed), sink.Instruments.Select(i => i.Id));
        client.Dispose();
    }

    [Fact]
    public async Task Requesting_a_venues_instruments_keeps_to_the_configured_filters()
    {
        await using LoopbackServer server = new(Listings().Handle);
        using TestTradingRuntime runtime = new();
        KrakenDataClient client = new(new ClientId("KRAKEN"), new()
        {
            BaseUrlHttp = server.HttpBase,
            InstrumentProvider = new() { Filters = new Dictionary<string, string> { ["quote"] = "BTC" } },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);

        await client.RequestAsync(new RequestInstruments(client.Venue!.Value, null, Guid.NewGuid(), TestTradingRuntime.Now), default);

        Assert.Null((await sink.NextResponseAsync()).Error);

        // The listing has one tradable pair quoted in bitcoin, ETH/XBT, beside three quoted in dollars.
        Assert.Equal(MarketKey.Parse("bx-market:v2/KRAKEN/ETH-BTC"), Assert.Single(sink.Instruments).Id);
        client.Dispose();
    }

    private static Routes Listings() => new Routes()
        .On("GET", BitgetInstrumentProvider.SpotSymbolsPath, BitgetPayloads.SpotSymbols)
        .On("GET", "/v5/market/instruments-info", BybitPayloads.SpotInstruments)
        .On("GET", "/api/v4/spot/currency_pairs", GatePayloads.CurrencyPairs)
        .On("GET", "/api/v4/futures/usdt/contracts", GatePayloads.FuturesContracts)
        .On("GET", "/api/v4/delivery/usdt/contracts", GatePayloads.DeliveryContracts)
        .On("POST", HyperliquidVenue.InfoPath, HyperliquidPayloads.Meta)
        .On("GET", "/0/public/AssetPairs", KrakenPayloads.AssetPairs)
        .On("GET", "/derivatives/api/v3/instruments", KrakenPayloads.Instruments)
        .On("GET", "/api/v2/symbols", KucoinPayloads.Symbols)
        .On("GET", "/api/v1/contracts/active", KucoinPayloads.FuturesContracts)
        .On("GET", "/api/v5/public/instruments", OkxPayloads.SpotInstruments);

    private static DataClientBase Client(string family, LoopbackServer server, TestTradingRuntime runtime) => family switch
    {
        "Bitget.spot" => new BitgetDataClient(new ClientId("BITGET"), new() { ProductType = BitgetProductType.Spot, BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Bybit.spot" => new BybitDataClient(new ClientId("BYBIT"), new() { ProductType = BybitProductType.Spot, BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Gate.spot" => new GateDataClient(new ClientId("GATE"), new() { BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Gate.futures" => new GateFuturesDataClient(new ClientId("GATEFUTURES"), new() { ProductType = GateProductType.Futures, BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Gate.delivery" => new GateDeliveryDataClient(new ClientId("GATEDELIVERY"), new() { ProductType = GateProductType.Delivery, BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Hyperliquid.perpetuals" => new HyperliquidDataClient(new ClientId("HYPERLIQUID"), new() { BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Kraken.spot" => new KrakenDataClient(new ClientId("KRAKEN"), new() { BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Kraken.futures" => new KrakenFuturesDataClient(new ClientId("KRAKENFUTURES"), new() { ProductType = KrakenProductType.Futures, BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Kucoin.spot" => new KucoinDataClient(new ClientId("KUCOIN"), new() { BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Kucoin.futures" => new KucoinFuturesDataClient(new ClientId("KUCOINFUTURES"), new() { ProductType = KucoinProductType.Futures, BaseUrlHttp = server.HttpBase }, runtime.Services),
        "Okx.spot" => new OkxDataClient(new ClientId("OKX"), new() { InstrumentType = OkxInstrumentType.Spot, BaseUrlHttp = server.HttpBase }, runtime.Services),
        _ => throw new InvalidOperationException(family),
    };
}
