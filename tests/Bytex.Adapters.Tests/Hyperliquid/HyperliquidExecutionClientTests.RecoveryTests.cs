using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidExecutionClientTests
{
    [Theory]
    [InlineData(2, false)]
    [InlineData(4, true)]
    public async Task Issue3353_Cached_contract_is_validated_and_receives_permitted_leverage(int leverage, bool excessive)
    {
        await using Rig rig = new(leverage: leverage);
        var contract = new CryptoPerpetual(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/HYPERLIQUID/ALT-PERP"), RawSymbol = new Symbol("ALT"),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USD, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USD,
            PricePrecision = 2, SizePrecision = 2, PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.01m, 2), MaxLeverage = 3,
            Info = new Dictionary<string, string>
            {
                [HyperliquidVenue.AssetIndexInfo] = "91", [HyperliquidVenue.SizeDecimalsInfo] = "2",
                [HyperliquidVenue.MaxLeverageInfo] = "3"
            },
        });
        rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(contract);

        if (excessive)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(rig.ConnectAsync);
            Assert.Empty(rig.Actions());
            return;
        }
        await rig.ConnectAsync();
        Assert.Single(rig.Actions(), a => a.GetProperty("asset").GetInt32() == 91 && a.GetProperty("leverage").GetInt32() == 2);
    }

}
