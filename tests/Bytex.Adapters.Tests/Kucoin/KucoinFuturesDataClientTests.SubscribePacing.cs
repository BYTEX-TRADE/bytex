using System.Diagnostics;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Kucoin;

// Why: KuCoin takes 100 client messages per 10 seconds on a connection. The 101st of a burst is answered 509
// "exceed max permits per second" and the connection is closed with 1000 "Bye" (measured 2027-01-01). The client
// asks for every topic again when it reconnects, so an unpaced replay is closed the same way, for good.
public sealed partial class KucoinFuturesDataClientTests
{
    [Fact]
    public async Task Futures_subscriptions_sent_in_a_burst_stay_within_the_venues_message_allowance()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        Stopwatch elapsed = Stopwatch.StartNew();
        for (int i = 0; i < 101; i++)
        {
            await rig.Client.SubscribeAsync(Commands.Quotes(MarketKey.Parse($"bx-market:v2/KUCOIN/T{i}-USDT")), CancellationToken.None);
        }

        for (int i = 0; i < 101; i++)
        {
            await rig.NextControlAsync();
        }

        // The first allowance ends ten seconds after the first message; a second is left for timer resolution.
        Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(9), $"101 messages arrived within {elapsed.Elapsed}.");
    }
}
