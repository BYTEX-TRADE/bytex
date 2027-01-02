using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Fact]
    public async Task A_leverage_request_that_times_out_does_not_abort_the_connect()
    {
        using TestTradingRuntime runtime = new();
        BitgetExecutionClient client = new(new ClientId("BITGET"), new BitgetExecutionClientConfig
        {
            ProductType = BitgetProductType.UsdtFutures,
            ApiKey = Key,
            ApiSecret = Secret,
            ApiPassphrase = Passphrase,
            Leverage = 3m,
            BaseUrlHttp = OfflineVenue.Origin,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        runtime.TradingRuntime.Cache.AddInstrument(OtherPerpetual(1, Currencies.USDT));
        int asked = 0;
        OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(OfflineVenue.Read<BitgetHttp>(client, "_http"), "_http")).Reply =
            _ =>
            {
                asked++;
                throw new TaskCanceledException("synthetic transport timeout");
            };
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(client, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.NotEqual(0, asked);
        client.Dispose();
    }
}
