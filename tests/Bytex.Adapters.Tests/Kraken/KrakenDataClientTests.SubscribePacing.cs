using System.Diagnostics;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Kraken;

// Why: the public spot socket takes 50 subscribe messages at once. Of 150 sent back to back it acknowledged 49 and
// answered 100 "Exceeded msg rate" (the other one was an unsupported pair), measured 2027-01-01. A refused
// subscription is only logged, so those instruments stay silent until the next reconnection, which asks for
// everything in one burst again.
public sealed partial class KrakenDataClientTests
{
    [Fact]
    public async Task Spot_subscriptions_sent_in_a_burst_stay_within_the_venues_message_allowance()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        Stopwatch elapsed = Stopwatch.StartNew();
        for (int i = 0; i < 51; i++)
        {
            await rig.Client.SubscribeAsync(Commands.Quotes(MarketKey.Parse($"bx-market:v2/KRAKEN/T{i}-USD")), CancellationToken.None);
        }

        for (int i = 0; i < 51; i++)
        {
            await rig.NextRequestAsync();
        }

        // The venue's allowance is 50 in a second; a little is left for timer resolution.
        Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(0.9), $"51 subscriptions arrived within {elapsed.Elapsed}.");
    }
}
