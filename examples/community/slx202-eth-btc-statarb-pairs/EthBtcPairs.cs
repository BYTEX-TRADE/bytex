// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.EthBtcPairs;

public sealed class EthBtcPairs : Strategy<EthBtcPairsConfig>
{
    private const string Key = "eth-btc-pairs-v1";
    private const long Interval = 4 * UnixNanos.NanosPerHour;
    private static readonly CandleSeries _eth = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries _btc = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider");
    private Snapshot _state = new();

    public EthBtcPairs(EthBtcPairsConfig config)
        : base(config)
    {
        config.Validate();
    }

    private MarginAccount Account => Cache.AccountForVenue(_eth.MarketKey.Venue) as MarginAccount
        ?? throw new InvalidOperationException("A Binance margin account is required.");

    protected override void OnStart()
    {
        if (Account.BaseCurrency?.Code != "USDT" ||
            Cache.Instrument(_eth.MarketKey) is not CryptoPerpetual { IsInverse: false, SettlementCurrency.Code: "USDT" } ||
            Cache.Instrument(_btc.MarketKey) is not CryptoPerpetual { IsInverse: false, SettlementCurrency.Code: "USDT" })
        {
            throw new InvalidOperationException("Use linear ETH and BTC perpetuals on a dedicated USDT account.");
        }

        SubscribeBars(_eth);
        SubscribeBars(_btc);
    }

    protected override void OnStop()
    {
        UnsubscribeBars(_btc);
        UnsubscribeBars(_eth);
    }

    protected override void OnBar(Bar bar)
    {
        bool eth = bar.CandleSeries == _eth;
        long time = bar.EventTime.Value;
        if ((!eth && bar.CandleSeries != _btc) || bar.IsRevision || bar.Close.Value <= 0m || time <= _state.Last)
        {
            return;
        }

        // Each input is ordered. Never attach an orphan close to a newer observation.
        if (_state.Pending is not { } first || first.Time < time)
        {
            _state.Pending = new Half(time, eth, bar.Close);
            return;
        }

        if (first.Time != time || first.Eth == eth)
        {
            return;
        }

        _state.Pending = null;
        if (_state.Last != 0 && time - _state.Last != Interval)
        {
            _state.Levels.Clear();
            _state.Exit = "GAP";
        }

        _state.Last = time;
        Decide(eth ? bar.Close : first.Close, eth ? first.Close : bar.Close);
    }

    private Position? Open(CandleSeries series) =>
        Cache.PositionsOpen(marketKey: series.MarketKey, strategyId: StrategyId).SingleOrDefault();

    private bool PendingOrders() =>
        Cache.OrdersOpenCount(strategyId: StrategyId) != 0 || Cache.OrdersInflight(strategyId: StrategyId).Count != 0;

    private void Decide(Price eth, Price btc)
    {
        List<decimal> levels = _state.Levels;
        if (levels.Count == Config.Lookback)
        {
            levels.RemoveAt(0);
        }

        levels.Add(Spread.LogRatio(eth.Value, btc.Value));
        bool ready = levels.Count == Config.Lookback;
        Spread score = ready ? Spread.Measure(levels, Config) : default;
        decimal magnitude = Math.Abs(score.Z);
        if (ready && magnitude <= Config.ExitZ)
        {
            _state.WaitForMean = false;
        }

        Position? a = Open(_eth), b = Open(_btc);
        decimal balance = Account.BalanceTotal()?.Amount ?? throw new InvalidOperationException("Missing USDT balance.");
        decimal equity = balance + (a?.UnrealizedPnl(eth).Amount ?? 0m) + (b?.UnrealizedPnl(btc).Amount ?? 0m);
        _state.Peak = Math.Max(_state.Peak, equity);
        _state.Halted |= equity <= _state.Peak * (1m - Config.MaxDrawdown);
        bool end = Config.FlattenAt is { } limit && _state.Last >= limit.Value;
        if (PendingOrders())
        {
            return;
        }

        if (a is not null || b is not null)
        {
            string? reason = _state.Exit;
            if (_state.Halted || end)
            {
                reason = _state.Halted ? "DRAWDOWN" : "END";
            }
            else if (_state.Target is not { } target || a?.SignedQuantity != target.Eth || b?.SignedQuantity != target.Btc)
            {
                reason = "UNPAIRED";
            }
            else if (reason is null)
            {
                // Include jumps across the entire exit band between two observations.
                bool reverted = target.Eth > 0m ? score.Z >= -Config.ExitZ : score.Z <= Config.ExitZ;
                reason = magnitude >= Config.StopZ ? "STOP" : reverted ? "MEAN" :
                    (_state.Last - target.Time) / Interval >= Config.MaxHoldBars ? "TIME" : null;
            }

            if (reason is not null)
            {
                Flatten(a, b, reason);
            }

            return;
        }

        _state.Target = null;
        _state.Exit = null;
        if (end || _state.Halted || _state.WaitForMean || !score.Stable ||
            magnitude < Config.EntryZ || magnitude >= Config.StopZ)
        {
            return;
        }

        Enter(eth.Value, btc.Value, score.Z < 0m);
    }

    private void Enter(decimal eth, decimal btc, bool longEth)
    {
        Instrument a = Cache.Instrument(_eth.MarketKey)!;
        Instrument b = Cache.Instrument(_btc.MarketKey)!;
        decimal budget = (Account.BalanceFree()?.Amount ?? 0m) * Config.LegFraction;
        // Size the coarser BTC lot first. Match its actual notional with the finer ETH lot.
        decimal unitA = eth * a.Multiplier.Value, unitB = btc * b.Multiplier.Value;
        Quantity qb = b.MakeQuantity(budget / unitB);
        decimal notional = qb.Value * unitB;
        Quantity qa = a.MakeQuantity(notional / unitA);
        if (!Tradable(a, qa, unitA) || !Tradable(b, qb, unitB) || notional - qa.Value * unitA > 0.001m * notional)
        {
            return;
        }

        // The simulator routes a list through its first matching engine. Send two FOKs on the
        // same clock tick and reconcile the actual holdings before accepting the pair.
        _state.Target = new Target(_state.Last, longEth ? qa.Value : -qa.Value, longEth ? -qb.Value : qb.Value);
        MarketOrder first = OrderFactory.Market(a.Id, longEth ? OrderSide.Buy : OrderSide.Sell, qa, TimeInForce.Fok);
        SubmitOrder(first);
        if (!first.IsClosed || first.Status == OrderStatus.Filled)
        {
            SubmitOrder(OrderFactory.Market(b.Id, longEth ? OrderSide.Sell : OrderSide.Buy, qb, TimeInForce.Fok));
        }

        if (!PendingOrders())
        {
            Position? actualA = Open(_eth), actualB = Open(_btc);
            if (actualA?.SignedQuantity != _state.Target.Eth || actualB?.SignedQuantity != _state.Target.Btc)
            {
                Flatten(actualA, actualB, "UNPAIRED");
            }
        }
    }

    private static bool Tradable(Instrument instrument, Quantity size, decimal unit) =>
        !size.IsZero && size.Value >= (instrument.MinQuantity?.Value ?? 0m) &&
        size.Value <= (instrument.MaxQuantity?.Value ?? decimal.MaxValue) &&
        size.Value * unit >= (instrument.MinNotional?.Amount ?? 0m) &&
        size.Value * unit <= (instrument.MaxNotional?.Amount ?? decimal.MaxValue);

    private void Flatten(Position? eth, Position? btc, string reason)
    {
        // Latch the exit before the first synchronous fill. Retry any residue next paired close.
        _state.Exit = reason;
        _state.WaitForMean = reason != "MEAN";
        if (eth is not null)
        {
            ClosePosition(eth, tags: [reason], timeInForce: TimeInForce.Ioc);
        }

        if (btc is not null)
        {
            ClosePosition(btc, tags: [reason], timeInForce: TimeInForce.Ioc);
        }
    }

    private readonly record struct Half(long Time, bool Eth, Price Close);
    private sealed record Target(long Time, decimal Eth, decimal Btc);

    private sealed class Snapshot
    {
        [JsonRequired] public List<decimal> Levels { get; init; } = [];
        [JsonRequired] public long Last { get; set; }
        public Half? Pending { get; set; }
        public Target? Target { get; set; }
        public string? Exit { get; set; }
        [JsonRequired] public bool WaitForMean { get; set; }
        [JsonRequired] public bool Halted { get; set; }
        [JsonRequired] public decimal Peak { get; set; }
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["config"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
        [Key] = JsonSerializer.SerializeToUtf8Bytes(_state, BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(Key, out byte[]? bytes) || !state.TryGetValue("config", out byte[]? config) ||
            !config.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidOperationException("Incompatible pairs checkpoint or settings.");
        }

        Snapshot saved = JsonSerializer.Deserialize<Snapshot>(bytes, BytexJson.Strict) ?? throw new JsonException();
        if (saved.Levels is null || saved.Levels.Count > Config.Lookback || saved.Peak < 0m || saved.Last < 0 ||
            (saved.Last == 0) != (saved.Levels.Count == 0) ||
            (saved.Pending is { } half && (half.Time <= saved.Last || half.Close.Value <= 0m)) ||
            (saved.Target is { } target && (target.Time <= 0 || target.Time > saved.Last ||
                Math.Sign(target.Eth) * Math.Sign(target.Btc) != -1)))
        {
            throw new JsonException("Invalid pairs checkpoint.");
        }

        _state = saved;
    }

    protected override void OnReset()
    {
        base.OnReset();
        _state = new();
    }
}
