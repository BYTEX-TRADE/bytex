using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Bybit;

// Why: BybitExecutionClient.ConnectAsync measures the venue's clock offset via BybitHttp.MeasureClockAsync,
// but Authenticate() previously computed the private WebSocket auth `expires` using raw DateTimeOffset.UtcNow.
// On a drifted host clock, private WS auth expired immediately or failed signature timing checks.
public sealed class BybitWsAuthClockTests
{
    [Fact]
    public async Task Private_websocket_auth_expires_uses_measured_venue_clock_offset()
    {
        // Simulate Bybit server clock 2 hours behind host UTC clock.
        long venueNowMs = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeMilliseconds();
        string instruments = BybitPayloads.LinearInstrumentsPage1.Replace("cursor-page-2", string.Empty, StringComparison.Ordinal);

        Routes routes = new Routes()
            .On("GET", BybitVenue.TimePath, BybitPayloads.Envelope($"{{\"timeSecond\":\"{venueNowMs / 1000}\",\"timeNano\":\"{venueNowMs * 1_000_000L}\"}}"))
            .On("GET", "/v5/market/instruments-info", instruments)
            .On("GET", "/v5/account/wallet-balance", BybitPayloads.Envelope("{\"list\":[]}"))
            .On("GET", "/v5/position/list", BybitPayloads.Envelope("{\"list\":[]}"))
            .On("GET", "/v5/order/realtime", BybitPayloads.Envelope("{\"list\":[]}"));

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        BybitExecutionClient client = new(new ClientId("BYBIT"), new BybitExecutionClientConfig
        {
            ProductType = BybitProductType.Linear,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            ApiKey = "k",
            ApiSecret = "s",
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);

        client.AttachSink(new RecordingExecutionSink());
        await client.ConnectAsync(CancellationToken.None);
        WsSession session = await server.NextSessionAsync();
        using JsonDocument auth = JsonDocument.Parse(await session.ReceiveTextAsync());
        long sentExpires = auth.RootElement.GetProperty("args")[1].GetInt64();

        long expectedExpires = venueNowMs + (long)BybitVenue.AuthExpiry.TotalMilliseconds;
        Assert.True(Math.Abs(sentExpires - expectedExpires) < 10_000, $"sentExpires={sentExpires}, expected~={expectedExpires}");

        await client.DisconnectAsync(CancellationToken.None);
    }
}
