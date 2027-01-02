using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateRecordedDataTests
{
    [Theory]
    [InlineData("0", "1", "101", "1")]
    [InlineData("100", "1", "0", "1")]
    [InlineData("100", "0", "101", "1")]
    [InlineData("100", "1", "101", "0")]
    public async Task Issue2792_One_sided_spot_ticker_does_not_replace_a_valid_quote(string bid, string bidSize, string ask, string askSize)
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(default);
        await f.Messages($$$"""
            {"channel":"spot.book_ticker","event":"update","result":{"s":"BTC_USDT","t":1700000000000,
             "b":"{{{bid}}}","B":"{{{bidSize}}}","a":"{{{ask}}}","A":"{{{askSize}}}"}}
            """);
        Assert.Empty(f.Sink.TakeData());
        await f.Messages("""
            {"channel":"spot.book_ticker","event":"update","result":{"s":"BTC_USDT","t":1700000000001,
             "b":"100","B":"2","a":"101","A":"4"}}
            """);
        var quote = Assert.IsType<QuoteTick>(Assert.Single(f.Sink.TakeData()));
        Assert.Equal((100m, 2m, 101m, 4m), (quote.Bid.Value, quote.BidSize.Value, quote.Ask.Value, quote.AskSize.Value));
    }
}
