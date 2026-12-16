using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a document could never ask for more than its free balance could buy outright, whatever leverage the venue
// granted. That made the setting mean nothing a user could see and put liquidation out of reach of anything a
// document does. What is pinned here is that leverage now moves the size a document can take, and that a cash
// account is left exactly where it was.
public sealed class LeverageSizingTests
{
    private const decimal Balance = 10_000m;

    /// <summary>Linear perpetual settled in USDT, 5% initial margin: the instrument leverage is about.</summary>
    private static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT-PERP"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    /// <summary>One entry that asks for far more than the balance could buy outright, so only the cap decides.</summary>
    private static string Document(string marketKey) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "leverage-sizing",
          "name": "Size one entry",
          "instruments": [ { "ref": "primary", "marketKey": "{{marketKey}}" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "avg", "type": "ind.ema", "params": { "period": 3 } },
            { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "notional", "value": "10000000" } } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "avg:bars" },
            { "from": "avg:value", "to": "gate:a" },
            { "from": "gate:out", "to": "buy:trigger" }
          ]
        }
        """;

    /// <summary>The notional the position opened with, which is what the cap decides.</summary>
    private static decimal Notional(decimal leverage, AccountType accountType = AccountType.Margin, Instrument? instrument = null)
    {
        Instrument traded = instrument ?? Perp();
        StrategyDocument document = DocumentJson.Deserialize(Document(traded.Id.ToString()));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        CandleSeries candleSeries = Fixtures.MinuteBars(traded);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "leverage-sizing" });
        engine.AddInstrument(traded);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = accountType,
            StartingBalances = [new Money(Balance, Currencies.USDT)],
            DefaultLeverage = leverage,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(Fixtures.RandomWalkBars(traded, candleSeries, 40).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        Position position = Assert.Single(engine.TradingRuntime.Cache.Positions());
        return position.PeakQuantity.Value * position.AvgPxOpen;
    }

    [Fact]
    public void Without_leverage_a_document_cannot_ask_for_more_than_its_balance()
    {
        // 5% initial margin at 1x still means the whole balance backs the position outright: a leverage of one is not
        // a licence to post a twentieth of the notional.
        Assert.InRange(Notional(1m) / Balance, 0.95m, 1m);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    public void Leverage_moves_what_a_document_can_take(decimal leverage)
    {
        // The balance carries the leverage it was granted, less a little left for commission. Before this the answer
        // was the same at every leverage, which is what made the setting meaningless.
        decimal multiple = Notional(leverage) / Balance;

        Assert.InRange(multiple, leverage * 0.95m, leverage);
    }

    [Fact]
    public void A_cash_account_is_left_exactly_where_it_was()
    {
        // Nothing lends on a cash account, whatever a venue's default leverage says, so a spot document sizes as it
        // always did.
        decimal one = Notional(1m, AccountType.Cash, Fixtures.BtcUsdt());
        decimal ten = Notional(10m, AccountType.Cash, Fixtures.BtcUsdt());

        Assert.Equal(one, ten);
        Assert.InRange(one / Balance, 0.95m, 1m);
    }

    [Fact]
    public void Linear_contract_multiplier_scales_notional_risk_ceiling_and_buying_power()
    {
        CryptoPerpetual contract = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("IDX-PERP"), Fixtures.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 0,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(1m, 0),
            Multiplier = new Quantity(10m, 0),
            MarginInit = 0.10m,
            MarginMaint = 0.05m,
        });

        CandleSeries series = Fixtures.MinuteBars(contract);
        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<Bar> flatBars = Enumerable.Range(1, 10)
            .Select(i =>
            {
                UnixNanos ts = start.AddNanos(i * series.Spec.IntervalNanos);
                return new Bar(series, contract.MakePrice(100m), contract.MakePrice(100m), contract.MakePrice(100m), contract.MakePrice(100m), contract.MakeQuantity(1000m), ts, ts);
            })
            .ToList();

        decimal RunSizing(string sizingJson, decimal leverage = 1m)
        {
            string docJson = $$"""
                {
                  "schemaVersion": "2.0",
                  "id": "multiplier-sizing",
                  "name": "Multiplier sizing",
                  "instruments": [ { "ref": "primary", "marketKey": "{{contract.Id}}" } ],
                  "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
                  "nodes": [
                    { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                    { "id": "stopLevel", "type": "level.pinned", "params": { "price": "95" } },
                    { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                    { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": {{sizingJson}} } }
                  ],
                  "edges": [
                    { "from": "bars:close", "to": "gate:a" },
                    { "from": "gate:out", "to": "buy:trigger" },
                    { "from": "stopLevel:price", "to": "buy:stop" }
                  ]
                }
                """;

            StrategyDocument document = DocumentJson.Deserialize(docJson);
            using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "multiplier-sizing" });
            engine.AddInstrument(contract);
            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = Fixtures.Sim,
                AccountType = AccountType.Margin,
                StartingBalances = [new Money(100_000m, Currencies.USDT)],
                DefaultLeverage = leverage,
                FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
            });
            engine.AddData(flatBars.Cast<IData>());
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
            engine.AddStrategy(strategy);
            engine.Run();

            Position position = Assert.Single(engine.TradingRuntime.Cache.Positions());
            return position.PeakQuantity.Value;
        }

        // At price 100 and Multiplier 10, 1 contract has notional value 1,000 USDT and 50 USDT risk for a 5-point stop.
        Assert.Equal(20m, RunSizing("""{ "mode": "notional", "value": "20000" }""", leverage: 10m));
        Assert.Equal(5m, RunSizing("""{ "mode": "notional", "value": "50000", "maxNotional": "5000" }""", leverage: 10m));
        Assert.Equal(10m, RunSizing("""{ "mode": "percentOfBalance", "value": "10" }""", leverage: 10m));
        Assert.Equal(20m, RunSizing("""{ "mode": "riskPercent", "value": "1" }""", leverage: 10m));
        Assert.Equal(99m, RunSizing("""{ "mode": "notional", "value": "1000000" }""", leverage: 1m));
    }
}
