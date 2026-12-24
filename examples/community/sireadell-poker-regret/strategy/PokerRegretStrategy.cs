using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.PokerRegret;

/// <summary>
/// Holds cash, BTC and ETH in proportion to how much it regrets not having held each of them: the learning rule of the
/// programs that solved a form of two-player poker, played once a day against the market.
/// </summary>
/// <remarks>
/// One decision per UTC day, from closed hourly candles, and orders for the next open. Each coin has one resting stop
/// under its last daily close. The stop holds the coins it would sell, so before a sale it is made smaller, or taken off
/// when everything goes.
/// </remarks>
public sealed class PokerRegretStrategy : Strategy<PokerRegretConfig>
{
    /// <summary>The part of the free cash a purchase may count on. The rest is for the fee and a higher open.</summary>
    private const decimal UsableCash = 0.99m;

    private const string PlanKey = "plan";
    private const string ClockKey = "clock";
    private const string HoldingKey = "holding";

    private static readonly string[] Names = ["BTC", "ETH"];

    private readonly HoldingPlan _plan;
    private readonly DayClock _clock = new();
    private readonly Instrument?[] _instrument = new Instrument?[DayClock.Coins];
    private readonly Order?[] _rebalance = new Order?[DayClock.Coins];
    private readonly Order?[] _stop = new Order?[DayClock.Coins];
    private readonly decimal[] _held = new decimal[DayClock.Coins];
    private readonly decimal[] _stopLevel = new decimal[DayClock.Coins];

    public PokerRegretStrategy(PokerRegretConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.MaxInvested is > 0m and <= 0.95m, nameof(config.MaxInvested), "above 0 and at most 0.95");
        Require(config.RebalanceBand is >= 0m and < 1m, nameof(config.RebalanceBand), "a share of equity from 0 to below 1");
        Require(config.StopFraction is > 0m and < 1m, nameof(config.StopFraction), "between 0 and 1");
        Require(config.CoolOffDays >= 0, nameof(config.CoolOffDays), "0 or more");
        Require(config.BrakeDrawdown is > 0m and < 1m, nameof(config.BrakeDrawdown), "between 0 and 1");
        Require(config.BrakeDays > 0, nameof(config.BrakeDays), "above 0");
        Require(config.MixBtc >= 0m && config.MixEth >= 0m && config.MixBtc + config.MixEth <= config.MaxInvested, nameof(config.MixBtc), "0 or more, and with MixEth at most MaxInvested");

        // The two weights come from the submitted run. Left at zero, this control would sit in cash and look like a result.
        Require(config.Rule != HoldingRule.ConstantMix || config.MixBtc + config.MixEth > 0m, nameof(config.MixBtc), "set, together with MixEth, for the constantMix control");
        _plan = new HoldingPlan(config);
    }

    /// <summary>The shares of cash, BTC and ETH in the regret book. For tests and logs.</summary>
    public IReadOnlyList<decimal> Shares => _plan.Shares;

    protected override void OnStart()
    {
        _instrument[0] = Cache.Instrument(Config.BtcMarket);
        _instrument[1] = Cache.Instrument(Config.EthMarket);
        if (_instrument[0] is null || _instrument[1] is null)
        {
            Log.LogError("Both {Btc} and {Eth} are needed. No candles will be subscribed.", Config.BtcMarket, Config.EthMarket);
            return;
        }

        SubscribeBars(Config.BtcCandles);
        SubscribeBars(Config.EthCandles);
    }

    protected override void OnBar(Bar bar)
    {
        int coin = bar.CandleSeries == Config.BtcCandles ? 0 : bar.CandleSeries == Config.EthCandles ? 1 : -1;
        if (coin < 0 || _instrument[0] is null || _instrument[1] is null)
        {
            return;
        }

        foreach (DayEnd end in _clock.Add(coin, bar.EventTime.Value, bar.Close.Value))
        {
            Decide(end);
        }

        // A sale the venue filled only in part leaves coins that the smaller stop does not cover.
        KeepStop(coin);
    }

    private void Decide(DayEnd end)
    {
        if (!end.Complete)
        {
            Log.LogWarning("Day {Day}: a midnight candle is missing. Using the last close known.", end.Day);
        }

        LedgerRow? row = _plan.Learn(end);
        if (row is not null && Config.Rule is HoldingRule.Regret or HoldingRule.NoClip)
        {
            Log.LogInformation(LedgerRow.Marker + "{Row}", row!.Format());
        }

        Currency quote = _instrument[0]!.QuoteCurrency;
        if (Portfolio.Account(Config.BtcMarket.Venue) is not { } account)
        {
            return;
        }

        decimal[] price = [end.Btc, end.Eth];
        decimal[] value = [_held[0] * end.Btc, _held[1] * end.Eth];
        decimal equity = (account.BalanceTotal(quote)?.Amount ?? 0m) + value[0] + value[1];
        if (equity <= 0m)
        {
            return;
        }

        bool wasBraked = _plan.Safety.Braked;
        decimal[] target = _plan.Targets(equity, value);
        if (_plan.Safety.Braked && !wasBraked)
        {
            Log.LogWarning("Brake: equity {Equity} against a best daily close of {Best}. Selling everything.", equity, _plan.Safety.Best);
        }

        decimal[] buy = new decimal[DayClock.Coins];
        for (int i = 0; i < DayClock.Coins; i++)
        {
            _stopLevel[i] = price[i] * (1m - Config.StopFraction);
            decimal gap = target[i] - value[i];
            bool leave = target[i] == 0m && _held[i] > 0m;
            if (_rebalance[i] is { IsClosed: false } || (!leave && (gap == 0m || Math.Abs(gap) < Config.RebalanceBand * equity)))
            {
                continue;
            }

            if (gap < 0m)
            {
                Sell(i, leave ? _held[i] : Math.Min(_held[i], -gap / price[i]));
            }
            else
            {
                buy[i] = gap;
            }
        }

        // Purchases count only on cash that is there now. A sale sent a moment ago has not been paid yet.
        decimal wanted = buy[0] + buy[1];
        decimal cash = UsableCash * (account.BalanceFree(quote)?.Amount ?? 0m);
        decimal scale = wanted > cash ? Math.Max(0m, cash) / wanted : 1m;
        for (int i = 0; i < DayClock.Coins; i++)
        {
            if (buy[i] > 0m)
            {
                Send(i, OrderSide.Buy, _instrument[i]!.MakeQuantity(scale * buy[i] / price[i]));
            }

            KeepStop(i);
        }
    }

    private void Sell(int coin, decimal amount)
    {
        Quantity quantity = _instrument[coin]!.MakeQuantity(amount);
        if (TooSmall(coin, quantity.Value))
        {
            return;
        }

        if (_stop[coin] is { IsClosed: false } stop)
        {
            decimal rest = _held[coin] - quantity.Value;
            if (TooSmall(coin, rest) || !stop.FilledQuantity.IsZero)
            {
                CancelOrder(stop);
                _stop[coin] = null;
            }
            else
            {
                ModifyOrder(stop, _instrument[coin]!.MakeQuantity(rest), triggerPrice: _instrument[coin]!.MakePrice(_stopLevel[coin]));
            }
        }

        Send(coin, OrderSide.Sell, quantity);
    }

    private void Send(int coin, OrderSide side, Quantity quantity)
    {
        if (TooSmall(coin, quantity.Value))
        {
            return;
        }

        _rebalance[coin] = OrderFactory.MarketToLimit(Market(coin), side, quantity, TimeInForce.AtTheOpen, reduceOnly: side == OrderSide.Sell, tags: ["rebalance"]);
        SubmitOrder(_rebalance[coin]!);
    }

    /// <summary>One sell stop per coin, for all that is held, at the level set by the last daily close.</summary>
    private void KeepStop(int coin)
    {
        if (_stopLevel[coin] <= 0m || _rebalance[coin] is { IsClosed: false, Side: OrderSide.Sell })
        {
            return;
        }

        if (TooSmall(coin, _held[coin]))
        {
            if (_stop[coin] is { IsClosed: false } idle)
            {
                CancelOrder(idle);
            }

            _stop[coin] = null;
            return;
        }

        Quantity quantity = _instrument[coin]!.MakeQuantity(_held[coin]);
        Price trigger = _instrument[coin]!.MakePrice(_stopLevel[coin]);
        if (_stop[coin] is not { IsClosed: false } stop)
        {
            _stop[coin] = OrderFactory.StopMarket(Market(coin), OrderSide.Sell, quantity, trigger, reduceOnly: true, tags: ["stop"]);
            SubmitOrder(_stop[coin]!);
            return;
        }

        // A stop that has begun to fill is already selling.
        if (stop.IsPending || stop.IsInflight || !stop.FilledQuantity.IsZero)
        {
            return;
        }

        if (stop.Quantity.Value != quantity.Value || stop.TriggerPrice?.Value != trigger.Value)
        {
            ModifyOrder(stop, quantity, triggerPrice: trigger);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        for (int i = 0; i < DayClock.Coins; i++)
        {
            if (Is(_stop[i], e))
            {
                _held[i] -= e.LastQty.Value;
                _plan.StopFilled(i);
                Log.LogWarning("{Coin} stop filled {Quantity} at {Price}.", Names[i], e.LastQty, e.LastPx);
            }
            else if (Is(_rebalance[i], e))
            {
                bool bought = _rebalance[i]!.Side == OrderSide.Buy;
                _held[i] += bought ? e.LastQty.Value : -e.LastQty.Value;

                // Covered from the fill on, so the rest of the candle of the purchase counts too.
                if (bought)
                {
                    KeepStop(i);
                }
            }
        }
    }

    protected override void OnStop()
    {
        // The stops stay: a strategy that is switched off should not leave a holding bare.
        foreach (Order? order in _rebalance)
        {
            if (order is { IsClosed: false })
            {
                CancelOrder(order);
            }
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        string holding = string.Join(';', Enumerable.Range(0, DayClock.Coins).Select(i => string.Join('|',
            Text.Of(_held[i]), Text.Of(_stopLevel[i]), _rebalance[i]?.ClientOrderId.Value ?? "", _stop[i]?.ClientOrderId.Value ?? "")));
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [PlanKey] = Encoding.UTF8.GetBytes(_plan.Save()),
            [ClockKey] = Encoding.UTF8.GetBytes(_clock.Save()),
            [HoldingKey] = Encoding.UTF8.GetBytes(holding),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(PlanKey, out byte[]? plan) || !state.TryGetValue(ClockKey, out byte[]? clock) || !state.TryGetValue(HoldingKey, out byte[]? holding))
        {
            return;
        }

        _plan.Load(Encoding.UTF8.GetString(plan));
        _clock.Load(Encoding.UTF8.GetString(clock));
        string[] coins = Encoding.UTF8.GetString(holding).Split(';');
        for (int i = 0; i < DayClock.Coins; i++)
        {
            string[] f = coins[i].Split('|');
            _held[i] = Text.Decimal(f[0]);
            _stopLevel[i] = Text.Decimal(f[1]);
            _rebalance[i] = Find(f[2]);
            _stop[i] = Find(f[3]);
        }
    }

    private Order? Find(string id) => id.Length == 0 ? null : Cache.Order(new ClientOrderId(id));

    private MarketKey Market(int coin) => coin == 0 ? Config.BtcMarket : Config.EthMarket;

    private bool TooSmall(int coin, decimal quantity) =>
        quantity <= 0m || (_instrument[coin]?.MinQuantity is { } min && quantity < min.Value);

    private static bool Is(Order? order, OrderFilled e) => order is not null && order.ClientOrderId == e.ClientOrderId;

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }
}
