using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Adapters;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Microsoft.Extensions.Logging;

namespace Penguinpecker.Dejavu;

public sealed record PaperExchangeConfig : ExecutionClientConfig
{
    public required string Venue { get; init; }

    /// <summary>What the account holds the first time, as "100000 USDT". Afterwards the state file knows better.</summary>
    public required string StartingBalance { get; init; }

    /// <summary>Where balances and positions are kept between runs.</summary>
    public string? StateFile { get; init; }

    /// <summary>The coins whose whole order book is followed. The others fill at the best price on offer, for as much as is there.</summary>
    public IReadOnlyList<string> Books { get; init; } = [];
}

public sealed class PaperExchangeFactory : IExecutionClientFactory
{
    public string Name => PaperExchange.FactoryName;

    public Type ConfigType => typeof(PaperExchangeConfig);

    public IExecutionClient Create(ClientId clientId, ExecutionClientConfig config, TradingRuntimeServices services) =>
        new PaperExchange(clientId, (PaperExchangeConfig)config, services);
}

/// <summary>
/// The engine's simulated exchange on live prices. It differs from the engine's own sandbox in what this strategy cannot do
/// without: cash can be moved between two of them, and each remembers its balances and positions when the program ends.
/// Orders in the large coins fill against the exchange's real order book, level by level.
/// </summary>
public sealed class PaperExchange : ExecutionClientBase, IExecutionClientSink
{
    public const string FactoryName = "DEJAVU-PAPER";
    public const decimal Leverage = 3m;

    private readonly PaperExchangeConfig _config;
    private readonly SimulatedExchange _exchange;
    private readonly BacktestExecutionClient _inner;
    private readonly Saved? _saved;
    private readonly List<(string Topic, Action<object> Handler)> _subscriptions = [];
    private readonly List<(OrderStatusReport Order, FillReport Fill)> _restored = [];
    private readonly Treasury _treasury;

    // The feed repeats itself after a restart, on purpose. What was booked already is decided here, beside the money.
    private readonly Dictionary<string, long> _paidThrough;
    private readonly Dictionary<string, long> _heldSince;
    private readonly List<FundingRateUpdate> _owed = [];
    private readonly HashSet<MarketKey> _priced = [];
    private readonly List<Holding> _ended = [];
    private readonly long _opened;
    private bool _changed;

    public PaperExchange(ClientId clientId, PaperExchangeConfig config, TradingRuntimeServices services)
        : base(clientId, new Venue(config.Venue), new AccountId($"{config.Venue}-001"), AccountType.Margin, null, OmsType.Netting, services)
    {
        _config = config;
        _saved = config.StateFile is { } path && File.Exists(path) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) : null;
        _paidThrough = _saved?.PaidThrough ?? [];
        _heldSince = _saved?.HeldSince ?? [];
        _opened = _saved?.Opened ?? services.Clock.Timestamp.Value;
        _treasury = new Treasury { Through = _saved?.MovedThrough ?? 0 };
        _exchange = new SimulatedExchange(
            new SimulatedVenueConfig
            {
                Venue = Venue,
                AccountType = AccountType.Margin,
                OmsType = OmsType.Netting,
                StartingBalances = _saved is null ? [Money.Parse(config.StartingBalance)] : [.. _saved.Balances.Select(b => new Money(b.Value, Currency.FromCode(b.Key)))],
                DefaultLeverage = Leverage,
                LiveBook = true,
                Modules = [_treasury],
            },
            services);
        _inner = new BacktestExecutionClient(_exchange, services);
        _inner.AttachSink(this);
    }

    /// <summary>Every payment this account made or took for holding a perpetual since the program started.</summary>
    public IReadOnlyList<FundingPayment> Funding => _exchange.FundingPayments;

    public override Task ConnectAsync(CancellationToken ct)
    {
        foreach (Instrument instrument in Services.Cache.Instruments(Venue))
        {
            _exchange.AddInstrument(instrument);
        }

        foreach (Holding held in _saved?.Positions ?? [])
        {
            Restore(held);
        }

        Subscribe($"data.quotes.{Venue}.*", m => OnMarket(() => Follow((QuoteTick)m)));
        Subscribe($"data.funding.{Venue}.*", m => OnMarket(() => Pay((FundingRateUpdate)m)));
        // Two books a second and only a few in all. Binance hangs up on whoever asks faster, and after a lost connection the
        // engine's adapter downloads every book again before it goes on listening: with thirty, Binance hangs up meanwhile.
        Queue<MarketKey> books = new(_config.Books.SelectMany(c => new[] { Markets.Spot(c), Markets.Perpetual(Venue.Value, c) }).Where(_exchange.Instruments.ContainsKey));
        string timer = $"paper-books-{Venue}";
        Services.Clock.SetTimer(timer, TimeSpan.FromMilliseconds(500), callback: _ =>
        {
            if (books.TryDequeue(out MarketKey market))
            {
                Services.MessageBus.Send(Endpoints.MarketDataServiceExecute, new SubscribeOrderBookDeltas(market, BookType.L2, 0, DataClientOf(market), Guid.NewGuid(), Services.Clock.Timestamp));
            }
            else
            {
                Services.Clock.CancelTimer(timer);
            }
        });

        _exchange.InitializeAccount();
        NotifyConnected();
        return Task.CompletedTask;
    }

    /// <summary>Which connection carries a market: Binance's coins and its perpetuals come through two.</summary>
    public static ClientId DataClientOf(MarketKey market) => new(Markets.IsPerpetual(market) ? market.Venue.Value : market.Venue.Value + "-SPOT");

    public override Task DisconnectAsync(CancellationToken ct)
    {
        foreach ((string topic, Action<object> handler) in _subscriptions)
        {
            Services.MessageBus.Unsubscribe(topic, handler);
        }

        _subscriptions.Clear();
        NotifyDisconnected("disconnect requested");
        return Task.CompletedTask;
    }

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        // The book of this moment decides the fill. Without one, or with one that has stopped moving, the best bid and ask do.
        UnixNanos now = Services.Clock.Timestamp;
        MarketKey market = command.Order.MarketKey;
        if (Services.Cache.OrderBook(market) is { UpdateCount: > 0 } book && now.Value - book.TsLast.Value < 5 * UnixNanos.NanosPerSecond)
        {
            _exchange.ProcessOrderBook(book, now);
        }

        await _inner.SubmitOrderAsync(command, ct);
        if (_exchange.NetPosition(market) == 0m)
        {
            _heldSince.Remove(market.Value);
        }
        else
        {
            _heldSince.TryAdd(market.Value, now.Value);
        }

        Save();
    }

    public override Task SubmitOrderListAsync(SubmitOrderList command, CancellationToken ct) => _inner.SubmitOrderListAsync(command, ct);

    public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct) => _inner.ModifyOrderAsync(command, ct);

    public override Task CancelOrderAsync(CancelOrder command, CancellationToken ct) => _inner.CancelOrderAsync(command, ct);

    public override Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct) => _inner.CancelAllOrdersAsync(command, ct);

    // The engine learns what a restored account holds the way it learns it from a real exchange: from this report.
    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct) =>
        await _inner.GenerateMassStatusAsync(since, ct) is not { } status ? null : status with
        {
            ClientId = ClientId,
            AccountId = AccountId,
            OrderReports = [.. status.OrderReports.Select(o => o with { AccountId = AccountId }), .. _restored.Select(r => r.Order)],
            FillReports = [.. _restored.Select(r => r.Fill)],
            PositionReports = [.. status.PositionReports.Select(p => p with { AccountId = AccountId })],
        };

    void IExecutionClientSink.OnOrderEvent(OrderEvent e)
    {
        _changed = true;
        Sink.OnOrderEvent(e with { AccountId = AccountId });
    }

    void IExecutionClientSink.OnAccountState(AccountState state)
    {
        _changed = true;
        Sink.OnAccountState(state with { AccountId = AccountId });
    }

    void IExecutionClientSink.OnConnected(ClientId clientId)
    {
    }

    void IExecutionClientSink.OnDisconnected(ClientId clientId, string reason)
    {
    }

    private void OnMarket(Action happen)
    {
        happen();
        Save();
    }

    private void Follow(QuoteTick quote)
    {
        _exchange.ProcessQuoteTick(quote);
        if (_priced.Add(quote.MarketKey))
        {
            foreach (FundingRateUpdate payment in _owed.Where(o => o.MarketKey == quote.MarketKey).ToArray())
            {
                _owed.Remove(payment);
                Pay(payment);
            }
        }
    }

    // Once for every payment, unless the position was opened after it was due. One that was due while the program was off waits
    // for a price. A payment that comes after a trade is charged on what is held by then; the feed gives them a head start.
    private void Pay(FundingRateUpdate payment)
    {
        string market = payment.MarketKey.Value;
        if (payment.EventTime.Value <= _paidThrough.GetValueOrDefault(market, _opened - 1))
        {
            return;
        }

        if (!_priced.Contains(payment.MarketKey) && _exchange.NetPosition(payment.MarketKey) != 0m)
        {
            _owed.Add(payment);
            return;
        }

        if (payment.EventTime.Value >= _heldSince.GetValueOrDefault(market))
        {
            _exchange.ProcessFundingRate(payment);
        }

        _paidThrough[market] = payment.EventTime.Value;
        _changed = true;
    }

    private void Restore(Holding held)
    {
        MarketKey market = MarketKey.Parse(held.Market);
        if (!_exchange.Instruments.TryGetValue(market, out Instrument? instrument))
        {
            // The exchange has ended this contract while it was held, and pays it out at its last price. So does this.
            decimal gain = held.Quantity * ((held.Last ?? held.Price) - held.Price);
            _treasury.Settle(new Money(decimal.Round(gain, 8), Currency.FromCode(_saved!.Balances.Keys.First())), $"{market} is no longer listed");
            _heldSince.Remove(held.Market);
            _ended.Add(held); // written down as held until the money is booked
            _changed = true;
            Log.LogWarning("{Market} is no longer listed: {Quantity} paid out at its last price, for {Gain:F2}", market, held.Quantity, gain);
            return;
        }

        _exchange.RestorePosition(market, held.Quantity, held.Price);
        UnixNanos now = Services.Clock.Timestamp;
        OrderSide side = held.Quantity > 0m ? OrderSide.Buy : OrderSide.Sell;
        Quantity quantity = instrument.MakeQuantity(Math.Abs(held.Quantity));
        VenueOrderId id = new($"V-RESTORED-{market.Venue}-{market.Symbol}"); // the engine looks orders up by this id across all exchanges
        OrderStatusReport order = new(AccountId, market, new ClientOrderId($"RESTORED-{market.Venue}-{market.Symbol}"), id, side, OrderType.Market, TimeInForce.Gtc, OrderStatus.Filled, quantity, quantity, now, now, now, Guid.NewGuid(), AvgPx: held.Price);
        Price price = new(decimal.Round(held.Price, Math.Min(Price.MaxPrecision, (byte)12)), 12);
        _restored.Add((order, new FillReport(AccountId, market, id, new TradeId($"T-RESTORED-{market.Venue}-{market.Symbol}"), side, quantity, price, Money.Zero(instrument.QuoteCurrency), LiquiditySide.None, now, now, Guid.NewGuid(), order.ClientOrderId)));
        Log.LogInformation("Restored {Quantity} {Market} at {Price}", held.Quantity, market, held.Price);
    }

    private void Save()
    {
        if (!_changed || _config.StateFile is not { } path)
        {
            return;
        }

        decimal? Last(MarketKey market) => Services.Cache.QuoteTick(market)?.Mid.Value ?? _saved?.Positions.FirstOrDefault(p => p.Market == market.Value)?.Last;
        IEnumerable<Holding> held = _exchange.GenerateMassStatus().PositionReports.Select(p => new Holding(p.MarketKey.Value, p.PositionSide == PositionSide.Long ? p.Quantity.Value : -p.Quantity.Value, p.AvgPxOpen ?? 0m, Last(p.MarketKey)));
        StateFile.Write(path, new Saved(
            _exchange.Balances.ToDictionary(b => b.Key.Code, b => b.Value),
            [.. held, .. _treasury.Unsettled ? _ended : []],
            _paidThrough, _heldSince, _treasury.Through, _opened));
        _changed = false;
    }

    private void Subscribe(string topic, Action<object> handler)
    {
        // Ahead of the strategies, so that what this account holds and earned is settled before anybody decides on it.
        Services.MessageBus.Subscribe(topic, handler, priority: 10);
        _subscriptions.Add((topic, handler));
    }

    private sealed record Saved(Dictionary<string, decimal> Balances, List<Holding> Positions, Dictionary<string, long>? PaidThrough = null, Dictionary<string, long>? HeldSince = null, long MovedThrough = 0, long? Opened = null);

    private sealed record Holding(string Market, decimal Quantity, decimal Price, decimal? Last = null);
}
