using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Floorkeeper.Strategies.Floor;
using Floorkeeper.Strategies.Venue;
using Microsoft.Extensions.Logging;

namespace Floorkeeper.Strategies.Payroll;

/// <summary>
/// Puts a treasury into a coin once and keeps the wages it owes out of the coin's reach. Once a day it holds just enough cash to
/// pay every wage that is left after the worst fall it is set for: it sells coin when the price falls, and buys it back after a rise.
/// </summary>
public sealed class PayrollGuard : FloorStrategy<PayrollGuardConfig>
{
    private readonly CheckClock _checks;
    private CurrencyPair _coin = null!;
    private UnixNanos? _firstBar;

    /// <summary>What the last check decided to sell and has not been sold yet.</summary>
    private decimal _toSell;

    /// <summary>True when the first check is over and what it sold has filled.</summary>
    private bool _isSet;

    public PayrollGuard(PayrollGuardConfig config)
        : base(config)
    {
        config.Validate();
        _checks = new CheckClock(config.CheckEveryHours);
    }

    protected override void OnStart()
    {
        _coin = Cache.Instrument(Config.Bars.MarketKey) as CurrencyPair
            ?? throw new InvalidOperationException("PayrollGuard: 'bars' must name a spot market that this run has loaded.");
        SubscribeBars(Config.Bars);
    }

    protected override IDictionary<string, byte[]> OnSave() => ToState(new Memory(_firstBar, _toSell > 0m ? null : _checks.LastCheck, _isSet));

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (FromState<Memory>(state) is { } memory)
        {
            _firstBar = memory.FirstBar;
            _checks.LastCheck = memory.LastCheck;
            _isSet = memory.IsSet;
        }
    }

    protected override void OnBar(Bar bar)
    {
        // After a restart that lost the saved state the months count from here, so the strategy keeps cash for more wages than are left.
        bool isFirst = _firstBar is null;
        UnixNanos firstBar = _firstBar ??= bar.EventTime;
        if (isFirst && Config.OpeningShare > 0m && Balance(_coin.BaseCurrency!) == 0m)
        {
            Send(_coin, OrderSide.Buy, FloorRule.RoundDown(Balance(_coin.QuoteCurrency) * Config.OpeningShare / bar.Close.Value, _coin.SizeIncrement.Value));
        }
        else if ((_checks.IsDue(bar.EventTime) || _toSell > 0m) && !IsAnOrderWorking())
        {
            // A sale that a venue refused or cancelled is still open here, and a new check decides on it.
            _isSet |= _toSell <= 0m && _checks.LastCheck is not null;
            _checks.LastCheck = bar.EventTime;
            Check(bar, firstBar);
        }
    }

    /// <summary>
    /// The Engine books a sale of coin that was there before the start as a short position, and cuts the next sale to the size of that
    /// position. So when a sale has filled, what was cut off goes out after it.
    /// </summary>
    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Sell)
        {
            _toSell -= e.LastQty.Value;
            if (!IsAnOrderWorking())
            {
                Send(_coin, OrderSide.Sell, _toSell);
            }
        }
    }

    private void Check(Bar bar, UnixNanos firstBar)
    {
        // The venue takes a wage before the bar of the same hour arrives, so a wage due now is already paid.
        int paid = Enumerable.Range(1, Config.Months).Count(month => MonthCalendar.Due(firstBar, month) <= bar.EventTime);
        if (paid == Config.Months)
        {
            return;
        }

        PayrollView view = new(
            Coin: Balance(_coin.BaseCurrency!),
            Close: bar.Close.Value,
            Cash: Balance(_coin.QuoteCurrency),
            WagesLeft: (Config.Months - paid) * Config.Wage,
            DueWithin48Hours: MonthCalendar.Due(firstBar, paid + 1) <= bar.EventTime.Add(TimeSpan.FromHours(48)) ? Config.Wage : 0m);

        PayrollGuardConfig rules = Config.Rebalance || !_isSet ? Config : Config with { Guard = false };
        PayrollOrder decided = PayrollPlan.Decide(view, rules, _coin.SizeIncrement.Value);
        decimal size = Math.Abs(decided.Order);
        if (size < _coin.MinQuantity?.Value || size * bar.Close.Value < _coin.MinNotional?.Amount)
        {
            // A venue refuses an order this small. The next wage is raised with more than that on top.
            decided = decided with { Order = 0m };
        }

        Report(bar.EventTime, view, decided);
        _toSell = Math.Max(-decided.Order, 0m);
        Send(_coin, OrderSide.Sell, _toSell);
        Send(_coin, OrderSide.Buy, decided.Order);
    }

    /// <summary>The coin and the dollars are two balances of a cash account, whoever put them there.</summary>
    private decimal Balance(Currency currency) =>
        (Portfolio.Account(_coin.Venue) as CashAccount ?? throw new InvalidOperationException("PayrollGuard: the venue must have a cash account."))
        .BalanceTotal(currency)?.Amount ?? 0m;

    private void Report(UnixNanos now, in PayrollView view, in PayrollOrder decided) => Log.Log(
        decided.Order != 0m ? LogLevel.Information : LogLevel.Debug,
        "check {Time} coin {Coin} cash {Cash:F2} wages left {WagesLeft} cushion {Cushion} cash needed {Needed:F2}: sell {Sell} coin, buy {Buy} coin",
        now.ToDateTimeOffset().ToString("yyyy-MM-ddTHH:mmZ", CultureInfo.InvariantCulture),
        view.Coin,
        view.Cash,
        view.WagesLeft,
        decided.Cushion?.ToString("F4", CultureInfo.InvariantCulture) ?? "-",
        decided.Needed,
        Math.Max(-decided.Order, 0m),
        Math.Max(decided.Order, 0m));

    /// <summary>What a restarted strategy has to know: when the first month began, when it last looked, and whether the first check is over.</summary>
    private sealed record Memory(UnixNanos? FirstBar, UnixNanos? LastCheck, bool IsSet);
}
