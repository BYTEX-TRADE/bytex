using System.Diagnostics;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Bitget;

// Why: Bitget takes 50 subscribe messages on a connection in five seconds and discards the excess
// (https://www.bitget.com/api-doc/classic/quickStart/websocket-intro). Of 120 sent back to back the public socket
// acknowledged 49 and answered 71 30006 "request too many", measured 2027-01-01. A refused subscription is only
// logged, so those instruments stay silent until the next reconnection.
public sealed partial class BitgetDataClientTests
{
    [Fact]
    public async Task Subscriptions_sent_in_a_burst_stay_within_the_venues_message_allowance()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        Stopwatch elapsed = Stopwatch.StartNew();
        for (int i = 0; i < 51; i++)
        {
            await rig.Client.SubscribeAsync(Commands.Quotes(MarketKey.Parse($"bx-market:v2/BITGET/T{i}USDT")), CancellationToken.None);
        }

        for (int i = 0; i < 51; i++)
        {
            await rig.NextControlMessageAsync();
        }

        // The venue's allowance is 50 in five seconds; a little is left for timer resolution.
        Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(4.5), $"51 subscriptions arrived within {elapsed.Elapsed}.");
    }
}
