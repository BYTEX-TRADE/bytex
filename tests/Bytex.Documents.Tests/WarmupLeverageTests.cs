using Bytex.Backtest;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class WarmupLeverageTests
{
    private const string LeveragedDocument = """
        {
          "schemaVersion": "2.0",
          "id": "warmup-leverage-check",
          "name": "Require 10x leverage across warm-up drain",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT-PERP" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "account": { "leverage": 10 },
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "avg", "type": "ind.ema", "params": { "period": 3 } },
            { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": "0.05" } } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "avg:bars" },
            { "from": "avg:value", "to": "gate:a" },
            { "from": "gate:out", "to": "buy:trigger" }
          ]
        }
        """;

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

    [Fact]
    public void FinishWarmup_enforces_leverage_before_replaying_held_back_live_bars()
    {
        StrategyDocument doc = DocumentJson.Deserialize(LeveragedDocument);
        Assert.True(new DocumentValidator().Validate(doc).IsValid);

        Instrument traded = Perp();
        CandleSeries series = Fixtures.MinuteBars(traded);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(traded, series, 12);

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "warmup-leverage" });
        engine.AddInstrument(traded);
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = doc,
            StrategyId = new StrategyId("Doc-001"),
            Environment = TradingEnvironment.Sandbox,
        });
        engine.AddStrategy(strategy);

        RequestBars? captured = null;
        engine.TradingRuntime.MessageBus.Register(Endpoints.MarketDataServiceRequest, msg =>
        {
            if (msg is RequestBars req)
            {
                captured = req;
            }
        });

        engine.Clock.SetTime(bars[5].EventTime);
        engine.TradingRuntime.Start();
        Assert.True(strategy.IsRunning);
        Assert.True(strategy.WarmupPending);

        // First live bar arrives before the venue reports its account; it is held back behind warm-up.
        strategy.HandleBar(bars[5]);
        Assert.NotNull(captured);
        Assert.True(strategy.IsRunning);

        // Venue reports a 1x margin account while warm-up history is still in flight.
        AccountState state = new(
            new AccountId("SIM-001"),
            AccountType.Margin,
            null,
            true,
            [AccountBalance.Of(new Money(10_000m, Currencies.USDT), Money.Zero(Currencies.USDT))],
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            Guid.NewGuid(),
            bars[5].EventTime,
            bars[5].EventTime);
        engine.Cache.AddAccount(new MarginAccount(state));

        // Warm-up completes with 2 historical bars so the held-back bar is the 3rd bar that initializes EMA(3) and triggers buy.
        engine.TradingRuntime.MessageBus.Publish(
            Topics.DataResponses(strategy.RuntimeModuleId),
            new DataResponse(
                captured!.CommandId,
                new ClientId("SIM"),
                Fixtures.Sim,
                typeof(Bar),
                bars.Take(2).Cast<IData>().ToList(),
                bars[5].EventTime,
                captured.Requester));

        Assert.Equal(ComponentState.Faulted, strategy.State);
        Assert.False(strategy.IsRunning);
        Assert.Empty(engine.Cache.Orders());
    }
}
