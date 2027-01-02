using System.Text.Json;
using Bytex.Adapters.Binance;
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

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceRecordedTests
{
    [Fact]
    public async Task A_leverage_request_that_times_out_does_not_abort_the_connect()
    {
        using Fixture f = new(Usd, leverage: 3m);
        f.Reply = _ => throw new TaskCanceledException("synthetic transport timeout");
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.NotEmpty(f.Calls);
    }

    [Fact]
    public async Task Cancelling_the_connect_still_stops_the_leverage_requests()
    {
        using Fixture f = new(Usd, leverage: 3m);
        using CancellationTokenSource stop = new();
        f.Reply = _ =>
        {
            stop.Cancel();
            throw new TaskCanceledException("synthetic transport timeout");
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "ApplyLeverageAsync")(stop.Token));
    }

    [Fact]
    public async Task A_margin_bracket_request_that_times_out_does_not_lose_the_instrument_list()
    {
        using BinanceHttp http = new(new BinanceDataClientConfig
        {
            AccountType = Usd, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin,
        }, null);
        OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Reply = request => request.RequestUri!.AbsolutePath switch
        {
            "/fapi/v1/exchangeInfo" => BinancePayloads.FuturesExchangeInfo,
            "/fapi/v1/time" => """{"serverTime":1700000000000}""",
            _ => throw new TaskCanceledException("synthetic transport timeout"),
        };
        BinanceInstrumentProvider provider = new(http, Usd, new InstrumentProviderConfig { LoadAll = true }, null);
        await provider.LoadAllAsync(CancellationToken.None);
        Assert.NotEmpty(provider.GetAll());
    }
}
