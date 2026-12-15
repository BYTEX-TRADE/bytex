using System.IO.Compression;
using System.Text;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tardis;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Tardis;

// Why: the vendor publishes amounts "exactly as provided by exchanges' APIs", so on okex-swap an amount is a number of
// CONTRACTS. The OKX adapter publishes BTC-USDT-SWAP with sizes in base currency (one contract is ctVal 0.01 BTC), and
// its own live trade path converts with OkxVenue.FromVenueSize - the recorded SwapTrade of 300 contracts is three
// bitcoin. A historical trade read through this vendor for the same instrument has to come out the same size.
public sealed class TardisContractSizeTests
{
    private static readonly MarketKey _swap = MarketKey.Parse("bx-market:v2/OKX/BTC-USDT-SWAP");
    private static readonly UnixNanos _dayStart = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2026, 9, 25, 0, 0, 0, TimeSpan.Zero));

    // 300 contracts at 83772.6, the same trade as OkxPayloads.SwapTrade, as the vendor's okex-swap trades file carries it.
    private const string OkxSwapTradesCsv =
        "exchange,symbol,timestamp,local_timestamp,id,side,price,amount\n" +
        "okex-swap,BTC-USDT-SWAP,1790294400000000,1790294400100000,7000001,sell,83772.6,300\n";

    private static byte[] Gzip(string text)
    {
        using MemoryStream buffer = new();
        using (GZipStream gzip = new(buffer, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return buffer.ToArray();
    }

    private static async Task<Instrument> OkxSwapAsync()
    {
        Routes okx = new Routes()
            .On("GET", "/api/v5/public/instruments", _ => StubResponse.Json(OkxPayloads.SwapInstruments))
            .On("GET", "/api/v5/public/position-tiers", _ => StubResponse.Json(OkxPayloads.SwapTiers));
        await using LoopbackServer server = new(okx.Handle);
        using OkxHttp http = new(new OkxDataClientConfig { InstrumentType = OkxInstrumentType.Swap, BaseUrlHttp = server.HttpBase });
        OkxInstrumentProvider provider = new(http, OkxInstrumentType.Swap);
        await provider.LoadAllAsync(CancellationToken.None);
        return provider.Find(_swap)!;
    }

    [Fact(Skip = "BUG: #790 - Tardis amounts in contracts are used as base quantity")]
    public async Task An_okex_swap_trade_amount_in_contracts_comes_out_in_the_base_units_the_instrument_is_sized_in()
    {
        Instrument swap = await OkxSwapAsync();

        // The instrument the OKX adapter publishes: sized in BTC, a contract being 0.01 of one.
        Assert.Equal("0.01", swap.Info![OkxVenue.ContractValueInfo]);
        Assert.Equal(new Quantity(3m, swap.SizePrecision), OkxVenue.FromVenueSize(swap, 300m));

        await using LoopbackServer tardis = new(_ => StubResponse.Binary(Gzip(OkxSwapTradesCsv)));
        using TestTradingRuntime runtime = new();
        runtime.TradingRuntime.Cache.AddInstrument(swap);
        TardisDataClient client = new(
            new ClientId("TARDIS"),
            new TardisDataClientConfig { ApiKey = "test-key", BaseUrl = tardis.HttpBase + "/v1" },
            runtime.Services);

        IReadOnlyList<IData> trades = await client
            .LoadTradesAsync(_swap, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, CancellationToken.None)
            .WaitAsync(Wait.Timeout);

        Assert.Equal("/v1/okex-swap/trades/2026/09/25/BTC-USDT-SWAP.csv.gz", Assert.Single(tardis.Requests).Path);
        TradeTick trade = Assert.IsType<TradeTick>(Assert.Single(trades));

        client.Dispose();

        // Three bitcoin, as the live socket reports the same trade - not three hundred.
        Assert.Equal(3m, trade.Size.Value);
    }
}
