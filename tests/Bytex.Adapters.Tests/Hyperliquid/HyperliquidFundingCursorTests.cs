using System.Text;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed class HyperliquidFundingCursorTests
{
    [Fact]
    public async Task FetchFundingRatesAsync_breaks_when_full_page_timestamps_do_not_advance_cursor()
    {
        int calls = 0;
        long staleMs = 1_700_000_000_000L;
        long startMs = staleMs + 3_600_000L;
        long endMs = startMs + 7_200_000L;

        StringBuilder sb = new("[");
        for (int i = 0; i < HyperliquidVenue.FundingPage; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($"{{\"coin\":\"BTC\",\"fundingRate\":\"0.0001\",\"premium\":\"0\",\"time\":{staleMs}}}");
        }
        sb.Append(']');
        string stalePage = sb.ToString();

        await using LoopbackServer server = new(_ =>
        {
            calls++;
            if (calls > 5)
            {
                return StubResponse.Error(500, "infinite pagination loop detected");
            }
            return StubResponse.Json(stalePage);
        });
        using HyperliquidHttp http = new(new HyperliquidDataClientConfig { BaseUrlHttp = server.HttpBase });

        IReadOnlyList<FundingRateUpdate> rates = await HyperliquidHistory.FetchFundingRatesAsync(
            http,
            MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC-PERP"),
            startMs,
            endMs,
            CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.Empty(rates);
    }
}
