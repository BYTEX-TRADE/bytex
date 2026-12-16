using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed class ArchiveJournalPrefixBoundaryTests
{
    [Fact]
    public async Task Sibling_stream_sharing_key_prefix_does_not_trigger_false_legacy_refusal()
    {
        MemoryObjectStore store = new();
        MarketArchive archive = new(store);

        MarketKey btcUsdt = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT");
        MarketKey btc = MarketKey.Parse("bx-market:v2/SIM/BTC");
        UnixNanos ts = UnixNanos.FromSeconds(1_700_000_000);

        QuoteTick qUsdt = new(btcUsdt, new Price(50_000m, 2), new Price(50_001m, 2), new Quantity(1m, 4), new Quantity(1m, 4), ts, ts);
        QuoteTick qBtc = new(btc, new Price(1m, 2), new Price(1.01m, 2), new Quantity(1m, 4), new Quantity(1m, 4), ts, ts);

        // Writing BTCUSDT first places keys under quotes/<safe(BTCUSDT)>/segments/*.parquet,
        // whose string prefix matches quotes/<safe(BTC)>.
        await archive.WriteQuoteTicksAsync([qUsdt]);
        await archive.WriteQuoteTicksAsync([qBtc]);

        IReadOnlyList<QuoteTick> readBtc = await archive.QuoteTicksAsync(btc);
        IReadOnlyList<QuoteTick> readUsdt = await archive.QuoteTicksAsync(btcUsdt);

        Assert.Equal([qBtc], readBtc);
        Assert.Equal([qUsdt], readUsdt);
    }
}
