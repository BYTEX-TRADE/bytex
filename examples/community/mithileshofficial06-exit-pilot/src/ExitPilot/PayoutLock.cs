using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model.Primitives;

namespace ExitPilot;

/// <summary>
/// The exit queue. Takes the ETH of an exiting validator out of the wallet and gives it back when Ethereum really paid it.
/// It reads all payments from a file, because a backtest configuration can't carry events of its own, and releases each one at its time.
/// </summary>
public sealed class PayoutLock : ISimulationModule
{
    public const string ModuleName = "exitPilotPayoutLock";

    /// <summary>A payout is at least this large. Smaller payments are rewards.</summary>
    public const decimal SmallestPayout = 16m;

    private readonly string _desk;
    private readonly IReadOnlyList<Payment> _payments;
    private readonly Dictionary<int, decimal> _locked = [];
    private int _next;

    public PayoutLock(string desk, IEnumerable<Payment> payments)
    {
        ArgumentNullException.ThrowIfNull(payments);
        _desk = desk;
        _payments = [.. payments.OrderBy(p => p.Time).ThenBy(p => p.Validator)];
    }

    public string Name => ModuleName;

    /// <summary>A payment is the payout when the ETH is unlocked and most of it arrives.</summary>
    public static bool IsPayout(Payment payment, long unlock)
    {
        ArgumentNullException.ThrowIfNull(payment);
        return payment.Time >= unlock && payment.Eth >= SmallestPayout;
    }

    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        Desk desk = Desk.Join(_desk);
        foreach ((int validator, decimal eth, decimal fee) in desk.TakeHandedOver())
        {
            string number = validator.ToString(CultureInfo.InvariantCulture);
            _locked.Add(validator, eth);
            venue.Charge(Name, new Money(-eth, Currencies.ETH), $"validator {number}: ETH goes into the queue", now);
            venue.Charge(Name, new Money(fee, Currencies.USDT), $"validator {number}: fee of the book entry given back", now);
        }

        for (; _next < _payments.Count && UnixNanos.FromSeconds(_payments[_next].Time) <= now; _next++)
        {
            Payment payment = _payments[_next];
            if (desk.UnlockOf(payment.Validator) is not { } unlock)
            {
                // Not waiting: an exit without a promise, or a payout that is listed twice.
                continue;
            }

            bool payout = IsPayout(payment, unlock);
            if (payout && _locked.Remove(payment.Validator, out decimal eth))
            {
                // Rewards that come with the payout go to the owner and are not part of the promise.
                string text = string.Create(CultureInfo.InvariantCulture, $"validator {payment.Validator}: payout in block {payment.Block}");
                venue.Charge(Name, new Money(Math.Min(eth, payment.Eth), Currencies.ETH), text, now);
            }

            desk.Report(payment, payout);
        }
    }
}
