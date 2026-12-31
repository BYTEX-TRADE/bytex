using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace CascadeGuard.Tests;

/// <summary>Hand-written minute bars and hourly funding, run through the real engine.</summary>
internal sealed class Scenario
{
    public const int Lookback = 10;

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly List<(decimal Open, decimal High, decimal Low, decimal Close)> _bars = [];
    private readonly List<(int BeforeBar, decimal Rate)> _funding = [];
    private decimal _price = 1000m;

    public string Settings { get; init; } = "";

    public IDictionary<string, byte[]>? State { get; init; }

    public bool ExpectFault { get; init; }

    public static NodeCatalog Catalog() => NodeCatalogComposer.Compose([new CascadeGuardPlugin()]);

    public static CurrencyPair Market() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT"), new Venue("SIM")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MakerFee = 0m,
        TakerFee = 0m,
    });

    /// <summary>Bars that end where they began, one unit either side.</summary>
    public Scenario Calm(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _bars.Add((_price, _price + 1m, _price - 1m, _price));
        }

        return this;
    }

    public Scenario Move(decimal change)
    {
        decimal close = _price + change;
        _bars.Add((_price, Math.Max(_price, close), Math.Min(_price, close), close));
        _price = close;
        return this;
    }

    /// <summary>A bar that swings both ways and closes where it opened.</summary>
    public Scenario Swing(decimal size)
    {
        _bars.Add((_price, _price + size, _price - size, _price));
        return this;
    }

    public Scenario Funding(decimal rate)
    {
        _funding.Add((_bars.Count, rate));
        return this;
    }

    public DocumentStrategy Run()
    {
        CurrencyPair market = Market();
        CandleSeries series = new(market.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "scenario",
            TradingRuntime = new() { Environment = TradingEnvironment.Backtest, LoadState = State is not null, SaveState = false },
        });
        engine.AddInstrument(market);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = market.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(_funding.Select(f => (IData)new FundingRateUpdate(market.Id, f.Rate, null, At(f.BeforeBar, 30), At(f.BeforeBar, 30))));
        engine.AddData(_bars.Select((b, i) => (IData)new Bar(series, market.MakePrice(b.Open), market.MakePrice(b.High), market.MakePrice(b.Low), market.MakePrice(b.Close), market.MakeQuantity(1000m), At(i + 1), At(i + 1))));
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = Document(), StrategyId = new StrategyId("Doc-001") }, Catalog());
        engine.AddStrategy(strategy);
        if (State is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, State);
        }

        engine.Run();
        Assert.Equal(ExpectFault, engine.GetResult().FaultedStrategies.Count > 0);
        return strategy;
    }

    private static UnixNanos At(int minute, int seconds = 0) => UnixNanos.FromDateTimeOffset(Start.AddMinutes(minute).AddSeconds(seconds));

    private string GuardSettings()
    {
        JsonObject settings = new() { ["lookback"] = Lookback, ["fast"] = 2, ["fundingWindow"] = 4, ["fundingHours"] = 1, ["cooldownBars"] = 5 };
        foreach ((string name, JsonNode? value) in JsonNode.Parse($"{{{Settings}}}")!.AsObject())
        {
            settings[name] = value?.DeepClone();
        }

        return settings.ToJsonString();
    }

    // Funding intervals are an hour, the shortest the node allows, so a scenario that needs funding spans hours of bars.
    private StrategyDocument Document() => DocumentJson.Deserialize($$"""
        {
          "schemaVersion": "2.0", "id": "scenario", "name": "Scenario",
          "metadata": { "runMode": "constant" },
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "funding", "type": "data.funding" },
            { "id": "guard", "type": "cascade.guard", "params": {{GuardSettings()}} },
            { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "gate", "type": "flow.gate" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "onlyWhenFlat": true } },
            { "id": "bail", "type": "act.close" }
          ],
          "edges": [
            { "from": "bars:bars", "to": "guard:bars" },
            { "from": "funding:rate", "to": "guard:funding" },
            { "from": "bars:close", "to": "always:a" },
            { "from": "always:out", "to": "gate:in" },
            { "from": "guard:safe", "to": "gate:enable" },
            { "from": "gate:out", "to": "buy:trigger" },
            { "from": "guard:tripped", "to": "bail:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """);
}
