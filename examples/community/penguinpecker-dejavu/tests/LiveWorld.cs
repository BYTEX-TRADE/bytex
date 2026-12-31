using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.TradingRuntime;

namespace Penguinpecker.Dejavu.Tests;

/// <summary>What happens in a live test: who pays, who is silent, whose closed price is missing.</summary>
internal sealed record Scene
{
    public string[] Coins { get; init; } = World.Coins;

    /// <summary>Coins the feed follows for their prices although the month's list no longer has them.</summary>
    public string[] Leaving { get; init; } = [];

    public DejavuConfig Config { get; init; } = new();

    public Func<string, string, double> Funding { get; init; } = (_, _) => 0;

    public Func<string, DateTimeOffset, double> Drift { get; init; } = (_, _) => 1;

    public Func<MarketKey, DateTimeOffset, bool> Silent { get; init; } = (_, _) => false;

    public Func<MarketKey, DateTimeOffset, bool> Missing { get; init; } = (_, _) => false;

    /// <summary>How old prices are when they come in, because the program cannot keep up.</summary>
    public Func<DateTimeOffset, TimeSpan> Delay { get; init; } = _ => TimeSpan.Zero;

    /// <summary>Whether a question about the past stays unanswered: of which market or reading, and the how manieth time it is asked.</summary>
    public Func<MarketKey, int, bool> Lost { get; init; } = (_, _) => false;

    public decimal? Dvol { get; init; } = 40m;
}

/// <summary>
/// The strategy and the paper exchanges connected the way Paper.cs connects them, on a clock the test moves. Prices come every
/// thirty seconds, Bitcoin's every five, and the feed twenty seconds after a close. The world is the one of the backtests, a hundred days on.
/// </summary>
internal sealed class LiveWorld : IDisposable
{
    private readonly TestClock _clock;
    private readonly Scene _scene;
    private readonly World _prices = new();
    private readonly Dictionary<MarketKey, string> _markets = [];

    public LiveWorld(string directory, Scene scene, DateTimeOffset now, IDictionary<string, byte[]>? memory = null)
    {
        _scene = scene;
        _clock = new TestClock(UnixNanos.FromDateTimeOffset(now));
        Runtime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, _clock);
        foreach (string coin in scene.Coins.Union(scene.Config.RouterCoins).Union(scene.Leaving))
        {
            Add(Markets.Perpetual(Markets.Hub, coin), coin, 0.0005m);
        }

        foreach (string coin in scene.Config.RouterCoins)
        {
            Add(Markets.Spot(coin), coin, 0.001m);
            foreach (string venue in scene.Config.Venues.Skip(1))
            {
                Add(Markets.Perpetual(venue, coin), coin, 0.0005m);
            }
        }

        foreach (MarketKey reading in scene.Coins.Select(Markets.Crowd).Append(Markets.Dvol))
        {
            Runtime.Cache.AddInstrument(Markets.Reading(reading));
        }

        foreach (string id in new[] { "BINANCE", "BINANCE-SPOT", "BYBIT", "KUCOIN", "HYPERLIQUID" })
        {
            Runtime.AddDataClient(new Prices(new ClientId(id), Runtime.Services));
        }

        Runtime.AddDataClient(new Past(this, Runtime.Services));
        Runtime.MessageBus.Subscribe("events.order.*", m =>
        {
            if (m is OrderFilled fill && !fill.ClientOrderId.Value.StartsWith("RESTORED", StringComparison.Ordinal))
            {
                Fills.Add(fill);
            }
        });
        Strategy = new Dejavu(scene.Config with { StrategyId = new StrategyId("Dejavu-001"), ExternalOrderClaims = [.. _markets.Keys] });
        Runtime.ModuleHost.AddStrategy(Strategy);
        foreach (string venue in scene.Config.Venues)
        {
            PaperExchange exchange = new(new ClientId(venue + "-PAPER"), new PaperExchangeConfig { Venue = venue, StartingBalance = venue == Markets.Hub ? "700000 USDT" : "100000 USDT", StateFile = Path.Combine(directory, venue + ".json") }, Runtime.Services);
            Runtime.OrderCoordinator.RegisterClient(exchange);
            exchange.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            Runtime.OrderCoordinator.ReconcileMassStatus(exchange.GenerateMassStatusAsync(null, CancellationToken.None).GetAwaiter().GetResult()!);
        }

        if (memory is not null)
        {
            Runtime.Cache.SaveRuntimeModuleState(Strategy.RuntimeModuleId, memory);
            Strategy.Load();
        }

        Runtime.Start();
    }

    public TradingRuntime Runtime { get; }

    public Dejavu Strategy { get; }

    public List<OrderFilled> Fills { get; } = [];

    public DateTimeOffset Now => _clock.Timestamp.ToDateTimeOffset();

    public Dictionary<MarketKey, decimal> Positions => Runtime.Cache.PositionsOpen().GroupBy(p => p.MarketKey).ToDictionary(g => g.Key, g => g.Sum(p => p.SignedQuantity));

    public decimal Total => _scene.Config.Venues.Sum(Equity);

    /// <summary>Coins minus shorts over all exchanges, for a coin the crowd book does not hold.</summary>
    public decimal Unhedged(string coin) => Positions.Where(p => _markets[p.Key] == coin).Sum(p => p.Value);

    /// <summary>Longs less shorts of the crowd book, in dollars.</summary>
    public decimal NetCrowd => Positions.Where(p => p.Key.Venue.Value == Markets.Hub && Markets.IsPerpetual(p.Key)).Sum(p => p.Value * Runtime.Cache.QuoteTick(p.Key)!.Value.Mid.Value);

    public decimal GrossCrowd => Positions.Where(p => p.Key.Venue.Value == Markets.Hub && Markets.IsPerpetual(p.Key)).Sum(p => Math.Abs(p.Value) * Runtime.Cache.QuoteTick(p.Key)!.Value.Mid.Value);

    public decimal Equity(string venue) => Runtime.Portfolio.Account(new Venue(venue))!.BalanceTotal(Currencies.USDT)!.Value.Amount
        + (Runtime.Portfolio.UnrealizedPnls(new Venue(venue)).TryGetValue(Currencies.USDT, out Money open) ? open.Amount : 0m);

    public IDictionary<string, byte[]> Memory() => Strategy.Save();

    /// <summary>Lets time pass, five seconds at a time.</summary>
    public void Until(DateTimeOffset moment)
    {
        while (Now < moment)
        {
            DateTimeOffset next = Now.AddSeconds(5);
            IReadOnlyList<TimeEventHandler> due = _clock.AdvanceTime(UnixNanos.FromDateTimeOffset(next));
            Quote(next.Second % 30 == 0);

            if (next is { Minute: 0, Second: 20 } && next.Hour % 8 == 0)
            {
                Publish(next.AddSeconds(-20));
            }

            foreach (TimeEventHandler handler in due)
            {
                handler.Handle();
            }
        }
    }

    /// <summary>The computer sleeps: the clock jumps, and nothing came in meanwhile.</summary>
    public void Sleep(DateTimeOffset until)
    {
        foreach (TimeEventHandler handler in _clock.AdvanceTime(UnixNanos.FromDateTimeOffset(until)))
        {
            handler.Handle();
        }
    }

    public void Publish(DateTimeOffset close)
    {
        foreach ((MarketKey market, string coin) in _markets.Where(m => Markets.IsPerpetual(m.Key) && !_scene.Silent(m.Key, close)))
        {
            Runtime.MarketDataService.OnData(Payment(market, coin, close));
        }

        if (close.Hour == 0)
        {
            foreach (IData reading in _scene.Coins.Select(c => (IData)Ratio(c, close)).Concat(Options(close)))
            {
                Runtime.MarketDataService.OnData(reading);
            }
        }

        foreach ((MarketKey market, string coin) in _markets.Where(m => !_scene.Missing(m.Key, close)).OrderBy(m => m.Key == Markets.Perpetual(Markets.Hub, "BTC")))
        {
            Runtime.MarketDataService.OnData(Close(market, coin, close));
        }
    }

    public void Dispose() => Runtime.Dispose();

    private void Quote(bool all)
    {
        DateTimeOffset at = Now - _scene.Delay(Now);
        foreach ((MarketKey market, string coin) in _markets.Where(m => (all || m.Value == "BTC") && !_scene.Silent(m.Key, Now)))
        {
            Instrument instrument = Runtime.Cache.Instrument(market)!;
            decimal price = Price(coin, at);
            Quantity size = instrument.MakeQuantity(10_000_000m);
            Runtime.MarketDataService.OnData(new QuoteTick(market, instrument.MakePrice(price * 0.9999m), instrument.MakePrice(price * 1.0001m), size, size, UnixNanos.FromDateTimeOffset(at), _clock.Timestamp));
        }
    }

    private decimal Price(string coin, DateTimeOffset at) => _prices.Price(coin, (int)((at - World.Start).TotalHours / 8)) * (decimal)_scene.Drift(coin, at);

    private Bar Close(MarketKey market, string coin, DateTimeOffset at) => Markets.Bar(Markets.Closes(market), at.ToUnixTimeMilliseconds(), Price(coin, at), Price(coin, at), Price(coin, at), 1_000_000_000m);

    private static Bar Ratio(string coin, DateTimeOffset at)
    {
        decimal ratio = 1 + (Array.IndexOf(World.Coins, coin) * 0.2m);
        return Markets.Bar(Markets.Crowd(coin), at.ToUnixTimeMilliseconds(), ratio, ratio, ratio, 1m);
    }

    private IEnumerable<IData> Options(DateTimeOffset at) => _scene.Dvol is { } dvol ? [Markets.Bar(Markets.Dvol, at.ToUnixTimeMilliseconds(), dvol, dvol, dvol, 1m)] : [];

    private FundingRateUpdate Payment(MarketKey market, string coin, DateTimeOffset at) => new(market, (decimal)(_scene.Funding(market.Venue.Value, coin) / 365 / 3), null, UnixNanos.FromDateTimeOffset(at), _clock.Timestamp);

    private void Add(MarketKey market, string coin, decimal fee)
    {
        Runtime.Cache.AddInstrument(World.Describe(market, coin, fee));
        Runtime.Cache.AddInstrument(Markets.Reading(Markets.Closes(market)));
        _markets[market] = coin;
    }

    private sealed class Prices(ClientId id, TradingRuntimeServices services) : DataClientBase(id, null, services);

    /// <summary>The feed as far as the past goes: it answers what is asked of it at the start.</summary>
    private sealed class Past(LiveWorld world, TradingRuntimeServices services) : DataClientBase(Feed.Client, null, services)
    {
        private readonly Dictionary<MarketKey, int> _asked = [];

        public override Task RequestAsync(RequestCommand command, CancellationToken ct)
        {
            MarketKey about = command is RequestBars bars ? bars.CandleSeries.MarketKey : MarketKey.Parse(((RequestData)command).DataType.Metadata!["market"]);
            _asked[about] = _asked.GetValueOrDefault(about) + 1;
            if (world._scene.Lost(about, _asked[about]))
            {
                SendErrorResponse(command, "does not answer");
                return Task.CompletedTask;
            }

            DateTimeOffset from = command.Start!.Value.ToDateTimeOffset(), to = command.End!.Value.ToDateTimeOffset();
            List<IData> answer = [];
            for (DateTimeOffset at = World.Start; at <= to; at = at.AddHours(8))
            {
                switch (command)
                {
                    case var _ when at < from:
                        break;
                    case RequestBars { CandleSeries.MarketKey: { Venue.Value: Markets.ClosesVenue } key }:
                        MarketKey market = Markets.ClosedMarket(key);
                        if (!world._scene.Missing(market, at))
                        {
                            answer.Add(world.Close(market, world._markets[market], at));
                        }

                        break;
                    case RequestBars { CandleSeries.MarketKey: var key } when at.Hour == 0:
                        answer.AddRange(key == Markets.Dvol ? world.Options(at) : [Ratio(key.Symbol.Value[..^4], at)]);
                        break;
                    case RequestData request:
                        MarketKey paid = MarketKey.Parse(request.DataType.Metadata!["market"]);
                        answer.Add(world.Payment(paid, world._markets[paid], at));
                        break;
                }
            }

            SendResponse(command, command is RequestBars ? typeof(Bar) : typeof(FundingRateUpdate), answer);
            return Task.CompletedTask;
        }
    }
}
