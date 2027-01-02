using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Model.Accounts;

/// <summary>
/// An account at a venue. State evolves by applying <see cref="AccountState"/> events.
/// </summary>
public abstract class Account
{
    private readonly List<AccountState> _events = new();
    private readonly Dictionary<Currency, AccountBalance> _balances = new();
    private IReadOnlyDictionary<MarketKey, SecurityBalance>? _securities;

    protected Account(AccountState initial, bool calculateAccountState)
    {
        ArgumentNullException.ThrowIfNull(initial);
        Id = initial.AccountId;
        Type = initial.AccountType;
        BaseCurrency = initial.BaseCurrency;
        Calculated = calculateAccountState;
        Apply(initial);
    }

    public AccountId Id { get; }

    public AccountType Type { get; }

    public Currency? BaseCurrency { get; }

    /// <summary>True when the engine computes balances itself rather than relying on venue reports.</summary>
    public bool Calculated { get; }

    public bool IsMultiCurrency => BaseCurrency is null;

    public IReadOnlyDictionary<Currency, AccountBalance> Balances => _balances;

    /// <summary>The latest complete holdings snapshot, or null until one has been reported.</summary>
    public IReadOnlyDictionary<MarketKey, SecurityBalance>? Securities => _securities;

    public IReadOnlyList<AccountState> Events => _events;

    public AccountState LastEvent => _events[^1];

    public int EventCount => _events.Count;

    public IReadOnlyCollection<Currency> Currencies => _balances.Keys;

    public Money? BalanceTotal(Currency? currency = null) => Lookup(currency)?.Total;

    public Money? BalanceFree(Currency? currency = null) => Lookup(currency)?.Free;

    public Money? BalanceLocked(Currency? currency = null) => Lookup(currency)?.Locked;

    public AccountBalance? Balance(Currency? currency = null) => Lookup(currency);

    private AccountBalance? Lookup(Currency? currency)
    {
        Currency? key = currency ?? BaseCurrency;
        if (key is null)
        {
            throw new InvalidOperationException("Currency must be specified for a multi-currency account.");
        }

        return _balances.TryGetValue(key, out AccountBalance? balance) ? balance : null;
    }

    public virtual void Apply(AccountState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.AccountId != Id)
        {
            throw new ArgumentException($"AccountState id {state.AccountId} does not match account {Id}.", nameof(state));
        }

        if (state.AccountType != Type)
        {
            throw new ArgumentException($"AccountState type {state.AccountType} does not match {Type}.", nameof(state));
        }

        // Build snapshots before mutating balances. Identical repeats are harmless, while
        // conflicting entries for the same key cannot partly apply an update.
        Dictionary<MarketKey, SecurityBalance>? securities = state.Securities is null
            ? null
            : Deduplicate(state.Securities, static row => row.MarketKey, "security");
        Dictionary<Currency, AccountBalance> balances = Deduplicate(state.Balances, static row => row.Currency, "balance");
        UpdateBalances(balances.Values);

        _securities = securities ?? _securities;
        _events.Add(state);
    }

    internal static Dictionary<TKey, TValue> Deduplicate<TKey, TValue>(
        IReadOnlyList<TValue> rows,
        Func<TValue, TKey> keyOf,
        string kind)
        where TKey : notnull
        where TValue : class
    {
        Dictionary<TKey, TValue> unique = new(rows.Count);
        foreach (TValue row in rows)
        {
            ArgumentNullException.ThrowIfNull(row, nameof(rows));
            TKey key = keyOf(row);
            if (unique.TryGetValue(key, out TValue? existing))
            {
                if (!EqualityComparer<TValue>.Default.Equals(existing, row))
                {
                    throw new ArgumentException($"An account report cannot contain conflicting {kind} entries for {key}.", "state");
                }

                continue;
            }

            unique.Add(key, row);
        }

        return unique;
    }

    /// <summary>
    /// Directly replaces a balance (used by the engine when it computes account state itself).
    /// </summary>
    public void UpdateBalance(AccountBalance balance)
    {
        ArgumentNullException.ThrowIfNull(balance);
        _balances.Remove(balance.Currency);
        _balances.Add(balance.Currency, balance);
    }

    public void UpdateBalances(IEnumerable<AccountBalance> balances)
    {
        foreach (AccountBalance balance in balances)
        {
            UpdateBalance(balance);
        }
    }

    /// <summary>
    /// Computes the commission for a fill on this account.
    /// </summary>
    public Money CalculateCommission(Instrument instrument, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide, bool useQuoteForInverse = false)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return instrument.CalculateCommission(lastQty, lastPx, liquiditySide, useQuoteForInverse);
    }

    /// <summary>
    /// Computes the balance changes caused by a fill, in the instrument's currencies.
    /// </summary>
    public abstract IReadOnlyList<Money> CalculatePnls(Instrument instrument, OrderFilled fill, Positions.Position? position);

    public override string ToString() => $"{GetType().Name}(id={Id}, type={Type}, base={BaseCurrency?.Code ?? "None"}, balances=[{string.Join(", ", _balances.Values.Select(b => b.Total))}])";
}

/// <summary>
/// A spot/cash account: buying an asset consumes quote currency and adds base currency.
/// </summary>
public sealed class CashAccount : Account
{
    public CashAccount(AccountState initial, bool calculateAccountState = false)
        : base(initial, calculateAccountState)
    {
    }

    public override IReadOnlyList<Money> CalculatePnls(Instrument instrument, OrderFilled fill, Positions.Position? position)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(fill);

        Currency quote = instrument.QuoteCurrency;
        Currency? baseCurrency = instrument.BaseCurrency;
        decimal notional = fill.LastQty.Value * fill.LastPx.Value * instrument.Multiplier.Value;
        List<Money> pnls = new(2);

        if (baseCurrency is not null)
        {
            decimal units = fill.LastQty.Value * instrument.Multiplier.Value;
            Money baseChange = new(fill.IsBuy ? units : -units, baseCurrency);
            pnls.Add(baseChange);
        }

        Money quoteChange = new(fill.IsBuy ? -notional : notional, quote);
        pnls.Add(quoteChange);
        return pnls;
    }

    /// <summary>
    /// Amount of a currency that an open order locks.
    /// </summary>
    public Money CalculateBalanceLocked(Instrument instrument, OrderSide side, Quantity quantity, Price price, bool useQuoteForInverse = false)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        if (side == OrderSide.Buy)
        {
            Money notional = instrument.NotionalValue(quantity, price, useQuoteForInverse);
            return notional;
        }

        return instrument.BaseCurrency is { } asset
            ? new Money(quantity.Value * instrument.Multiplier.Value, asset)
            : Money.Zero(instrument.QuoteCurrency);
    }
}

/// <summary>
/// A margin account: positions are settled in the instrument's settlement currency with leverage.
/// </summary>
public sealed class MarginAccount : Account
{
    private readonly Dictionary<MarketKey, decimal> _leverages = new();
    private readonly Dictionary<MarketKey, MarginBalance> _margins = new();
    private decimal _defaultLeverage = 1m;

    public MarginAccount(AccountState initial, bool calculateAccountState = false)
        : base(initial, calculateAccountState)
    {
    }

    public decimal DefaultLeverage
    {
        get => _defaultLeverage;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1m);
            _defaultLeverage = value;
        }
    }

    /// <summary>
    /// How this account's margin is worked out (R4.12). The engine's own flat rate until it is given another - a tiered
    /// table, or a model of somebody's own - and whatever is here is what the risk engine judges an order against.
    /// </summary>
    public IMarginModel MarginModel { get; set; } = RateMarginModel.Default;

    public IReadOnlyDictionary<MarketKey, decimal> Leverages => _leverages;

    public IReadOnlyDictionary<MarketKey, MarginBalance> Margins => _margins;

    public void SetDefaultLeverage(decimal leverage)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(leverage, 1m);
        DefaultLeverage = leverage;
    }

    public void SetLeverage(MarketKey marketKey, decimal leverage)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(leverage, 1m);
        _leverages[marketKey] = leverage;
    }

    public decimal Leverage(MarketKey marketKey) => _leverages.TryGetValue(marketKey, out decimal leverage) ? leverage : DefaultLeverage;

    public override void Apply(AccountState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.DefaultLeverage is { } reported)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(reported, 1m);
        }

        if (state.Leverages is { } grants)
        {
            foreach (decimal value in grants.Values)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1m);
            }
        }

        Dictionary<MarketKey, MarginBalance> margins = Deduplicate(state.Margins, static row => row.MarketKey, "margin");

        base.Apply(state);
        // The margin list is a snapshot, including the empty list when the final position closes.
        _margins.Clear();
        foreach ((MarketKey marketKey, MarginBalance margin) in margins)
        {
            _margins[marketKey] = margin;
        }

        // What the venue grants, when it says. A state that says nothing about leverage leaves what the account was
        // told last time, so a venue that reports it once does not have to repeat it on every balance change.
        if (state.DefaultLeverage is { } fallback)
        {
            SetDefaultLeverage(fallback);
        }

        if (state.Leverages is { } leverages)
        {
            foreach ((MarketKey marketKey, decimal leverage) in leverages)
            {
                SetLeverage(marketKey, leverage);
            }
        }
    }

    public void UpdateMargin(MarginBalance margin)
    {
        ArgumentNullException.ThrowIfNull(margin);
        _margins[margin.MarketKey] = margin;
    }

    public void ClearMargin(MarketKey marketKey) => _margins.Remove(marketKey);

    public Money CalculateInitialMargin(Instrument instrument, Quantity quantity, Price price, bool useQuoteForInverse = false)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return MarginModel.Initial(Request(instrument, quantity, price, useQuoteForInverse));
    }

    public Money CalculateMaintenanceMargin(Instrument instrument, Quantity quantity, Price price, bool useQuoteForInverse = false)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return MarginModel.Maintenance(Request(instrument, quantity, price, useQuoteForInverse));
    }

    private MarginRequest Request(Instrument instrument, Quantity quantity, Price price, bool useQuoteForInverse) =>
        new(instrument, quantity, price, Leverage(instrument.Id), useQuoteForInverse);

    public override IReadOnlyList<Money> CalculatePnls(Instrument instrument, OrderFilled fill, Positions.Position? position)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(fill);

        if (position is null || position.EventCount == 0)
        {
            return [];
        }

        // Realized P&L is the change in the position's realized P&L caused by this fill (excluding commission, which is applied separately).
        OrderFilled last = position.LastEvent;
        if (last.TradeId != fill.TradeId || last.ClientOrderId != fill.ClientOrderId)
        {
            return [];
        }

        Money realized = position.RealizedPnl;
        decimal priorRealized = 0m;
        if (position.EventCount > 1)
        {
            priorRealized = PriorRealized(instrument, position);
        }

        Money delta = new(realized.Amount - priorRealized, realized.Currency);
        if (fill.Commission.Currency.Equals(delta.Currency))
        {
            delta += fill.Commission; // commission is deducted separately by the caller
        }

        return delta.IsZero ? [] : [delta];
    }

    private static decimal PriorRealized(Instrument instrument, Positions.Position position)
    {
        // Replay all but the last fill to obtain the realized P&L before this fill.
        Positions.Position replay = new(instrument, position.Events[0]);
        for (int i = 1; i < position.EventCount - 1; i++)
        {
            replay.Apply(position.Events[i]);
        }

        return replay.RealizedPnl.Amount;
    }
}
