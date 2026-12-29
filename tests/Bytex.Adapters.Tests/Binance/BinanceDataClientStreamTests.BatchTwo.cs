using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceDataClientStreamTests
{
    [Fact]
    public async Task Issue5595_BatchTwo_Bursts_are_combined_and_paced_per_socket()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        var symbols = Enumerable.Range(1, 430).Select(n => $"TEST{n}USDT").ToList();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        List<string> received = [];
        List<long> times = [];
        async Task CollectAsync()
        {
            while (received.Count < symbols.Count)
            {
                string control = await rig.NextControlMessageAsync();
                Assert.StartsWith("SUBSCRIBE ", control);
                times.Add(elapsed.ElapsedMilliseconds);
                received.AddRange(control[10..].Split(','));
            }
        }
        var collect = CollectAsync();
        foreach (var name in symbols)
        {
            var topic = Commands.Quotes(MarketKey.Parse($"bx-market:v2/BINANCE/{name}"));
            await rig.Client.SubscribeAsync(topic, default);
            await rig.Client.SubscribeAsync(topic, default);
        }
        await collect;
        Assert.Equal(symbols.Select(s => s.ToLowerInvariant() + "@bookTicker").Order(), received.Order());
        Assert.True(times.Count >= 9);
        for (int i = 5; i < times.Count; i++)
        {
            Assert.True(times[i] - times[i - 5] >= 1000, "Six subscription messages arrived within one second");
        }
    }
}
