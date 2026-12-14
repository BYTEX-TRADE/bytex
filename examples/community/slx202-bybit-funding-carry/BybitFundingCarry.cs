// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.BybitCarry;

/// <summary>Trade the receiving side of persistent funding only after confirmation by the hourly close.</summary>
public sealed class BybitFundingCarry : Strategy<BybitFundingCarryConfig>
{
    private const long Hour = UnixNanos.NanosPerHour;
    private const long Interval = 8 * Hour;
    private const string StateKey = "bybit-carry-v1";
    private static readonly CandleSeries _series = CandleSeries.Parse("bx-candle:v2/BYBIT/BTCUSDT-PERP/hour/1/last/provider");
    private static readonly MarketKey _market = _series.MarketKey;
    private Checkpoint _state = new();

    public BybitFundingCarry(BybitFundingCarryConfig config) : base(config)
    {
        config.Validate();
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(_market) is not CryptoPerpetual { IsInverse: false } contract ||
            contract.SettlementCurrency.Code != "USDT" || contract.Multiplier.Value != 1m ||
            Cache.AccountForVenue(_market.Venue) is not MarginAccount)
        {
            throw new InvalidOperationException("Expected a unit BTC linear contract and a BYBIT margin account in USDT.");
        }

        SubscribeBars(_series);
        SubscribeFundingRates(_market);
    }

    protected override void OnStop()
    {
        UnsubscribeFundingRates(_market);
        UnsubscribeBars(_series);
    }

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        if (bar.CandleSeries != _series || bar.IsRevision || time <= _state.LastBar)
        {
            return;
        }

        decimal close = bar.Close.Value;
        if (time % Hour != 0 || bar.Low.Value <= 0m || close < bar.Low.Value || close > bar.High.Value ||
            bar.Open.Value < bar.Low.Value || bar.Open.Value > bar.High.Value)
        {
            throw new InvalidDataException("Expected a completed UTC hourly bar.");
        }

        // Preserve recursive seeds directly. A gap starts a fresh warm-up and invalidates an existing trade.
        if (time - _state.LastBar != Hour)
        {
            _state.Samples = 0;
        }

        decimal previous = _state.Samples == 0 ? close : _state.Close;
        decimal range = Math.Max(previous, bar.High.Value) - Math.Min(previous, bar.Low.Value);
        _state.Samples++;
        _state.Ema = _state.Samples == 1 ? close : _state.Ema + 2m * (close - _state.Ema) / (Config.EmaHours + 1m);
        _state.Atr = _state.Samples == 1 ? range :
            _state.Atr + (range - _state.Atr) / Math.Min(_state.Samples, Config.AtrHours);
        _state.Close = close;
        _state.LastBar = time;

        // At a common boundary let the venue apply funding to the surviving quantity before a discretionary exit.
        if (time % Interval != 0 || _state.LastFunding == time)
        {
            Decide(time, settlement: _state.LastFunding == time);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        long time = update.EventTime.Value;
        if (update.MarketKey != _market || time <= _state.LastFunding || time % Interval != 0)
        {
            return;
        }

        if (time - _state.LastFunding != Interval)
        {
            _state.Rates.Clear();
        }

        _state.LastFunding = time;
        _state.FundingUpdates++;
        _state.Rates.Enqueue(update.Rate);
        if (_state.Rates.Count > Config.Settlements)
        {
            _state.Rates.Dequeue();
        }

        if (_state.LastBar == time)
        {
            Decide(time, settlement: true);
        }
    }

    private Position? Holding() => Cache.PositionsOpen(marketKey: _market, strategyId: StrategyId).SingleOrDefault();

    private void Decide(long time, bool settlement)
    {
        Position? position = Holding();
        Instrument contract = Cache.Instrument(_market)!;
        Account account = Cache.AccountForVenue(_market.Venue)!;
        decimal cash = account.BalanceTotal(contract.SettlementCurrency)?.Amount
            ?? throw new InvalidOperationException("No USDT balance.");
        decimal equity = cash + (position?.UnrealizedPnl(contract.MakePrice(_state.Close)).Amount ?? 0m);
        UpdateRisk(time, equity);

        bool ready = _state.Samples >= Math.Max(Config.EmaHours, Config.AtrHours) &&
            _state.Rates.Count == Config.Settlements && _state.LastFunding == time - time % Interval;
        decimal mean = ready ? _state.Rates.Average() : 0m;
        bool blocked = _state.Halted || _state.DayLocked;
        if (position != null)
        {
            Manage(position, time, blocked, ready, mean);
            return;
        }

        if (!settlement || !ready || blocked || time < _state.NextEntry || _state.Atr <= 0m ||
            Cache.OrdersInflight(marketKey: _market, strategyId: StrategyId).Count != 0 ||
            Cache.OrdersOpenCount(marketKey: _market, strategyId: StrategyId) != 0)
        {
            return;
        }

        decimal latest = _state.Rates.Last();
        if (mean >= Config.ShortThreshold && latest > 0m && _state.Close < _state.Ema)
        {
            Enter(contract, account, OrderSide.Sell);
        }
        else if (mean <= Config.LongThreshold && latest < 0m && _state.Close > _state.Ema)
        {
            Enter(contract, account, OrderSide.Buy);
        }
    }

    private void UpdateRisk(long time, decimal equity)
    {
        long day = time / UnixNanos.NanosPerDay;
        if (_state.Day != day)
        {
            _state.Day = day;
            _state.DayStart = _state.LastEquity ?? equity;
            _state.DayLocked = false;
        }

        _state.LastEquity = equity;
        _state.Peak = Math.Max(_state.Peak, equity);
        _state.DayLocked |= equity <= _state.DayStart * (1m - Config.DailyLossLimit);
        _state.Halted |= equity <= _state.Peak * (1m - Config.DrawdownLimit);
    }

    private void Enter(Instrument contract, Account account, OrderSide side)
    {
        decimal free = account.BalanceFree(contract.SettlementCurrency)?.Amount ?? 0m;
        decimal tick = contract.PriceIncrement.Value;
        decimal distance = Math.Ceiling(Config.StopAtr * _state.Atr / tick) * tick;
        if (free <= 0m || distance >= _state.Close - tick)
        {
            return;
        }

        // Budget both taker fees and adverse ticks, using the higher possible stop price for the exit fee.
        decimal entry = _state.Close + tick;
        decimal cost = distance + 2m * tick + contract.TakerFee * (2m * entry + distance + tick);
        decimal size = Math.Min(free * Config.RiskFraction / cost, free * Config.NotionalFraction / entry);
        Quantity quantity = contract.MakeQuantity(Math.Min(size, contract.MaxQuantity?.Value ?? size), roundDown: true);
        if (quantity.IsZero || quantity.Value < (contract.MinQuantity?.Value ?? 0m) ||
            quantity.Value * (_state.Close - tick - distance) < (contract.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        // An immediate fill can call OnPositionOpened before SubmitOrder returns.
        _state.Distance = distance;
        SubmitOrder(OrderFactory.Market(_market, side, quantity, TimeInForce.Ioc, tags: ["CARRY"]));
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        _state.EntryId = e.OpeningOrderId;
        _state.Exit = null;
        decimal direction = e.Side == PositionSide.Long ? 1m : -1m;
        _state.Stop = e.AvgPxOpen - direction * _state.Distance;
        _state.Target = e.AvgPxOpen + direction * Config.TargetR * _state.Distance;
        Price trigger = Cache.Instrument(_market)!.MakePrice(_state.Stop);
        Order protection = OrderFactory.StopMarket(_market, e.Side.ClosingSide(), e.Quantity, trigger,
            reduceOnly: true, tags: ["ATR"]);
        _state.StopId = protection.ClientOrderId;
        SubmitOrder(protection, e.PositionId);
    }

    private Order? StopOrder() => _state.StopId is { } id ? Cache.Order(id) : null;

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (e.ClientOrderId == _state.StopId && e is OrderDenied or OrderRejected or OrderCanceled or OrderExpired &&
            Holding() is { } position)
        {
            RequestExit(position, "STOP_LOST");
        }
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        // Cover additional fills of the opening order. A reduction is already protected by reduce-only semantics.
        if (e.Quantity == e.PeakQuantity && StopOrder() is { IsOpen: true, IsPending: false } stop &&
            stop.LeavesQuantity.Value < e.Quantity.Value)
        {
            ModifyOrder(stop, quantity: e.Quantity);
        }
    }

    private void Manage(Position position, long time, bool blocked, bool ready, decimal mean)
    {
        Order? stop = StopOrder();
        if (_state.EntryId != position.OpeningOrderId || _state.Distance <= 0m ||
            stop is not { Type: OrderType.StopMarket, IsOpen: true, IsReduceOnly: true } ||
            stop.Side != position.Side.ClosingSide() || stop.LeavesQuantity.Value != position.Quantity.Value ||
            stop.TriggerPrice?.Value != _state.Stop)
        {
            _state.Exit = "UNPROTECTED";
        }
        else if (blocked || !ready)
        {
            _state.Exit = "RISK";
        }
        else if (position.IsLong ? _state.Close >= _state.Target : _state.Close <= _state.Target)
        {
            _state.Exit = "TARGET";
        }
        else if (time - position.TsOpened.Value >= Config.MaxHoldHours * Hour)
        {
            _state.Exit = "TIME";
        }
        else if (position.IsLong ? mean > 0m : mean < 0m)
        {
            _state.Exit = "CARRY_FLIP";
        }

        if (_state.Exit is { } reason)
        {
            RequestExit(position, reason);
        }
    }

    private void RequestExit(Position position, string reason)
    {
        _state.Exit = reason;
        if (Cache.OrdersInflight(marketKey: _market, strategyId: StrategyId).Count == 0)
        {
            // Keep the reduce-only stop live until flat. Retry any unfilled IOC remainder at the next decision.
            ClosePosition(position, tags: [reason], timeInForce: TimeInForce.Ioc);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        // Also remove an orphaned stop if a restored position had no matching checkpoint.
        foreach (Order stop in Cache.OrdersOpen(marketKey: _market, strategyId: StrategyId)
            .Where(o => o.Type == OrderType.StopMarket).ToArray())
        {
            CancelOrder(stop);
        }

        _state.Closed++;
        _state.NetPricePnl += e.RealizedPnl.Amount;
        _state.NextEntry = checked(e.EventTime.Value + Math.Max(1, Config.CooldownHours) * Hour);
        _state.EntryId = _state.StopId = null;
        _state.Distance = _state.Stop = _state.Target = 0m;
        _state.Exit = null;
    }

    private sealed class Checkpoint
    {
        public long LastBar { get; set; }
        public long LastFunding { get; set; }
        public int FundingUpdates { get; set; }
        public Queue<decimal> Rates { get; init; } = new();
        public int Samples { get; set; }
        public decimal Close { get; set; }
        public decimal Ema { get; set; }
        public decimal Atr { get; set; }
        public ClientOrderId? EntryId { get; set; }
        public ClientOrderId? StopId { get; set; }
        public decimal Distance { get; set; }
        public decimal Stop { get; set; }
        public decimal Target { get; set; }
        public string? Exit { get; set; }
        public long NextEntry { get; set; }
        public long Day { get; set; } = -1;
        public decimal DayStart { get; set; }
        public decimal? LastEquity { get; set; }
        public decimal Peak { get; set; }
        public bool DayLocked { get; set; }
        public bool Halted { get; set; }
        public int Closed { get; set; }
        public decimal NetPricePnl { get; set; }
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        [StateKey] = JsonSerializer.SerializeToUtf8Bytes(_state, BytexJson.Options),
        ["settings"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? bytes) || !state.TryGetValue("settings", out byte[]? settings) ||
            !settings.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidDataException("Incompatible funding strategy checkpoint or configuration.");
        }

        Checkpoint restored = JsonSerializer.Deserialize<Checkpoint>(bytes, BytexJson.Strict) ?? throw new JsonException();
        if (restored.Rates is null || restored.Rates.Count > Config.Settlements || restored.Samples < 0 ||
            restored.Atr < 0m || restored.LastFunding % Interval != 0 || restored.LastBar % Hour != 0 ||
            restored.FundingUpdates < restored.Rates.Count || restored.EntryId.HasValue != restored.StopId.HasValue ||
            (restored.EntryId.HasValue && (restored.Stop <= 0m || restored.Distance <= 0m)))
        {
            throw new InvalidDataException("Invalid funding or volatility history.");
        }

        _state = restored;
    }

    protected override void OnReset()
    {
        base.OnReset();
        _state = new Checkpoint();
    }
}
