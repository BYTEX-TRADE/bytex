using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: risk.exposure is the cap a document puts on how much it holds, and its cap is written in the quote currency.
// What is pinned here is that the exposure it reads is in that currency too, so the cap binds at the amount written.
public sealed class ExposureNodeTests
{
    /// <summary>Inverse perpetual as Bybit lists BTCUSD: quoted in USD, one contract is one dollar, margined and settled in BTC.</summary>
    private static CryptoPerpetual InversePerp() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSD-PERP"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USD,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.BTC,
        IsInverse = true,
        PricePrecision = 1,
        SizePrecision = 0,
        PriceIncrement = new Price(0.5m, 1),
        SizeIncrement = new Quantity(1m, 0),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    /// <summary>A long of a fixed number of contracts, and a cap on the exposure beside it.</summary>
    private static string Document(string marketKey, decimal contracts, decimal cap) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "exposure-cap",
          "name": "Hold a long under a cap",
          "instruments": [ { "ref": "primary", "marketKey": "{{marketKey}}" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "avg", "type": "ind.ema", "params": { "period": 3 } },
            { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "size", "type": "level.pinned", "params": { "price": "{{contracts}}" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true } },
            { "id": "cap", "type": "risk.exposure", "params": { "maxNotional": "{{cap}}" } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "avg:bars" },
            { "from": "avg:value", "to": "gate:a" },
            { "from": "gate:out", "to": "buy:trigger" },
            { "from": "size:price", "to": "buy:quantity" }
          ]
        }
        """;

    [Fact]
    public void An_inverse_position_is_measured_in_the_quote_currency_the_cap_is_written_in()
    {
        CryptoPerpetual traded = InversePerp();
        StrategyDocument document = DocumentJson.Deserialize(Document(traded.Id.ToString(), contracts: 1000m, cap: 500m));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        CandleSeries candleSeries = Fixtures.MinuteBars(traded);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "exposure-cap" });
        engine.AddInstrument(traded);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(1m, Currencies.BTC)],
            DefaultLeverage = 1m,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.BTC)),
            BarVolumeShare = null,
        });
        engine.AddData(Fixtures.RandomWalkBars(traded, candleSeries, 40).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        // 1,000 one-dollar contracts are 1,000 USD of exposure at any price, twice the 500 USD cap.
        Assert.Equal(1000m, engine.TradingRuntime.Portfolio.NetPosition(traded.Id));
        Assert.Equal(1000m, (decimal)strategy.LastValues["cap:exposure"]!);
        Assert.False((bool)strategy.LastValues["cap:ok"]!);
    }
}
