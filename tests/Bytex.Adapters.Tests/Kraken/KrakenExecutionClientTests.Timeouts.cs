using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Identifiers;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Fact]
    public async Task A_leverage_request_that_times_out_does_not_abort_the_connect()
    {
        using TestTradingRuntime runtime = new();
        KrakenFuturesExecutionClient client = new(new ClientId("KRAKEN"), new KrakenExecutionClientConfig
        {
            ProductType = KrakenProductType.Futures,
            ApiKey = Key,
            ApiSecret = Secret,
            Leverage = 3m,
            BaseUrlHttp = OfflineVenue.Origin,
            InstrumentProvider = new InstrumentProviderConfig { LoadIds = [_perp] },
        }, runtime.Services);
        int asked = 0;
        OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(OfflineVenue.Read<KrakenHttp>(client, "_http"), "_http")).Reply =
            request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/instruments", StringComparison.Ordinal)) { return KrakenPayloads.Instruments; }
                if (path.EndsWith("/feeschedules", StringComparison.Ordinal)) { return KrakenPayloads.FeeSchedules; }
                asked++;
                throw new TaskCanceledException("synthetic transport timeout");
            };
        await client.Instruments.LoadIdsAsync([_perp], CancellationToken.None);
        Assert.NotNull(client.Instruments.Find(_perp));
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(client, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.NotEqual(0, asked);
        client.Dispose();
    }
}
