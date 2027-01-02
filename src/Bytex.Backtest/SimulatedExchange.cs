using System.Globalization;
using Bytex.Core.Adapters;
using Bytex.Core.Caching;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Bytex.Backtest;

public sealed record SimulatedVenueConfig
{
    public required Venue Venue { get; init; }

    // A Paper host relays fills under its own account. The same identity
    // must be checked when reducing a hedge or settling a restored leg.
    internal AccountId? HostAccountId { get; init; }

    public OmsType OmsType { get; init; } = OmsType.Netting;

    public AccountType AccountType { get; init; } = AccountType.Cash;

    /// <summary>Base currency for single-currency accounts; null for multi-currency.</summary>
    public Currency? BaseCurrency { get; init; }

    public IReadOnlyList<Money> StartingBalances { get; init; } = [];

    /// <summary>
    /// Whether this venue refuses to change an order once it is placed, as some real ones do - KuCoin's perpetual
    /// futures cannot amend at all, neither plain orders nor stops. Modelling it here is what lets a strategy be
    /// backtested against the venue it will actually run on: a document whose protective orders are resized behaves
    /// differently on a venue that will not resize them, and that difference is worth finding in a backtest rather
    /// than at the first scale-in with real money.
    /// </summary>
    public bool RefusesOrderAmends { get; init; }

    /// <summary>
    /// When this venue's trading day ends, which is what a DAY order lives until (R8.26).
    ///
    /// <para>
    /// Left as it is, a venue never closes and a DAY order expires when the UTC date rolls over - what a crypto venue
    /// does with one, and what this engine did for every venue before a session could be stated. A venue with a real
    /// session states it, and an order placed after that time belongs to the next session rather than expiring at once.
    /// </para>
    /// </summary>
    public TradingSession Session { get; init; } = TradingSession.Continuous;

    /// <summary>
    /// The most steps a bar may be walked in when <see cref="BarExecutionMode.TickSizePath"/> is used (R8.25).
    ///
    /// <para>
    /// A bound rather than a promise: an instrument with a wide range and a fine increment would otherwise turn one bar
    /// into hundreds of thousands of iterations. A bar that would need more is jumped between its four prices instead,
    /// exactly as <see cref="BarExecutionMode.OhlcPath"/> does, and counted so a result can say how often that happened -
    /// silently walking some bars and jumping others would be a run whose fills mean two different things.
    /// </para>
    /// </summary>
    public int MaxBarWalkSteps { get; init; } = 10_000;

    /// <summary>
    /// How this venue works out what a position has to be paid for (R4.12). The engine's own flat rate unless it is
    /// given another - a tiered table is what a real venue charges - and the same model is put on the account the
    /// engine judges orders against, so a run cannot size by one rule and liquidate by another.
    /// </summary>
    public IMarginModel MarginModel { get; init; } = RateMarginModel.Default;

    /// <summary>
    /// Venue behaviours this run adds, that the simulator does not know about (R8.19) - interest on a position held
    /// overnight, and whatever else one venue does and its competitors do not. Each sees the clock advance and may
    /// move money against the account, and nothing else.
    /// </summary>
    public IReadOnlyList<ISimulationModule> Modules { get; init; } = [];

    /// <summary>
    /// Leverage for instruments without their own setting. At least 1, as an account's own setter demands: a
    /// leverage below that is not a smaller position, it is a margin requirement larger than the notional, and zero
    /// is a division nobody meant to write.
    /// </summary>
    public decimal DefaultLeverage { get; init; } = 1m;

    public IReadOnlyDictionary<MarketKey, decimal> Leverages { get; init; } = new Dictionary<MarketKey, decimal>();

    public FillModel? FillModel { get; init; }

    public FeeModel? FeeModel { get; init; }

    public LatencyModel? LatencyModel { get; init; }

    public BarExecutionMode BarExecution { get; init; } = BarExecutionMode.OhlcPath;

    /// <summary>Use the held depth or latest quote for taker execution across candle signals when matching available size.</summary>
    public bool LiveBook { get; init; }

    public BookType BookType { get; init; } = BookType.L1;

    /// <summary>What bounds a fill: the size on offer at the touch, or nothing at all.</summary>
    public FillSizing FillSizing { get; init; } = FillSizing.AvailableSize;

    /// <summary>
    /// The share of a bar's volume one participant may take, for runs driven by bars. A bar says what traded across
    /// its whole length rather than what was on offer at a price, so this is not a claim about a book: it is a claim
    /// about how much of a period's trade one participant could plausibly have been, which is the assumption a
    /// bar-driven backtest is making anyway - silently, and at a hundred percent - when it fills any size at all.
    /// <para>
    /// <see cref="DefaultBarVolumeShare"/> by default. Null lets a bar fill any size, which is what the simulator did
    /// before 0.5 and what a study that means to ignore liquidity wants. Ignored where the data says what was really
    /// on offer: a quote, a book or a print bounds the fill itself.
    /// </para>
    /// </summary>
    public decimal? BarVolumeShare { get; init; } = DefaultBarVolumeShare;

    /// <summary>
    /// A tenth of a bar's volume: what one participant may take unless a run says otherwise. Enough that a liquid
    /// instrument is untouched by it and a thin one is bounded most of the time, which is the whole point of having
    /// it - a scan that ranks instruments against each other is otherwise biased towards the ones that could not have
    /// absorbed the trade.
    /// </summary>
    public const decimal DefaultBarVolumeShare = 0.10m;

    /// <summary>
    /// Close a margin account's positions when its equity falls below the maintenance margin it owes, as a venue
    /// does. On by default: a margin backtest that rode a position past the point a venue would have taken it away is
    /// reporting a trade that could not have happened. A cash account cannot be liquidated and ignores this.
    /// </summary>
    public bool Liquidate { get; init; } = true;

    /// <summary>Reject stop orders whose trigger is already through the market on arrival.</summary>
    public bool RejectStopOrdersAtMarket { get; init; } = true;

    /// <summary>Venue supports contingent order lists natively (OCO/OUO cancel or update linked orders).</summary>
    public bool SupportContingentOrders { get; init; } = true;
}

/// <summary>
/// One position a venue closed itself because the account could no longer carry it: what it held, what it was worth
/// when the venue stepped in, what the account had against the maintenance margin it owed, and the price the closing
/// order got.
/// </summary>
public sealed record Liquidation(MarketKey MarketKey, decimal SignedQuantity, Price Price, Money Equity, Money MaintenanceMargin, UnixNanos EventTime);

/// <summary>
/// One funding payment a perpetual position made or took: the rate that was published, the position it was applied
/// to, the price it was valued at, and what it came to. Negative is what the account paid.
/// </summary>
public sealed record FundingPayment(MarketKey MarketKey, decimal Rate, decimal SignedQuantity, Price Price, Money Amount, UnixNanos EventTime);

/// <summary>
/// A simulated venue: matching engines per instrument, an account, and latency-delayed command processing.
/// </summary>
public sealed partial class SimulatedExchange : IMatchingEngineHost
{
    private readonly SimulatedVenueConfig _config;
    private readonly TradingRuntimeServices _services;
    private readonly FillModel _fillModel;
    private readonly FeeModel _feeModel;
    private readonly LatencyModel _latency;
    private readonly Dictionary<MarketKey, Instrument> _instruments = new();
    private readonly Dictionary<MarketKey, OrderMatchingEngine> _engines = new();
    private readonly Dictionary<Currency, decimal> _balances = new();
    private readonly Dictionary<ClientOrderId, Dictionary<Currency, decimal>> _reserved = new();
    private readonly Dictionary<Currency, decimal> _locked = new();
    private readonly Dictionary<MarketKey, VenuePosition> _positions = new();
    private readonly Dictionary<MarketKey, List<VenuePosition>> _hedges = new();
    private readonly List<FundingPayment> _funding = new();
    private readonly Dictionary<(MarketKey Market, UnixNanos Due), FundingRateUpdate> _fundingEstimates = [];
    private readonly Dictionary<MarketKey, UnixNanos> _lastSettlement = [];
    private readonly List<Liquidation> _liquidations = new();
    private readonly Dictionary<(MarketKey, PositionId?), Order> _forcedCloses = new();

    /// <summary>What a closing order the venue sent itself is tagged with, so a report can tell it from the account's own.</summary>
    public const string LiquidationTag = "LIQUIDATION";

    /// <summary>
    /// How far apart the client order ids of the venue's own closing orders are kept. Far enough that a strategy's
    /// own next order cannot land on one of them, the way a host's flatten does it.
    /// </summary>
    private const int LiquidationIdBlock = 100_000;

    /// <summary>
    /// Who last sent an order for an instrument. A venue does not know about strategies, but the engine does: a
    /// position it closes itself has to be closed under the strategy whose position it is, or the fill would arrive
    /// for nobody.
    /// </summary>
    private readonly Dictionary<MarketKey, (ModuleHostId ModuleHostId, StrategyId StrategyId)> _owners = new();
    private readonly Dictionary<ClientOrderId, Order> _orders = new();
    private readonly HashSet<ClientOrderId> _inserting = new();
    private readonly HashSet<ClientOrderId> _withdrawn = new();
    private readonly Dictionary<ClientOrderId, IReadOnlyList<ClientOrderId>> _restoredLinks = new();
    private readonly PriorityQueue<Action<UnixNanos>, (long Due, long Seq)> _inflight = new();
    private readonly ILogger _log;
    private BacktestExecutionClient? _client;
    private long _venueOrderCount;
    private long _tradeCount;
    private long _inflightSeq;
    private long? _moduleClock;
    private ModuleState? _moduleState;
    private readonly List<ModuleCharge> _moduleCharges = new();

    public SimulatedExchange(SimulatedVenueConfig config, TradingRuntimeServices services)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(services);

        // A leverage below 1 is a margin requirement larger than the notional, and zero divides the margin
        // arithmetic by nothing. An account's own setter refuses both; the venue that feeds it has to refuse them
        // too, at the point where someone wrote the number, rather than when the first position is opened.
        ArgumentOutOfRangeException.ThrowIfLessThan(config.DefaultLeverage, 1m, nameof(config.DefaultLeverage));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MaxBarWalkSteps, nameof(config.MaxBarWalkSteps));
        SimulationCapabilities.ValidateModules(config.Modules);
        foreach ((MarketKey marketKey, decimal leverage) in config.Leverages)
        {
            if (marketKey.Venue != config.Venue)
            {
                throw new ArgumentException($"Leverage for {marketKey} does not belong to venue {config.Venue}.", nameof(config));
            }

            if (leverage < 1m)
            {
                throw new ArgumentOutOfRangeException(nameof(config), leverage, $"Leverage for {marketKey} must be at least 1.");
            }
        }

        if (config.BarVolumeShare is < 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Bar volume participation must be between zero and one.");
        }
        if (config.LatencyModel is { } latency &&
            (latency.Base < TimeSpan.Zero || latency.Insert < TimeSpan.Zero || latency.Update < TimeSpan.Zero || latency.Cancel < TimeSpan.Zero))
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Venue command latency components must be nonnegative.");
        }

        _config = config;
        _services = services;
        _fillModel = config.FillModel ?? new FillModel();
        _feeModel = config.FeeModel ?? new MakerTakerFeeModel();
        _latency = config.LatencyModel ?? LatencyModel.Zero;
        _log = services.Logging.CreateLogger<SimulatedExchange>();
        foreach (Money balance in config.StartingBalances)
        {
            Adjust(balance.Currency, balance.Amount);
        }
    }

    public Venue Venue => _config.Venue;

    public SimulatedVenueConfig Config => _config;

    public AccountId AccountId => _config.HostAccountId ?? new AccountId($"{_config.Venue}{AccountIdSuffix}");

    public IReadOnlyDictionary<MarketKey, Instrument> Instruments => _instruments;

    public IReadOnlyDictionary<Currency, decimal> Balances => _balances;

    /// <summary>What a simulated venue calls its one account: the venue's name and the first account on it.</summary>
    private const string AccountIdSuffix = "-001";

    public int OpenOrderCount => _engines.Values.Sum(e => e.OpenOrderCount);

    internal void Register(BacktestExecutionClient client) => _client = client;

    private BacktestExecutionClient Client => _client ?? throw new InvalidOperationException($"Simulated exchange {Venue} has no execution client registered.");

    private UnixNanos Now => _services.Clock.Timestamp;

    public void AddInstrument(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        if (instrument.Venue != Venue)
        {
            throw new ArgumentException($"Instrument {instrument.Id} does not belong to venue {Venue}.", nameof(instrument));
        }

        if (_config.AccountType == AccountType.Cash && instrument.InstrumentClass != InstrumentClass.Spot)
        {
            // A cash account settles a fill by exchanging the two currencies, which books a derivative as if it were spot:
            // no margin, no leverage, and a short that sells a base currency the account never held.
            throw new ArgumentException($"Instrument {instrument.Id} is a {instrument.InstrumentClass}; venue {Venue} is configured with a cash account, which can only hold spot instruments. Set the venue's accountType to margin.", nameof(instrument));
        }

        _instruments[instrument.Id] = instrument;
        _engines[instrument.Id] = new OrderMatchingEngine(instrument, this, _fillModel, _config.BarExecution, _config.RejectStopOrdersAtMarket, _config.OmsType, _config.FillSizing, _config.BarVolumeShare, _config.MaxBarWalkSteps, _config.Session, _config.LiveBook);
    }

    /// <summary>
    /// Emits the initial account state so the portfolio knows the starting balances.
    /// </summary>
    public void InitializeAccount()
    {
        if (_config.AccountType == AccountType.Margin)
        {
            Client.RaiseAccountState(BuildBalances(), BuildMargins(), reported: true, Now);
        }
        else
        {
            Client.RaiseAccountState(BuildBalances(), [], reported: true, Now);
        }
    }

    public void Reset()
    {
        _fillModel.Reset();
        _engines.Clear();
        foreach (Instrument instrument in _instruments.Values)
        {
            _engines[instrument.Id] = new OrderMatchingEngine(instrument, this, _fillModel, _config.BarExecution, _config.RejectStopOrdersAtMarket, _config.OmsType, _config.FillSizing, _config.BarVolumeShare, _config.MaxBarWalkSteps, _config.Session, _config.LiveBook);
        }

        _balances.Clear();
        _adjustments.Clear();
        _funding.Clear();
        _fundingEstimates.Clear();
        _lastSettlement.Clear();
        _liquidations.Clear();
        _forcedCloses.Clear();
        _owners.Clear();
        _reserved.Clear();
        _locked.Clear();
        _announcedChildren.Clear();
        _pendingChildren.Clear();
        _inflightSeq = 0;
        _moduleClock = null;
        _moduleCharges.Clear();
        foreach (RolloverInterestModule module in _config.Modules.OfType<RolloverInterestModule>())
        {
            module.Reset();
        }
        foreach (Money balance in _config.StartingBalances)
        {
            Adjust(balance.Currency, balance.Amount);
        }

        _positions.Clear();
        _hedges.Clear();
        _orders.Clear();
        _inserting.Clear();
        _withdrawn.Clear();
        _restoredLinks.Clear();
        _inflight.Clear();
        _venueOrderCount = 0;
        _tradeCount = 0;
    }

    // ----- State carried over a restart -----

    /// <summary>
    /// Gives the venue a position it held before a restart, so reduce-only checks, margin and the P&amp;L of the closing
    /// fill start from it. Balances are not touched: a margin position moves no money until it is closed, and what was
    /// realized before the restart belongs in <see cref="SimulatedVenueConfig.StartingBalances"/>.
    /// </summary>
    public void RestorePosition(MarketKey marketKey, decimal signedQuantity, decimal avgPx) =>
        RestorePosition(marketKey, signedQuantity, avgPx, null);

    internal void RestorePosition(MarketKey marketKey, decimal signedQuantity, decimal avgPx, PositionId? positionId)
    {
        if (!_instruments.TryGetValue(marketKey, out Instrument? instrument))
        {
            throw new InvalidOperationException($"Cannot restore a position on {marketKey}: the instrument is not registered with simulated venue {Venue}.");
        }

        if (_config.AccountType == AccountType.Cash)
        {
            throw new InvalidOperationException($"Venue {Venue} has a cash account, which holds a position as a balance of the base currency. Restore it through the starting balances.");
        }

        if (signedQuantity == 0m || avgPx <= 0m)
        {
            throw new ArgumentException(string.Create(
                CultureInfo.InvariantCulture,
                $"A restored position needs a quantity other than zero and an average price above zero (got {signedQuantity} at {avgPx})."));
        }

        _hedges.TryGetValue(marketKey, out List<VenuePosition>? legs);
        _positions.TryGetValue(marketKey, out VenuePosition? net);
        if ((net?.SignedQuantity != 0m && net is not null || legs is { Count: > 0 }) &&
            (_config.OmsType != OmsType.Hedging || positionId is null || legs is null ||
             legs.Any(leg => leg.Id is null || leg.Id == positionId)))
        {
            throw new InvalidOperationException($"Venue {Venue} already holds a position on {marketKey}.");
        }

        net ??= GetPosition(marketKey);
        net.Apply(signedQuantity > 0m ? OrderSide.Buy : OrderSide.Sell, Math.Abs(signedQuantity), avgPx, instrument);
        if (_config.OmsType == OmsType.Hedging)
        {
            (_hedges[marketKey] = legs ?? []).Add(new VenuePosition(signedQuantity, avgPx) { RestoredId = positionId });
        }
    }

    /// <summary>
    /// Puts back an order that was resting at the venue before a restart. The order must be the object the owner's cache
    /// holds, because the matching engine reads its state from it. <paramref name="linkedOrderIds"/> are the orders to
    /// cancel when this one fills (the other leg of a stop and target pair); an order rebuilt from a status report no longer
    /// carries them itself.
    /// </summary>
    public void RestoreOrder(Order order, VenueOrderId venueOrderId, IReadOnlyList<ClientOrderId>? linkedOrderIds = null) =>
        RestoreOrder(order, venueOrderId, linkedOrderIds, null);

    private void RestoreOrder(Order order, VenueOrderId venueOrderId, IReadOnlyList<ClientOrderId>? linkedOrderIds, SimulatedMatchingSnapshot? state)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (!_engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine))
        {
            throw new InvalidOperationException($"Cannot restore order {order.ClientOrderId}: instrument {order.MarketKey} is not registered with simulated venue {Venue}.");
        }

        engine.RestoreOrder(order, venueOrderId, state);
        ReseedOrderIds(order, venueOrderId);

        _orders[order.ClientOrderId] = order;
        Reserve(order, order.LeavesQuantity, converted: order.QuantityInBase);
        if (linkedOrderIds is { Count: > 0 })
        {
            _restoredLinks[order.ClientOrderId] = linkedOrderIds;
        }
    }

    // ----- Market data -----

    internal void ForgetMarket()
    {
        foreach (var engine in _engines.Values)
        {
            engine.ForgetMarket();
        }
    }

    internal void ProcessReference(MarketKey key, TriggerType type, Price price, UnixNanos time)
    {
        ProcessDueCommands(time);
        if (_engines.TryGetValue(key, out OrderMatchingEngine? engine))
        {
            engine.ProcessReference(type, price, time);
        }
    }

    public void ProcessQuoteTick(QuoteTick quote) => ProcessQuoteTick(quote, preserveBid: false, preserveAsk: false);

    internal void ProcessQuoteTick(QuoteTick quote, bool preserveBid, bool preserveAsk)
    {
        ProcessDueCommands(quote.CreatedTime);
        if (_engines.TryGetValue(quote.MarketKey, out OrderMatchingEngine? engine))
        {
            engine.ProcessQuote(quote, preserveBid, preserveAsk);
        }

        CheckMargin(quote.CreatedTime);
    }

    public void ProcessTradeTick(TradeTick trade)
    {
        ProcessDueCommands(trade.CreatedTime);
        if (_engines.TryGetValue(trade.MarketKey, out OrderMatchingEngine? engine))
        {
            engine.ProcessTrade(trade);
        }

        CheckMargin(trade.CreatedTime);
    }

    public void ProcessBar(Bar bar)
    {
        MarketKey? closing = bar.CandleSeries.Spec.IsTimeAggregated && bar.CandleSeries.Spec.PriceType != PriceType.Mark
            ? bar.CandleSeries.MarketKey : null;
        ProcessDueCommands(bar.CreatedTime, closing);
        if (_engines.TryGetValue(bar.CandleSeries.MarketKey, out OrderMatchingEngine? engine))
        {
            if (bar.CandleSeries.Spec.PriceType == PriceType.Mark)
            {
                engine.ProcessReference(TriggerType.MarkPrice, bar.Close, bar.CreatedTime);
                return;
            }

            engine.ProcessBar(bar, _config.AccountType == AccountType.Margin && _config.Liquidate ? CheckMargin : null);
        }
        if (closing.HasValue) { ExpireOrders(bar.CreatedTime, null); }
    }

    /// <summary>
    /// Applies a published funding rate to an open perpetual position: the side that is long pays a positive rate and
    /// takes a negative one, on the notional the position is worth at the venue's last price, in the currency the
    /// instrument settles in. A venue publishes a rate whether anybody holds the contract or not, so nothing happens
    /// when the account is flat.
    /// <para>
    /// Only a perpetual swap has funding, and only a margin account can hold one. The price is the last the venue saw
    /// rather than a separate mark price, because a mark of its own is something this simulator does not keep.
    /// </para>
    /// </summary>
    public void ProcessFundingRate(FundingRateUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        // Live feeds repeatedly predict the same payment. A historical update without
        // a next time is instead a settlement at the observation time.
        UnixNanos due = update.NextFundingTime ?? update.EventTime;
        var key = (update.MarketKey, due);
        if ((!_lastSettlement.TryGetValue(update.MarketKey, out var settled) || due > settled)
            && (!_fundingEstimates.TryGetValue(key, out var previous) || previous.EventTime <= update.EventTime))
        {
            _fundingEstimates[key] = update;
        }
        ProcessDueCommands(update.EventTime);
    }

    private void SettleFunding(UnixNanos now)
    {
        if (_fundingEstimates.Count == 0) { return; }
        List<(MarketKey Market, UnixNanos Due)>? ready = null;
        foreach (var key in _fundingEstimates.Keys)
        {
            if (key.Due <= now) { (ready ??= []).Add(key); }
        }
        if (ready is null) { return; }

        ready.Sort((a, b) => a.Due.Value.CompareTo(b.Due.Value));
        foreach (var key in ready)
        {
            if (!_fundingEstimates.Remove(key, out var estimate)) { continue; }
            _lastSettlement[key.Market] = key.Due;
            ApplyFunding(estimate with { EventTime = key.Due });
        }
    }

    private void ApplyFunding(FundingRateUpdate update)
    {
        if (!_instruments.TryGetValue(update.MarketKey, out Instrument? instrument)
            || instrument.InstrumentClass != InstrumentClass.Swap
            || _config.AccountType == AccountType.Cash
            || update.Rate == 0m)
        {
            return;
        }

        if (!_positions.TryGetValue(update.MarketKey, out VenuePosition? position) || position.SignedQuantity == 0m)
        {
            return;
        }

        if (!_engines.TryGetValue(update.MarketKey, out OrderMatchingEngine? engine)
            || engine.LatestPrice is not { } price
            || price <= 0m)
        {
            _log.LogWarning("Funding rate {Rate} for {MarketKey} arrived before any price, so there is nothing to value the position at", update.Rate, update.MarketKey);
            return;
        }

        decimal size = Math.Abs(position.SignedQuantity);
        decimal notional = instrument.IsInverse
            ? size * instrument.Multiplier.Value / price
            : size * price * instrument.Multiplier.Value;
        decimal amount = notional * update.Rate * (position.SignedQuantity > 0m ? -1m : 1m);
        Money payment = new(amount, instrument.SettlementCurrency);

        AdjustOutsidePosition(payment.Currency, payment.Amount);
        _funding.Add(new FundingPayment(update.MarketKey, update.Rate, position.SignedQuantity, instrument.MakePrice(price), payment, update.EventTime));
        _log.LogInformation("Funding {Rate} on {Quantity} {MarketKey} at {Price}: {Payment}", update.Rate, position.SignedQuantity, update.MarketKey, price, payment);
        Client.RaiseAccountState(BuildBalances(), _config.AccountType == AccountType.Margin ? BuildMargins() : [], reported: true, update.EventTime);
        if (payment.Amount < 0m)
        {
            CheckMargin(update.EventTime);
        }
    }

    /// <summary>Every funding payment this venue has applied, oldest first.</summary>
    public IReadOnlyList<FundingPayment> FundingPayments => _funding;

    /// <summary>Every charge an added behaviour made, oldest first (R8.19).</summary>
    public IReadOnlyList<ModuleCharge> ModuleCharges => _moduleCharges;

    /// <summary>Every position this venue closed itself for want of margin, oldest first.</summary>
    public IReadOnlyList<Liquidation> Liquidations => _liquidations;

    /// <summary>How many fills this venue bounded by the size on offer, and how much went in under a bound.</summary>
    public (int Fills, decimal Quantity) Bounded =>
        (_engines.Values.Sum(e => e.BoundedFills), _engines.Values.Sum(e => e.BoundedQuantity));

    /// <summary>How many bars were jumped between their four prices rather than walked, because of the bound (R8.25).</summary>
    public int BarsNotWalked => _engines.Values.Sum(e => e.BarsNotWalked);

    /// <summary>
    /// What this venue actually did in this run, as against what it was configured to be able to do. A backtest fed
    /// data that says nothing about size can be configured for partial fills and never bound one; a run with no
    /// funding rates in it charges no funding whatever the venue could have done. A product that tells its users what
    /// it can do has to read this one, not the configuration.
    /// </summary>
    public IReadOnlyList<string> Applied
    {
        get
        {
            List<string> applied = new();
            if (Bounded.Fills > 0)
            {
                applied.Add(SimulationCapabilities.PartialFills);
            }

            if (_funding.Count > 0)
            {
                applied.Add(SimulationCapabilities.Funding);
            }

            if (_liquidations.Count > 0)
            {
                applied.Add(SimulationCapabilities.Liquidation);
            }

            if (_engines.Values.Any(e => e.WalkedTheBook))
            {
                applied.Add(SimulationCapabilities.BookDepth);
            }

            if (_engines.Values.Any(e => e.WalkedBar))
            {
                applied.Add(SimulationCapabilities.TickSizePath);
            }

            if (_engines.Values.Any(e => e.StatedOrderApplied))
            {
                applied.Add(SimulationCapabilities.StatedBarOrder);
            }

            // Said only when it happened, and said beside the walk rather than instead of it: some bars walked and others
            // jumped is a run whose fills mean two different things.
            if (BarsNotWalked > 0)
            {
                applied.Add(SimulationCapabilities.BarWalkBounded);
            }

            // An added behaviour appears only once it has actually moved money, the same rule the built-ins follow.
            // A run configured with a rollover charge whose data never crossed one did not charge it, and saying it
            // did would be exactly the claim this property exists to stop.
            foreach (string module in _moduleCharges.Select(c => c.Module).Distinct(StringComparer.Ordinal))
            {
                applied.Add(module);
            }

            return applied;
        }
    }

    public void ProcessOrderBook(OrderBook book, UnixNanos ts)
    {
        ProcessDueCommands(ts);
        if (_engines.TryGetValue(book.MarketKey, out OrderMatchingEngine? engine))
        {
            engine.ProcessBook(book, ts);
        }

        CheckMargin(ts);
    }

    /// <summary>
    /// What a margin account is worth against what it owes, per currency: the balance plus what its open positions
    /// are up or down at the price the venue last saw, against the maintenance margin those positions require at that
    /// same price. Below it, the venue closes them - R8.16.
    /// <para>
    /// One check per currency and per price the venue sees, because that is when an account gets into trouble. A cash
    /// account cannot be liquidated: it owns what it bought.
    /// </para>
    /// </summary>
    private void CheckMargin(UnixNanos ts)
    {
        if (_config.AccountType != AccountType.Margin || !_config.Liquidate || _positions.Count == 0)
        {
            return;
        }

        Dictionary<Currency, decimal> unrealized = new();
        Dictionary<Currency, decimal> maintenance = new();
        foreach ((MarketKey marketKey, VenuePosition position) in Exposure())
        {
            if (position.SignedQuantity == 0m
                || !_instruments.TryGetValue(marketKey, out Instrument? instrument)
                || MarkPrice(marketKey) is not { } price)
            {
                continue;
            }

            Currency currency = instrument.SettlementCurrency;
            unrealized[currency] = unrealized.GetValueOrDefault(currency) + Unrealized(instrument, position, price);
            Quantity size = new(Math.Abs(position.SignedQuantity), instrument.SizePrecision);
            maintenance[currency] = maintenance.GetValueOrDefault(currency)
                + _config.MarginModel.Maintenance(new MarginRequest(instrument, size, instrument.MakePrice(price), Leverage(marketKey))).Amount;
        }

        foreach ((Currency currency, decimal owed) in maintenance)
        {
            decimal equity = _balances.GetValueOrDefault(currency) + unrealized.GetValueOrDefault(currency);
            if (equity >= owed)
            {
                continue;
            }

            LiquidateIn(currency, equity, owed, ts);
        }
    }

    /// <summary>
    /// Closes every position that settles in one currency, because the account can no longer carry any of them: the
    /// working orders go first so nothing of the account's own is in the way, then each position is closed at the
    /// market under the strategy that opened it, reduce-only and tagged, so the engine's books follow it as they
    /// follow any other fill.
    /// </summary>
    private void LiquidateIn(Currency currency, decimal equity, decimal owed, UnixNanos ts)
    {
        // Withdraw every claim on this collateral pool, including dormant exits
        // and bids on instruments with no position. Keep the venue's own closes
        // working across bars when the participation budget limits a fill.
        foreach (Order held in _pendingChildren.ToList())
        {
            if (_instruments[held.MarketKey].SettlementCurrency.Equals(currency) && _pendingChildren.Remove(held))
            {
                OnCanceled(held, ts);
            }
        }

        foreach ((MarketKey key, OrderMatchingEngine matching) in _engines)
        {
            if (!_instruments[key].SettlementCurrency.Equals(currency))
            {
                continue;
            }

            foreach (Order resting in matching.OpenOrders.ToList())
            {
                if (!_forcedCloses.ContainsValue(resting) && matching.OpenOrders.Contains(resting))
                {
                    matching.ProcessCancel(resting, ts);
                }
            }
        }

        foreach ((MarketKey marketKey, VenuePosition net) in _positions.ToList())
        {
            Instrument instrument = _instruments[marketKey];
            if (!instrument.SettlementCurrency.Equals(currency) || MarkPrice(marketKey) is not { } price)
            {
                continue;
            }

            // The account can net multiple strategies. A close must nevertheless
            // be assigned to each position separately to avoid reversing one of them.
            var legs = _services.Cache.PositionsOpen(marketKey: marketKey).Where(p => p.AccountId == AccountId).ToList();
            if (legs.Count > 0 && legs.Sum(p => p.SignedQuantity) == net.SignedQuantity)
            {
                foreach (var leg in legs)
                {
                    if (leg.IsOpen)
                    {
                        ForceClose(instrument, leg.ModuleHostId, leg.StrategyId, leg.Id, leg.SignedQuantity, price);
                    }
                }
            }
            else if (net.SignedQuantity != 0m && _owners.TryGetValue(marketKey, out var owner))
            {
                ForceClose(instrument, owner.ModuleHostId, owner.StrategyId, null, net.SignedQuantity, price);
            }
            else if (net.SignedQuantity != 0m)
            {
                _log.LogError("{MarketKey} has no position owner to liquidate", marketKey);
            }
        }

        void ForceClose(Instrument instrument, ModuleHostId host, StrategyId strategy, PositionId? id, decimal signed, decimal price)
        {
            MarketKey marketKey = instrument.Id;
            if (_forcedCloses.TryGetValue((marketKey, id), out Order? previous) && !previous.IsClosed)
            {
                return;
            }

            Quantity size = new(Math.Abs(signed), instrument.SizePrecision);
            _liquidations.Add(new Liquidation(marketKey, signed, instrument.MakePrice(price),
                new Money(equity, currency), new Money(owed, currency), ts));
            _log.LogWarning(
                "Liquidating {Quantity} {MarketKey} at {Price}: equity {Equity} is below the {Owed} maintenance margin it requires",
                signed, marketKey, price, equity, owed);

            OrderFactory factory = new(host, strategy, _services.Clock, _liquidations.Count * LiquidationIdBlock);
            // Liquidations on different venues share the same strategy and order namespace.
            ClientOrderId closeId;
            do { closeId = factory.GenerateClientOrderId(); } while (_services.Cache.OrderExists(closeId));
            MarketOrder closing = factory.Market(marketKey, signed > 0m ? OrderSide.Sell : OrderSide.Buy,
                size, reduceOnly: true, tags: [LiquidationTag], clientOrderId: closeId);
            _forcedCloses[(marketKey, id)] = closing;
            if (_services.Cache is Cache cache)
            {
                cache.AddOrder(closing, id);
            }

            // The venue originates these instructions, so customer insert latency
            // and admission checks cannot defer a maintenance intervention.
            _orders[closing.ClientOrderId] = closing;
            Client.RaiseSubmitted(closing, ts);
            _engines[marketKey].ProcessOrder(closing, ts);
        }
    }

    /// <summary>The price the venue last saw for an instrument, which is what it values a position at.</summary>
    private decimal? MarkPrice(MarketKey marketKey) =>
        _engines.TryGetValue(marketKey, out OrderMatchingEngine? engine)
            ? engine.LatestPrice
            : null;

    /// <summary>The leverage this venue grants, per instrument, for the account to be told.</summary>
    internal IReadOnlyDictionary<MarketKey, decimal> Leverages => _config.Leverages;

    /// <summary>The leverage this venue grants an instrument it was given no setting for.</summary>
    internal decimal DefaultLeverage => _config.DefaultLeverage;

    private decimal Leverage(MarketKey marketKey) =>
        _config.Leverages.TryGetValue(marketKey, out decimal leverage) ? leverage : _config.DefaultLeverage;

    /// <summary>What a position is up or down at a price, in the currency it settles in.</summary>
    private static decimal Unrealized(Instrument instrument, VenuePosition position, decimal price)
    {
        decimal size = Math.Abs(position.SignedQuantity);
        decimal raw = instrument.IsInverse
            ? ((1m / position.AvgPx) - (1m / price)) * size * instrument.Multiplier.Value
            : (price - position.AvgPx) * size * instrument.Multiplier.Value;
        return position.SignedQuantity > 0m ? raw : -raw;
    }

    /// <summary>When the next command, order expiry or funding settlement is due.</summary>
    public UnixNanos? NextDueTime => NextDue(null, default);

    internal UnixNanos? NextCommandTime => _inflight.TryPeek(out _, out var priority) ? new UnixNanos(priority.Due) : null;
    internal int PendingCommandCount => _inflight.Count;

    internal UnixNanos? NextDue(MarketKey? closingMarket, UnixNanos close)
    {
        UnixNanos? next = NextCommandTime;
        foreach (var key in _fundingEstimates.Keys)
        {
            if (next is null || key.Due < next.Value) { next = key.Due; }
        }
        foreach (var engine in _engines.Values)
        {
            foreach (Order order in engine.OpenOrders) { Consider(order, engine.Deadline(order)); }
        }
        foreach (Order order in _pendingChildren) { Consider(order, _engines[order.MarketKey].Deadline(order)); }
        return next;

        void Consider(Order order, UnixNanos? value)
        {
            if (value is { } time && (closingMarket != order.MarketKey || time != close) &&
                (next is null || time < next.Value)) { next = time; }
        }
    }

    private void ExpireOrders(UnixNanos now, MarketKey? closing)
    {
        foreach (var (market, engine) in _engines)
        {
            engine.ExpireResting(market == closing && now.Value > long.MinValue ? now.AddNanos(-1) : now);
        }
        foreach (Order child in _pendingChildren.ToArray())
        {
            if (_engines[child.MarketKey].Deadline(child) is { } expiry &&
                (now > expiry || (now == expiry && child.MarketKey != closing)) && _pendingChildren.Remove(child))
            {
                OnExpired(child, expiry);
            }
        }
    }

    /// <summary>
    /// Executes every queued command whose latency has elapsed at <paramref name="now"/>. Commands retain their
    /// scheduled event times even if a single clock callback drains more than one of them.
    /// </summary>
    public void ProcessDueCommands(UnixNanos now) => ProcessDueCommands(now, null);

    internal void ProcessDueCommands(UnixNanos now, MarketKey? closing)
    {
        // Charge obligations on the holdings carried into this instant, before orders change them.
        RunModules(now);
        while (_inflight.TryPeek(out Action<UnixNanos>? action, out (long Due, long Seq) priority) && priority.Due <= now.Value)
        {
            _inflight.Dequeue();
            UnixNanos due = new(priority.Due);
            SettleFunding(due);
            ExpireOrders(due, due == now ? closing : null);
            action(due);
        }
        SettleFunding(now);
        ExpireOrders(now, closing);
    }

    /// <summary>
    /// Lets each added behaviour see the clock (R8.19). Every path into this venue passes through the due-command
    /// pump, so this is the one place that sees time move however a run is driven - by ticks, by bars, or by a book.
    /// <para>
    /// Never backwards: a run interleaving several instruments can offer a timestamp older than one already seen,
    /// and a behaviour charging for elapsed time would bill it twice.
    /// </para>
    /// </summary>
    private void RunModules(UnixNanos now)
    {
        if (_config.Modules.Count == 0 || now.Value <= _moduleClock)
        {
            return;
        }

        _moduleClock = now.Value;
        foreach (ISimulationModule module in _config.Modules)
        {
            module.OnTime(now, _moduleState ??= new ModuleState(this));
        }
    }

    private void Enqueue(TimeSpan latency, Action<UnixNanos> action)
    {
        void Execute(UnixNanos time)
        {
            long tradesBefore = _tradeCount;
            action(time);
            if (_tradeCount != tradesBefore)
            {
                CheckMargin(time);
            }
        }

        if (_latency.IsZero || latency == TimeSpan.Zero)
        {
            Execute(Now);
            return;
        }

        long due = Now.Add(latency).Value;
        _inflight.Enqueue(Execute, (due, _inflightSeq++));
    }

    // ----- Commands (called by the execution client) -----

    internal void Submit(SubmitOrder command)
    {
        Order order = command.Order;
        _inserting.Add(order.ClientOrderId);
        _orders[order.ClientOrderId] = order;
        Enqueue(_latency.InsertLatency, ts =>
        {
            _inserting.Remove(order.ClientOrderId);
            Client.RaiseSubmitted(order, ts);
            if (_withdrawn.Remove(order.ClientOrderId))
            {
                OnCanceled(order, ts);
                return;
            }
            if (!_engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine))
            {
                OnRejected(order, $"instrument {order.MarketKey} not registered with simulated venue {Venue}", ts);
                return;
            }

            if (Unaffordable(order) is { } why)
            {
                OnRejected(order, why, ts);
                return;
            }

            engine.ProcessOrder(order, ts);
        });
    }

    internal void SubmitList(SubmitOrderList command)
    {
        foreach (Order order in command.OrderList.Orders)
        {
            _inserting.Add(order.ClientOrderId);
            _orders[order.ClientOrderId] = order;
        }

        Enqueue(_latency.InsertLatency, ts =>
        {
            Order first = command.OrderList.First;
            foreach (Order order in command.OrderList.Orders)
            {
                _inserting.Remove(order.ClientOrderId);
                Client.RaiseSubmitted(order, ts);
            }
            bool withdrawList = first.Contingency == ContingencyType.Oto && _withdrawn.Contains(first.ClientOrderId);
            foreach (Order order in command.OrderList.Orders)
            {
                if (_withdrawn.Remove(order.ClientOrderId) || withdrawList) { OnCanceled(order, ts); }
            }
            if (withdrawList) { return; }

            // Refuse the whole list before execution if a leg cannot be routed.
            foreach (Order leg in command.OrderList.Orders)
            {
                if (!_engines.ContainsKey(leg.MarketKey))
                {
                    foreach (Order order in command.OrderList.Orders)
                    {
                        OnRejected(order, $"instrument {leg.MarketKey} not registered with simulated venue {Venue}", ts);
                    }

                    return;
                }
            }

            if (!_config.SupportContingentOrders && command.OrderList.Orders is [var firstExit, var secondExit] &&
                _config.AccountType == AccountType.Cash && firstExit.MarketKey == secondExit.MarketKey &&
                firstExit.Contingency is ContingencyType.Oco or ContingencyType.Ouo &&
                firstExit.IsSell && secondExit.IsSell && !firstExit.IsReduceOnly && !secondExit.IsReduceOnly &&
                !firstExit.IsQuoteQuantity && !secondExit.IsQuoteQuantity &&
                _instruments[firstExit.MarketKey] is { BaseCurrency: { } asset } instrument &&
                (firstExit.Quantity.Value + secondExit.Quantity.Value) * instrument.Multiplier.Value > Free(asset))
            {
                OnRejected(firstExit, "insufficient balance for independently managed exits", ts);
                OnRejected(secondExit, "insufficient balance for independently managed exits", ts);
                return;
            }

            // OTO: the parent is worked now; children are accepted but held until the parent fills.
            if (first.Contingency == ContingencyType.Oto)
            {
                if (Unaffordable(first) is { } why)
                {
                    // Without the entry the children have nothing to exit, so the whole list is refused.
                    foreach (Order order in command.OrderList.Orders)
                    {
                        OnRejected(order, why, ts);
                    }

                    return;
                }

                _engines[first.MarketKey].ProcessOrder(first, ts);
                foreach (Order child in command.OrderList.Orders.Skip(1))
                {
                    if (child.IsClosed)
                    {
                        continue;
                    }

                    if (_engines[child.MarketKey].Deadline(child) is { } deadline && ts >= deadline)
                    {
                        OnExpired(child, ts);
                        continue;
                    }

                    if (first.IsClosed && first.FilledQuantity.IsZero)
                    {
                        if (first.Status == OrderStatus.Rejected)
                        {
                            OnRejected(child, "entry order rejected", ts);
                        }
                        else
                        {
                            OnCanceled(child, ts);
                        }

                        continue;
                    }

                    _pendingChildren.Add(child);
                    bool held = Reserve(child);
                    VenueOrderId childId = NextVenueOrderId();
                    _announcedChildren[child.ClientOrderId] = childId;
                    Client.RaiseAccepted(child, childId, ts);
                    PublishHolds(held, ts);
                }

                // The entry can complete synchronously at admission. Release its exits together
                // so that a stop crossed during insert latency can also cancel its waiting sibling.
                if (first.Status == OrderStatus.Filled)
                {
                    HandleContingencyOnFill(first, ts);
                }
                else if (first.IsClosed)
                {
                    HandleContingencyOnClose(first, ts);
                }

                return;
            }

            foreach (Order order in command.OrderList.Orders)
            {
                // A previous leg can fill during admission and cancel this leg synchronously.
                if (order.IsClosed)
                {
                    continue;
                }

                if (Unaffordable(order) is { } why)
                {
                    OnRejected(order, why, ts);
                    continue;
                }

                _engines[order.MarketKey].ProcessOrder(order, ts);
            }
        });
    }

    private readonly List<Order> _pendingChildren = new();
    private readonly Dictionary<ClientOrderId, VenueOrderId> _announcedChildren = new();

    internal void Modify(ModifyOrder command)
    {
        Enqueue(_latency.UpdateLatency, ts =>
        {
            if (!_orders.TryGetValue(command.ClientOrderId, out Order? order) || !_engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine))
            {
                Client.RaiseModifyRejectedById(command, "order not found at venue", ts);
                return;
            }

            if (_forcedCloses.ContainsValue(order))
            {
                OnModifyRejected(order, "liquidation order is controlled by the venue", ts);
                return;
            }

            if (engine.Deadline(order) is { } deadline && ts >= deadline)
            {
                if (_pendingChildren.Remove(order))
                {
                    OnExpired(order, ts);
                }
                else
                {
                    engine.ProcessModify(order, command.Quantity, command.Price, command.TriggerPrice, ts);
                }

                return;
            }

            if (_config.RefusesOrderAmends)
            {
                Client.RaiseModifyRejectedById(command, "this venue cannot change an order once it is placed; cancel it and submit a new one", ts);
                return;
            }

            Quantity total = command.Quantity ?? order.Quantity;
            if (total.Value > order.FilledQuantity.Value)
            {
                Quantity remaining = new(total.Value - order.FilledQuantity.Value, Math.Max(total.Precision, order.FilledQuantity.Precision));
                if (Unaffordable(order, remaining, command.Price, command.TriggerPrice) is { } why)
                {
                    OnModifyRejected(order, why, ts);
                    return;
                }
            }

            if (_pendingChildren.Contains(order))
            {
                if (total <= order.FilledQuantity)
                {
                    OnModifyRejected(order, "new quantity does not exceed filled quantity", ts);
                }
                else
                {
                    OnUpdated(order, total, command.Price ?? order.Price, command.TriggerPrice ?? order.TriggerPrice, ts);
                }

                return;
            }

            engine.ProcessModify(order, command.Quantity, command.Price, command.TriggerPrice, ts);
        });
    }

    internal void Cancel(CancelOrder command)
    {
        Enqueue(_latency.CancelLatency, ts =>
        {
            if (!_orders.TryGetValue(command.ClientOrderId, out Order? order) || !_engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine))
            {
                Client.RaiseCancelRejectedById(command, "order not found at venue", ts);
                return;
            }

            if (_forcedCloses.ContainsValue(order))
            {
                OnCancelRejected(order, "liquidation order is controlled by the venue", ts);
                return;
            }

            if (_pendingChildren.Remove(order))
            {
                OnCanceled(order, ts);
                return;
            }

            engine.ProcessCancel(order, ts);
        });
    }

    internal void CancelAll(CancelAllOrders command)
    {
        var targets = _orders.Values.Where(order => order.MarketKey == command.MarketKey &&
            order.ModuleHostId == command.ModuleHostId && order.StrategyId == command.StrategyId &&
            (command.OrderSide is null || order.Side == command.OrderSide) && !_forcedCloses.ContainsValue(order)).ToArray();
        Enqueue(_latency.CancelLatency, ts =>
        {
            foreach (Order order in targets)
            {
                if (!_orders.TryGetValue(order.ClientOrderId, out var current) || !ReferenceEquals(current, order)) { continue; }
                if (_inserting.Contains(order.ClientOrderId)) { _withdrawn.Add(order.ClientOrderId); }
                else if (_pendingChildren.Remove(order)) { OnCanceled(order, ts); }
                else if (_engines.TryGetValue(order.MarketKey, out var engine) && engine.OpenOrders.Contains(order))
                {
                    engine.ProcessCancel(order, ts);
                }
            }
        });
    }

    // ----- IMatchingEngineHost -----

    private void ReseedOrderIds(Order order, VenueOrderId venueOrderId)
    {
        ObserveId(venueOrderId.Value, 'V', ref _venueOrderCount);
        foreach (VenueOrderId prior in order.VenueOrderIds)
        {
            ObserveId(prior.Value, 'V', ref _venueOrderCount);
        }

        foreach (TradeId prior in order.TradeIds)
        {
            ObserveId(prior.Value, 'T', ref _tradeCount);
        }
    }

    // Only IDs issued in the simulator's namespace advance its counters.
    private static void ObserveId(string id, char prefix, ref long sequence)
    {
        if (id.Length > 2 && id[0] == prefix && id[1] == '-' &&
            long.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
        {
            sequence = Math.Max(sequence, value);
        }
    }

    public VenueOrderId NextVenueOrderId() => new($"V-{checked(++_venueOrderCount)}");

    public TradeId NextTradeId() => new($"T-{checked(++_tradeCount)}");

    decimal IMatchingEngineHost.HedgePosition(Order order)
    {
        if (HedgeFor(order) is not { } leg) { return 0m; }
        if (leg.Origin is { } origin &&
            (origin.StrategyId != order.StrategyId || origin.ModuleHostId != order.ModuleHostId))
        {
            return 0m;
        }

        if (leg.Id is { } id && _services.Cache.Position(id) is { } position &&
            (!position.IsOpen || position.StrategyId != order.StrategyId || position.ModuleHostId != order.ModuleHostId ||
             position.MarketKey != order.MarketKey || position.AccountId != AccountId))
        {
            return 0m;
        }

        return leg.SignedQuantity;
    }

    public decimal NetPosition(MarketKey marketKey) => _positions.TryGetValue(marketKey, out VenuePosition? p) ? p.SignedQuantity : 0m;

    public void OnAccepted(Order order, VenueOrderId venueOrderId, UnixNanos ts)
    {
        bool changed = Reserve(order);
        Client.RaiseAccepted(order, venueOrderId, ts);
        PublishHolds(changed, ts);
    }

    public void OnRejected(Order order, string reason, UnixNanos ts)
    {
        bool released = Release(order);
        _orders.Remove(order.ClientOrderId);
        Client.RaiseRejected(order, reason, ts);
        PublishHolds(released, ts);
    }

    public void OnCanceled(Order order, UnixNanos ts)
    {
        bool released = Release(order);
        _orders.Remove(order.ClientOrderId);
        _announcedChildren.Remove(order.ClientOrderId);
        Client.RaiseCanceled(order, ts);
        PublishHolds(released, ts);
        HandleContingencyOnClose(order, ts);
    }

    public void OnExpired(Order order, UnixNanos ts)
    {
        bool released = Release(order);
        _orders.Remove(order.ClientOrderId);
        _announcedChildren.Remove(order.ClientOrderId);
        Client.RaiseExpired(order, ts);
        PublishHolds(released, ts);
        HandleContingencyOnClose(order, ts);
    }

    public void OnTriggered(Order order, UnixNanos ts) => Client.RaiseTriggered(order, ts);

    public void OnUpdated(Order order, Quantity quantity, Price? price, Price? triggerPrice, UnixNanos ts) =>
        UpdateReservation(order, quantity, price, triggerPrice, ts, converted: order.QuantityInBase);

    void IMatchingEngineHost.OnQuoteConverted(Order order, Quantity quantity, UnixNanos ts) =>
        UpdateReservation(order, quantity, order.Price, order.TriggerPrice, ts, converted: true);

    private void UpdateReservation(Order order, Quantity quantity, Price? price, Price? triggerPrice, UnixNanos ts, bool converted)
    {
        Quantity remaining = new(quantity.Value - order.FilledQuantity.Value, Math.Max(quantity.Precision, order.FilledQuantity.Precision));
        bool changed = Reserve(order, remaining, price, triggerPrice, converted);
        Client.RaiseUpdated(order, quantity, price, triggerPrice, ts, converted);
        PublishHolds(changed, ts);
    }

    public void OnModifyRejected(Order order, string reason, UnixNanos ts) => Client.RaiseModifyRejected(order, reason, ts);

    public void OnCancelRejected(Order order, string reason, UnixNanos ts) => Client.RaiseCancelRejected(order, reason, ts);

    bool IMatchingEngineHost.CanFundFill(Order order, Quantity quantity, Price price, LiquiditySide side)
    {
        if (_config.AccountType != AccountType.Cash) { return true; }
        var cost = Requirement(order, quantity, price, null, converted: true, executionSide: side);
        return cost is null || CanSpend(order, cost);
    }

    bool IMatchingEngineHost.CanFundPlan(Order order, IEnumerable<(Quantity Size, Price Price)> levels, LiquiditySide side)
    {
        if (_config.AccountType != AccountType.Cash) { return true; }
        // A fill-or-kill walk must cover all prices and all per-execution charges before touching the book.
        Dictionary<Currency, decimal> costs = [];
        foreach (var (size, price) in levels)
        {
            if (Requirement(order, size, price, null, converted: true, executionSide: side) is not { } cost) { continue; }
            foreach (var (currency, amount) in cost) { costs[currency] = costs.GetValueOrDefault(currency) + amount; }
        }

        return CanSpend(order, costs);
    }

    private bool CanSpend(Order order, Dictionary<Currency, decimal> costs)
    {
        foreach (var (currency, amount) in costs)
        {
            if (amount > Spendable(order, currency)) { return false; }
        }

        return true;
    }

    public void OnFilled(Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide, UnixNanos ts) =>
        OnFilled(order, lastQty, lastPx, liquiditySide, ts, null);

    void IMatchingEngineHost.OnFilled(Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide, UnixNanos ts, decimal? fillReferencePrice) =>
        OnFilled(order, lastQty, lastPx, liquiditySide, ts, fillReferencePrice);

    private void OnFilled(Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide, UnixNanos ts, decimal? fillReferencePrice)
    {
        Instrument instrument = _instruments[order.MarketKey];
        Money commission = _feeModel.Commission(instrument, order, lastQty, lastPx, liquiditySide);
        TradeId tradeId = NextTradeId();

        // RaiseFilled updates the shared order and can re-enter the venue through strategy callbacks.
        // Account for this execution and protect the remaining size before dispatching it.
        decimal remaining = order.LeavesQuantity.Value - lastQty.Value;
        // Only executions establish position ownership. An unfilled submission, including a rejected
        // order from another strategy, must never take ownership of an existing exposure.
        _owners[order.MarketKey] = (order.ModuleHostId, order.StrategyId);
        ApplyFillToAccount(instrument, order, lastQty, lastPx, commission);
        if (remaining > 0m)
        {
            Reserve(order, new Quantity(remaining, Math.Max(order.LeavesQuantity.Precision, lastQty.Precision)), converted: true);
        }
        else
        {
            Release(order);
            _orders.Remove(order.ClientOrderId);
        }

        // A partial execution spends some of the inventory shared by a native exit
        // pair. Protect that quantity before the first fill callback can re-enter.
        if (remaining > 0m && LinkedExit(order) is { } sibling && sibling.LeavesQuantity.Value > remaining)
        {
            Quantity adjusted = new(sibling.FilledQuantity.Value + remaining,
                Math.Max(sibling.Quantity.Precision, instrument.SizePrecision));
            OnUpdated(sibling, adjusted, sibling.Price, sibling.TriggerPrice, ts);
        }

        if (remaining <= 0m && _config.SupportContingentOrders && IsLinked(order))
        {
            CancelLinked(order, ts);
        }
        Client.RaiseAccountState(BuildBalances(), _config.AccountType == AccountType.Margin ? BuildMargins() : [], reported: true, ts);
        Client.RaiseFilled(order, tradeId, lastQty, lastPx, commission, liquiditySide, ts, fillReferencePrice);

        // Activate entry children after their parent fill has been applied by the coordinator.
        if (remaining <= 0m && order.Contingency == ContingencyType.Oto)
        {
            HandleContingencyOnFill(order, ts);
        }
    }

    // ----- Contingencies -----

    private void HandleContingencyOnFill(Order filled, UnixNanos ts)
    {
        // Order-list submission always parks exits here, even when sibling management
        // belongs to the strategy. Only the venue can put these parked orders to work.
        if (filled.Contingency == ContingencyType.Oto)
        {
            foreach (Order child in _pendingChildren.Where(c => c.ParentOrderId == filled.ClientOrderId).ToList())
            {
                // An earlier leg can fill immediately and cancel this sibling during release.
                if (!_pendingChildren.Remove(child))
                {
                    continue;
                }

                if (_engines.TryGetValue(child.MarketKey, out OrderMatchingEngine? engine))
                {
                    if (child.IsReduceOnly && !child.IsQuoteQuantity && filled.FilledQuantity < child.Quantity)
                    {
                        OnUpdated(child, filled.FilledQuantity, child.Price, child.TriggerPrice, ts);
                    }

                    // The child was accepted when the list arrived and has been waiting here since; it starts working
                    // under the venue order id its owner already knows, and is not announced as accepted a second time.
                    VenueOrderId? announced = _announcedChildren.Remove(child.ClientOrderId, out VenueOrderId known) ? known : null;
                    PublishHolds(Reserve(child, child.LeavesQuantity, converted: child.QuantityInBase), ts);
                    if (!child.IsClosed)
                    {
                        engine.ProcessOrder(child, ts, announced);
                    }
                }
            }
        }

        // OCO/OUO: cancel the linked orders.
        if (_config.SupportContingentOrders && IsLinked(filled))
        {
            CancelLinked(filled, ts);
        }
    }

    private void HandleContingencyOnClose(Order closed, UnixNanos ts)
    {
        if (_config.SupportContingentOrders && IsLinked(closed))
        {
            CancelLinked(closed, ts);
        }

        if (closed.Contingency == ContingencyType.Oto)
        {
            if (closed.FilledQuantity.Value > 0m)
            {
                HandleContingencyOnFill(closed, ts);
                return;
            }

            foreach (Order child in _pendingChildren.Where(c => c.ParentOrderId == closed.ClientOrderId).ToList())
            {
                if (_pendingChildren.Remove(child))
                {
                    OnCanceled(child, ts);
                }
            }
        }
    }

    private bool IsLinked(Order order) =>
        order.Contingency is ContingencyType.Oco or ContingencyType.Ouo ||
        (order.Contingency != ContingencyType.Oto && _restoredLinks.ContainsKey(order.ClientOrderId));

    private void CancelLinked(Order order, UnixNanos ts)
    {
        IEnumerable<ClientOrderId> linkedIds = _restoredLinks.Remove(order.ClientOrderId, out IReadOnlyList<ClientOrderId>? restored) ? order.LinkedOrderIds.Union(restored) : order.LinkedOrderIds;
        foreach (ClientOrderId linkedId in linkedIds.ToList())
        {
            if (!_orders.TryGetValue(linkedId, out Order? linked) || linked.IsClosed)
            {
                continue;
            }

            if (_pendingChildren.Remove(linked) || linked.Status == OrderStatus.Submitted)
            {
                if (_engines[linked.MarketKey].Deadline(linked) is { } deadline && ts >= deadline)
                {
                    OnExpired(linked, ts);
                }
                else
                {
                    OnCanceled(linked, ts);
                }

                continue;
            }

            if (_engines.TryGetValue(linked.MarketKey, out OrderMatchingEngine? engine) && engine.OpenOrders.Contains(linked))
            {
                engine.ProcessCancel(linked, ts);
            }
        }
    }

    /// <summary>
    /// How much size the venue still has resting ahead of that order at its price. Null for an order that is not
    /// standing in a queue - one that never rested, one that has left the book, or a stop still waiting for its
    /// trigger - and zero for one at the front of the queue, which is not the same thing.
    /// </summary>
    public decimal? SizeAhead(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return _engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine) ? engine.SizeAhead(order.ClientOrderId) : null;
    }

    /// <summary>
    /// Where that order stands among this account's own orders at the same price and side: 1 for the one nearest the
    /// front. The strangers ahead of it are anonymous, so what is known about them is their size, not their number.
    /// </summary>
    public int? QueuePosition(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return _engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine) ? engine.QueuePosition(order.ClientOrderId) : null;
    }

    // ----- Account -----

    /// <summary>
    /// What the account has to hold free before the venue will work the order, currency by currency. On a cash account
    /// that is the currency the order spends, plus the commission wherever the fill does not pay it out of what it
    /// receives; on a margin account it is the initial margin the order would have to post. Null when nothing is
    /// required - a reduce-only order, an order that would close rather than open, or a buy with no price to judge it
    /// by.
    /// </summary>
    private Dictionary<Currency, decimal>? Requirement(Order order, Quantity? quantity, Price? price, Price? triggerPrice, bool converted, LiquiditySide? executionSide = null)
    {
        if (order.IsReduceOnly && executionSide is null)
        {
            return null;
        }

        if (!_instruments.TryGetValue(order.MarketKey, out Instrument? instrument) || !_engines.TryGetValue(order.MarketKey, out OrderMatchingEngine? engine))
        {
            return null;
        }

        decimal? px = (price ?? order.Price ?? triggerPrice ?? order.TriggerPrice)?.Value
            ?? (order.IsBuy ? engine.BestAsk : engine.BestBid) ?? engine.LastPrice;
        Quantity qty = quantity ?? order.Quantity;
        bool quoteBudget = order.IsQuoteQuantity && !converted;
        decimal budget = qty.Value;
        if (quoteBudget)
        {
            if (px is not > 0m)
            {
                return null;
            }

            qty = engine.ContractsForQuote(budget, px.Value);
        }

        if (_config.AccountType != AccountType.Cash)
        {
            return px is { } value ? MarginRequirement(order, instrument, qty, instrument.MakePrice(value)) : null;
        }

        Currency? received = order.IsBuy ? instrument.BaseCurrency : instrument.QuoteCurrency;
        Dictionary<Currency, decimal> required = new();
        if (order.IsBuy)
        {
            if (px is null)
            {
                return null;
            }

            required[instrument.QuoteCurrency] = quoteBudget ? budget : qty.Value * px.Value * instrument.Multiplier.Value;
        }
        else if (instrument.BaseCurrency is { } baseCurrency)
        {
            required[baseCurrency] = qty.Value * instrument.Multiplier.Value;
        }

        if (px is { } commissionPx)
        {
            // The fee has to fit as well: a buy for the whole balance used to be accepted and then took the balance
            // below zero when the commission was charged.
            Money commission = _feeModel.Commission(instrument, order, qty, instrument.MakePrice(commissionPx),
                executionSide ?? (order.IsPostOnly ? LiquiditySide.Maker : LiquiditySide.Taker));
            decimal proceeds = commission.Currency.Equals(received)
                ? qty.Value * instrument.Multiplier.Value * (order.IsBuy ? 1m : commissionPx)
                : 0m;
            if (commission.Amount > proceeds)
            {
                required[commission.Currency] = required.GetValueOrDefault(commission.Currency) + commission.Amount - proceeds;
            }
        }

        return required;
    }

    /// <summary>
    /// The margin a working order holds. A venue does not let one balance back several orders: the margin an order
    /// would have to post is held the moment the order is worked, not when it fills, or an account could commit the
    /// same money as many times over as it can send orders. What closes a position asks for nothing, because closing
    /// gives margin back rather than wanting more.
    /// </summary>
    private VenuePosition? ProjectedMarginPosition(Order order, Instrument instrument, Price price, VenuePosition? filled)
    {
        bool closing = filled is { SignedQuantity: not 0m } && (filled.SignedQuantity > 0m) != order.IsBuy;
        if ((!closing && _config.MarginModel is not TieredMarginModel) || (_config.OmsType == OmsType.Hedging && filled is null))
        {
            return filled;
        }

        var projection = new VenuePosition(filled?.SignedQuantity ?? 0m, filled?.AvgPx ?? 0m);
        // Pure reductions may have no cash hold, but they already claim part of this leg.
        foreach (var (id, other) in _orders)
        {
            if (id == order.ClientOrderId || !other.IsOpen || _pendingChildren.Contains(other) ||
                (order.OrderListId is not null && order.OrderListId == other.OrderListId &&
                    order.LinkedOrderIds.Contains(id) && other.LinkedOrderIds.Contains(order.ClientOrderId)) ||
                other.MarketKey != order.MarketKey || other.Side != order.Side ||
                (_config.OmsType == OmsType.Hedging && !ReferenceEquals(HedgeFor(other), filled)))
            {
                continue;
            }

            Price pendingPrice = other.Price ?? other.TriggerPrice ?? price;
            decimal size = other.IsQuoteQuantity && !other.QuantityInBase
                ? _engines[other.MarketKey].ContractsForQuote(other.LeavesQuantity.Value, pendingPrice.Value).Value
                : other.LeavesQuantity.Value;
            if (size > 0m)
            {
                if (other.IsReduceOnly || (closing && _config.MarginModel is not TieredMarginModel))
                {
                    if (projection.SignedQuantity == 0m || (projection.SignedQuantity > 0m) == other.IsBuy) { continue; }
                    size = Math.Min(size, Math.Abs(projection.SignedQuantity));
                }
                projection.Apply(other.Side, size, pendingPrice.Value, instrument);
            }
        }
        return projection;
    }

    private Dictionary<Currency, decimal>? MarginRequirement(Order order, Instrument instrument, Quantity quantity, Price price)
    {
        decimal leverage = Leverage(order.MarketKey);
        Money Initial(Quantity size, Price entry) => _config.MarginModel.Initial(new MarginRequest(instrument, size, entry, leverage));
        Money margin;
        VenuePosition? current = _config.OmsType == OmsType.Hedging
            ? HedgeFor(order) : _positions.GetValueOrDefault(order.MarketKey);
        current = ProjectedMarginPosition(order, instrument, price, current);
        if (current is { SignedQuantity: not 0m })
        {
            decimal held = Math.Abs(current.SignedQuantity);
            if ((current.SignedQuantity > 0m) != order.IsBuy)
            {
                // A reversal must pay for its opening portion. A pure reduction remains possible even in a deficit.
                if (quantity.Value <= held)
                {
                    return null;
                }

                margin = Initial(new Quantity(quantity.Value - held, Math.Max(instrument.SizePrecision, quantity.Precision)), price);
            }
            else if (_config.MarginModel is TieredMarginModel)
            {
                // The whole resulting position may move into a higher tier, including the contracts already held.
                VenuePosition projected = new(current.SignedQuantity, current.AvgPx);
                projected.Apply(order.Side, quantity.Value, price.Value, instrument);
                Money after = Initial(new Quantity(held + quantity.Value, Math.Max(instrument.SizePrecision, quantity.Precision)), Price.FromDecimal(projected.AvgPx));
                Money before = Initial(new Quantity(held, Math.Max(instrument.SizePrecision, quantity.Precision)), Price.FromDecimal(current.AvgPx));
                margin = new Money(after.Amount - before.Amount, after.Currency);
            }
            else
            {
                margin = Initial(quantity, price);
            }
        }
        else
        {
            margin = Initial(quantity, price);
        }

        return margin.Amount <= 0m ? null : new Dictionary<Currency, decimal> { [margin.Currency] = margin.Amount };
    }

    /// <summary>Why the account cannot carry the order, or null when it can.</summary>
    // Only reciprocal, venue-managed cash exits against the same asset can
    // share a hold. Independent orders and strategy-managed legs reserve in full.
    private Order? SharedExit(Order order) =>
        _config.AccountType == AccountType.Cash && order.IsSell ? LinkedExit(order) : null;

    private Order? LinkedExit(Order order)
    {
        bool updateTogether = _config.AccountType == AccountType.Cash && order.IsSell || order.Contingency == ContingencyType.Ouo;
        if (!_config.SupportContingentOrders || !updateTogether ||
            order.IsQuoteQuantity || order.Contingency is not (ContingencyType.Oco or ContingencyType.Ouo) ||
            order.OrderListId is null || order.LinkedOrderIds.Count != 1 ||
            !_orders.TryGetValue(order.LinkedOrderIds[0], out Order? other))
        {
            return null;
        }

        return other.ClientOrderId != order.ClientOrderId && other.Side == order.Side && !other.IsQuoteQuantity &&
            other.ModuleHostId == order.ModuleHostId && other.StrategyId == order.StrategyId &&
            other.OrderListId == order.OrderListId && other.MarketKey == order.MarketKey &&
            other.Contingency == order.Contingency && other.LinkedOrderIds.Count == 1 &&
            other.LinkedOrderIds[0] == order.ClientOrderId ? other : null;
    }

    private decimal SharedHold(Order order, Currency currency) =>
        SharedExit(order) is { } other ? _reserved.GetValueOrDefault(other.ClientOrderId)?.GetValueOrDefault(currency) ?? 0m : 0m;

    private decimal Spendable(Order order, Currency currency) =>
        Free(currency) + Math.Max(SharedHold(order, currency),
            _reserved.GetValueOrDefault(order.ClientOrderId)?.GetValueOrDefault(currency) ?? 0m);

    private string? Unaffordable(Order order, Quantity? quantity = null, Price? price = null, Price? triggerPrice = null, bool? converted = null)
    {
        Dictionary<Currency, decimal>? required = Requirement(order, quantity, price, triggerPrice, converted ?? order.QuantityInBase);
        if (required is null)
        {
            return null;
        }

        foreach ((Currency currency, decimal amount) in required)
        {
            decimal available = Spendable(order, currency);
            if (available >= amount)
            {
                continue;
            }

            return _config.AccountType == AccountType.Cash
                ? "insufficient balance"
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"insufficient margin: {new Money(amount, currency)} needed at {Leverage(order.MarketKey)}x leverage, {new Money(available, currency)} free");
        }

        return null;
    }

    /// <summary>Holds what the order needs until it fills or closes, so a second order cannot spend the same balance.</summary>
    private bool Reserve(Order order, Quantity? quantity = null, Price? price = null, Price? triggerPrice = null, bool converted = false)
    {
        bool changed = Release(order);
        Dictionary<Currency, decimal>? required = Requirement(order, quantity, price, triggerPrice, converted);
        if (required is null || required.Count == 0)
        {
            return changed;
        }

        _reserved[order.ClientOrderId] = required;
        foreach ((Currency currency, decimal amount) in required)
        {
            _locked[currency] = _locked.GetValueOrDefault(currency) + Math.Max(0m, amount - SharedHold(order, currency));
        }

        return true;
    }

    private bool Release(Order order)
    {
        if (!_reserved.Remove(order.ClientOrderId, out Dictionary<Currency, decimal>? required))
        {
            return false;
        }

        foreach ((Currency currency, decimal amount) in required)
        {
            decimal left = _locked.GetValueOrDefault(currency) - Math.Max(0m, amount - SharedHold(order, currency));
            if (left <= 0m)
            {
                _locked.Remove(currency);
            }
            else
            {
                _locked[currency] = left;
            }
        }

        return true;
    }

    /// <summary>
    /// Publishes the account when a hold was taken or given back. Balances only move on a fill, but what is free changes
    /// the moment an order rests or stops resting, and a strategy reading its account has to see that.
    /// </summary>
    private void PublishHolds(bool changed, UnixNanos ts)
    {
        if (changed)
        {
            Client.RaiseAccountState(BuildBalances(), _config.AccountType == AccountType.Margin ? BuildMargins() : [], reported: true, ts);
        }
    }

    /// <summary>
    /// The balance nothing has claimed yet: what is there, less the holds taken for working orders, and on a margin
    /// account less the margin its open positions are already posting.
    /// </summary>
    private decimal Free(Currency currency)
    {
        decimal claimed = _locked.GetValueOrDefault(currency);
        decimal equity = _balances.GetValueOrDefault(currency);
        if (_config.AccountType == AccountType.Margin)
        {
            claimed += TotalInitialMargin(currency);
            foreach (var (market, position) in Exposure())
            {
                if (position.SignedQuantity != 0m && _instruments.TryGetValue(market, out Instrument? instrument) &&
                    instrument.SettlementCurrency == currency && MarkPrice(market) is { } price)
                {
                    equity += Unrealized(instrument, position, price);
                }
            }
        }

        return equity - claimed;
    }

    private VenuePosition? HedgeFor(Order order)
    {
        if (!_hedges.TryGetValue(order.MarketKey, out List<VenuePosition>? legs)) { return null; }
        PositionId? assigned = order.PositionId ?? _services.Cache.PositionIdFor(order.ClientOrderId);
        if (assigned is null && order.ParentOrderId is { } parent &&
            _services.Cache.Order(parent) is { } entry && entry.StrategyId == order.StrategyId &&
            entry.MarketKey == order.MarketKey && entry.Contingency == ContingencyType.Oto)
        {
            assigned = entry.PositionId ?? _services.Cache.PositionIdFor(parent);
        }

        return legs.Find(leg => leg.Origin == order || (assigned is not null && leg.Id == assigned))
            ?? ((order.IsReduceOnly && assigned is null) || (!order.IsReduceOnly && assigned is not null)
                ? legs.Find(leg => leg.Origin is null && leg.Id is null && (leg.SignedQuantity > 0m) != order.IsBuy)
                : null);
    }

    private void ApplyFillToAccount(Instrument instrument, Order order, Quantity lastQty, Price lastPx, Money commission)
    {
        decimal qty = lastQty.Value;
        decimal px = lastPx.Value;
        VenuePosition position = GetPosition(instrument.Id);
        // Keep the net for funding and the module API. Opposite hedges are
        // separate assets until an execution is allocated against a specific leg.
        decimal realized = position.Apply(order.Side, qty, px, instrument);
        if (_config.OmsType == OmsType.Hedging)
        {
            if (!_hedges.TryGetValue(instrument.Id, out List<VenuePosition>? legs))
            {
                legs = [];
                _hedges.Add(instrument.Id, legs);
            }

            VenuePosition? leg = HedgeFor(order);

            if (leg is null)
            {
                leg = new VenuePosition { Origin = order };
                legs.Add(leg);
            }

            realized = leg.Apply(order.Side, qty, px, instrument);
            if (leg.SignedQuantity == 0m)
            {
                legs.Remove(leg);
            }
        }

        if (_config.AccountType == AccountType.Cash)
        {
            decimal notional = qty * px * instrument.Multiplier.Value;
            Adjust(instrument.QuoteCurrency, order.IsBuy ? -notional : notional);
            if (instrument.BaseCurrency is { } baseCurrency)
            {
                Adjust(baseCurrency, (order.IsBuy ? qty : -qty) * instrument.Multiplier.Value);
            }
        }
        else
        {
            Adjust(instrument.SettlementCurrency, realized);
        }

        if (commission.Currency.Equals(instrument.SettlementCurrency))
        {
            Adjust(commission.Currency, -commission.Amount);
        }
        else
        {
            AdjustOutsidePosition(commission.Currency, -commission.Amount);
        }
    }

    private IEnumerable<(MarketKey Key, VenuePosition Position)> Exposure()
    {
        foreach ((MarketKey key, VenuePosition net) in _positions)
        {
            if (_hedges.TryGetValue(key, out List<VenuePosition>? legs))
            {
                foreach (VenuePosition leg in legs)
                {
                    yield return (key, leg);
                }
            }
            else if (net.SignedQuantity != 0m)
            {
                yield return (key, net);
            }
        }
    }

    private VenuePosition GetPosition(MarketKey marketKey)
    {
        if (!_positions.TryGetValue(marketKey, out VenuePosition? position))
        {
            position = new VenuePosition();
            _positions[marketKey] = position;
        }

        return position;
    }

    // These amounts never enter Position.RealizedPnl. Accumulate once, not once per sample.
    private readonly Dictionary<Currency, decimal> _adjustments = new();

    internal IReadOnlyDictionary<Currency, decimal> Adjustments => _adjustments;

    private void AdjustOutsidePosition(Currency currency, decimal amount)
    {
        Adjust(currency, amount);
        _adjustments[currency] = _adjustments.GetValueOrDefault(currency) + amount;
    }

    private void Adjust(Currency currency, decimal amount) => _balances[currency] = _balances.GetValueOrDefault(currency) + amount;

    private List<AccountBalance> BuildBalances()
    {
        List<AccountBalance> balances = new();
        foreach ((Currency currency, decimal amount) in _balances)
        {
            Money total = new(amount, currency);
            decimal claim = _locked.GetValueOrDefault(currency)
                + (_config.AccountType == AccountType.Margin ? TotalInitialMargin(currency) : 0m);
            Money locked = new(Math.Clamp(claim, 0m, Math.Max(0m, amount)), currency);

            balances.Add(AccountBalance.Of(total, locked));
        }

        return balances;
    }

    private List<MarginBalance> BuildMargins()
    {
        // Account state has one margin row per market. Sum each independent
        // leg's model requirements, including equal and opposite quantities.
        Dictionary<MarketKey, MarginBalance> margins = new();
        foreach ((MarketKey marketKey, VenuePosition position) in Exposure())
        {
            Instrument instrument = _instruments[marketKey];
            Quantity quantity = new(Math.Abs(position.SignedQuantity), instrument.SizePrecision);
            Price price = Price.FromDecimal(position.AvgPx);
            MarginRequest request = new(instrument, quantity, price, Leverage(marketKey));
            Money initial = _config.MarginModel.Initial(request);
            Money maintenance = _config.MarginModel.Maintenance(request);
            if (margins.TryGetValue(marketKey, out var previous))
            {
                initial += previous.Initial;
                maintenance += previous.Maintenance;
            }

            margins[marketKey] = new MarginBalance(initial, maintenance, marketKey);
        }

        return [.. margins.Values];
    }

    private decimal TotalInitialMargin(Currency currency) => BuildMargins().Where(m => m.Currency.Equals(currency)).Sum(m => m.Initial.Amount);

    // ----- Reports (for reconciliation tests) -----

    public ExecutionMassStatus GenerateMassStatus()
    {
        List<OrderStatusReport> orders = new();
        foreach (OrderMatchingEngine engine in _engines.Values)
        {
            foreach (Order order in engine.OpenOrders)
            {
                orders.Add(Report(order, engine.VenueOrderIdFor(order.ClientOrderId) ?? new VenueOrderId("V-0")));
            }
        }

        foreach (Order order in _pendingChildren)
        {
            orders.Add(Report(order, _announcedChildren[order.ClientOrderId]));
        }

        List<PositionStatusReport> positions = new();
        foreach ((MarketKey id, VenuePosition position) in Exposure())
        {
            if (position.SignedQuantity == 0m)
            {
                continue;
            }

            Instrument instrument = _instruments[id];
            positions.Add(new PositionStatusReport(AccountId, id, position.SignedQuantity > 0m ? PositionSide.Long : PositionSide.Short,
                new Quantity(Math.Abs(position.SignedQuantity), instrument.SizePrecision), Now, Now, Guid.NewGuid(), position.Id, position.AvgPx));
        }

        return new ExecutionMassStatus(Client.ClientId, AccountId, Venue, orders, [], positions, Now, Guid.NewGuid());
    }

    private OrderStatusReport Report(Order order, VenueOrderId id)
    {
        (decimal? offset, TrailingOffsetType type) = order switch
        {
            TrailingStopMarketOrder market => (market.TrailingOffset, market.TrailingOffsetType),
            TrailingStopLimitOrder limit => (limit.TrailingOffset, limit.TrailingOffsetType),
            _ => ((decimal?)null, TrailingOffsetType.Price),
        };
        return new OrderStatusReport(AccountId, order.MarketKey, order.ClientOrderId, id,
            order.Side, order.Type, order.TimeInForce, order.Status, order.Quantity, order.FilledQuantity,
            order.TsAccepted ?? order.CreatedTime, order.TsLast, Now, Guid.NewGuid(), order.Price,
            order.TriggerPrice, order.TriggerType, offset, type, order.DisplayQuantity, order.AvgPx,
            order.IsPostOnly, order.IsReduceOnly, order.ExpireTime, order.OrderListId, order.Contingency,
            TsTriggered: order.Events.OfType<OrderTriggered>().LastOrDefault()?.EventTime, Tags: order.Tags);
    }

    public override string ToString() => $"SimulatedExchange({Venue}, {_config.AccountType}, balances=[{string.Join(", ", _balances.Select(kv => kv.Value.ToString(CultureInfo.InvariantCulture) + " " + kv.Key.Code))}])";

    /// <summary>
    /// Venue-side net position used for reduce-only checks and margin P&amp;L.
    /// </summary>
    private sealed class VenuePosition
    {
        public VenuePosition()
        {
        }

        public VenuePosition(decimal signedQuantity, decimal avgPx)
        {
            SignedQuantity = signedQuantity;
            AvgPx = avgPx;
        }

        public Order? Origin { get; init; }

        public PositionId? RestoredId { get; init; }

        public PositionId? Id => RestoredId ?? Origin?.PositionId;

        public decimal SignedQuantity { get; private set; }

        public decimal AvgPx { get; private set; }

        /// <summary>Applies a fill and returns the realized P&amp;L in the settlement currency.</summary>
        public decimal Apply(OrderSide side, decimal qty, decimal px, Instrument instrument)
        {
            decimal signed = side == OrderSide.Buy ? qty : -qty;
            decimal realized = 0m;

            if (SignedQuantity == 0m || Math.Sign(SignedQuantity) == Math.Sign(signed))
            {
                decimal total = Math.Abs(SignedQuantity) + qty;
                AvgPx = SignedQuantity == 0m ? px
                    : instrument.IsInverse ? total / (Math.Abs(SignedQuantity) / AvgPx + qty / px)
                    : (AvgPx * Math.Abs(SignedQuantity) + px * qty) / total;
                SignedQuantity += signed;
                return 0m;
            }

            decimal closeQty = Math.Min(qty, Math.Abs(SignedQuantity));
            bool wasLong = SignedQuantity > 0m;
            decimal raw = instrument.IsInverse
                ? ((1m / AvgPx) - (1m / px)) * closeQty * instrument.Multiplier.Value
                : (px - AvgPx) * closeQty * instrument.Multiplier.Value;
            realized = wasLong ? raw : -raw;

            decimal remainder = qty - closeQty;
            SignedQuantity += signed;
            if (remainder > 0m)
            {
                AvgPx = px;
            }
            else if (SignedQuantity == 0m)
            {
                AvgPx = 0m;
            }

            return realized;
        }
    }
    /// <summary>
    /// What an added behaviour is allowed to see and do (R8.19). Its own type rather than the exchange implementing
    /// the interface, so a module is handed a surface it cannot reach past: it can read positions, prices and
    /// notionals, and it can move money. There is no way from here to fill an order, cancel one or change a
    /// position, because a behaviour that needed to do those is the matching engine and belongs in it.
    /// </summary>
    private sealed class ModuleState(SimulatedExchange exchange) : ISimulatedVenueState, IRolloverExposure
    {
        public Venue Venue => exchange.Venue;

        public ILogger Log => exchange._log;

        public IReadOnlyList<(MarketKey MarketKey, decimal SignedQuantity)> OpenPositions =>
            [.. exchange._positions
                .Where(p => p.Value.SignedQuantity != 0m)
                .OrderBy(p => p.Key.Value, StringComparer.Ordinal)
                .Select(p => (p.Key, p.Value.SignedQuantity))];

        IEnumerable<(MarketKey Market, decimal Signed, decimal? Notional)> IRolloverExposure.Legs =>
            exchange.Config.AccountType == AccountType.Cash ? [] : exchange.Exposure().Select(row =>
            {
                Instrument instrument = exchange._instruments[row.Key];
                decimal? price = Price(row.Key);
                decimal size = Math.Abs(row.Position.SignedQuantity);
                decimal? value = price is > 0m ? size * instrument.Multiplier.Value *
                    (instrument.IsInverse ? 1m / price.Value : price.Value) : null;
                return (row.Key, row.Position.SignedQuantity, value);
            }).ToArray();

        public Instrument? Instrument(MarketKey marketKey) =>
            exchange._instruments.GetValueOrDefault(marketKey);

        public decimal? Price(MarketKey marketKey) =>
            exchange._engines.TryGetValue(marketKey, out OrderMatchingEngine? engine)
                ? engine.LatestPrice
                : null;

        public decimal? Notional(MarketKey marketKey)
        {
            if (Instrument(marketKey) is not { } instrument
                || !exchange._positions.TryGetValue(marketKey, out VenuePosition? position)
                || position.SignedQuantity == 0m
                || Price(marketKey) is not { } price
                || price <= 0m)
            {
                return null;
            }

            // Valued the way this venue values it, which is the same arithmetic funding uses: an inverse instrument
            // is quoted the other way up, and a contract is a multiple of the instrument's own unit.
            decimal size = Math.Abs(position.SignedQuantity);
            return instrument.IsInverse
                ? size * instrument.Multiplier.Value / price
                : size * price * instrument.Multiplier.Value;
        }

        public void Charge(string module, Money amount, string reason, UnixNanos ts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(module);
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
            if (amount.Amount == 0m)
            {
                // Nothing moved, so nothing happened - and recording it would make the run claim a behaviour
                // applied when it did not.
                return;
            }

            exchange.AdjustOutsidePosition(amount.Currency, amount.Amount);
            exchange._moduleCharges.Add(new ModuleCharge(module, amount, reason, ts));
            exchange._log.LogInformation("{Module} charged {Amount}: {Reason}", module, amount, reason);
            exchange.Client.RaiseAccountState(
                exchange.BuildBalances(),
                exchange._config.AccountType == AccountType.Margin ? exchange.BuildMargins() : [],
                reported: true,
                ts);
            if (amount.Amount < 0m)
            {
                exchange.CheckMargin(ts);
            }
        }
    }
}
