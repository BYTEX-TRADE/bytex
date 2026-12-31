using System.Collections.Concurrent;
using Bytex.Core.Model.Primitives;

namespace ExitPilot;

/// <summary>How an exchange fails in a test.</summary>
public enum Failure
{
    /// <summary>It gives no answer any more.</summary>
    NoAnswer,

    /// <summary>It says that withdrawals are paused.</summary>
    WithdrawalsPaused,

    /// <summary>It goes on trading, but withdrawals never arrive.</summary>
    WithdrawalMissing,
}

/// <summary>Money on its way from one account to another.</summary>
public sealed class Transfer(string from, string to, decimal amount, UnixNanos sent, UnixNanos due, string purpose)
{
    public string From { get; } = from;

    public string To { get; } = to;

    public decimal Amount { get; } = amount;

    public UnixNanos Sent { get; } = sent;

    public UnixNanos Due { get; } = due;

    public string Purpose { get; } = purpose;

    public bool Arrived { get; internal set; }

    public bool Lost { get; internal set; }

    /// <summary>True until the money has arrived or is written off.</summary>
    public bool Open => !Arrived && !Lost;

    internal HashSet<string> Booked { get; } = [];

    // A lost transfer never reaches the account it was sent to.
    internal bool Settled => Booked.Count == (Lost ? 3 : 4);
}

/// <summary>
/// What the strategy and the two plugins share in one run. The strategy asks for transfers and hands over ETH that waits.
/// The plugins move the money and report payouts. The strategy can't change an account by itself.
/// </summary>
public sealed class Desk
{
    private static readonly ConcurrentDictionary<string, Desk> Runs = new(StringComparer.Ordinal);

    private readonly List<Transfer> _transfers = [];
    private readonly List<Transfer> _unsettled = [];
    private readonly Dictionary<int, long> _waiting = [];
    private readonly List<(int Validator, decimal Eth, decimal Fee)> _handedOver = [];
    private readonly Queue<Payment> _payments = new();
    private readonly Dictionary<string, (Failure Kind, UnixNanos At)> _failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, decimal> _writeOffs = new(StringComparer.Ordinal);
    private bool _started;

    /// <summary>How long a transfer takes.</summary>
    public TimeSpan TransferTime { get; internal set; } = TimeSpan.FromHours(2);

    /// <summary>What a transfer costs, in USDT. The sending account pays it.</summary>
    public decimal TransferFee { get; internal set; } = 1m;

    /// <summary>All transfers of the run, in the order in which they were asked for.</summary>
    public IReadOnlyList<Transfer> Transfers => _transfers;

    /// <summary>Transfers that are not yet booked in every account.</summary>
    internal IReadOnlyList<Transfer> Unsettled => _unsettled;

    /// <summary>A new desk for a run. The wallet's transfer desk opens it, before anything else runs.</summary>
    public static Desk Open(string name) => Runs[name] = new Desk();

    /// <summary>The desk that belongs to this run.</summary>
    public static Desk Join(string name) => Runs.TryGetValue(name, out Desk? desk)
        ? desk
        : throw new InvalidOperationException($"There is no desk '{name}'. The first account of the backtest needs the behaviour '{TransferDesk.ModuleName}' with this name.");

    /// <summary>Called once by the strategy. A desk belongs to one run only.</summary>
    public void Start()
    {
        if (_started)
        {
            throw new InvalidOperationException("This desk was already used by another run. Give every run its own desk name.");
        }

        _started = true;
    }

    /// <summary>Asks for a transfer. The money leaves the account at the next step of the simulation.</summary>
    public Transfer Send(string from, string to, decimal amount, UnixNanos now, string purpose)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        Transfer transfer = new(from, to, amount, now, now + TransferTime, purpose);
        _transfers.Add(transfer);
        _unsettled.Add(transfer);
        return transfer;
    }

    /// <summary>Transfers to or from this account that have not arrived.</summary>
    public IEnumerable<Transfer> OpenTransfers(string account) => _unsettled.Where(t => t.Open && (t.From == account || t.To == account));

    /// <summary>Hands ETH over to the exit queue. From the next step on it can't be sold before the payout.</summary>
    /// <param name="validator">Number of the validator that holds the ETH.</param>
    /// <param name="unlock">Moment at which the ETH unlocks.</param>
    /// <param name="eth">Amount.</param>
    /// <param name="entryFee">Fee of the book entry. It was never paid in reality, so the account gets it back.</param>
    public void HandOver(int validator, long unlock, decimal eth, decimal entryFee)
    {
        _waiting.Add(validator, unlock);
        _handedOver.Add((validator, eth, entryFee));
    }

    /// <summary>The next payment to a waiting validator, or null.</summary>
    public Payment? NextPayment() => _payments.TryDequeue(out Payment? payment) ? payment : null;

    /// <summary>False when the exchange gives no answer any more.</summary>
    public bool Answers(string exchange, UnixNanos now) => !Failed(exchange, Failure.NoAnswer, now);

    /// <summary>True when the exchange says that withdrawals are paused.</summary>
    public bool WithdrawalsPaused(string exchange, UnixNanos now) => Failed(exchange, Failure.WithdrawalsPaused, now);

    /// <summary>Everything on this exchange, and everything on its way to or from it, is given up as lost.</summary>
    /// <returns>The money that was on its way.</returns>
    public decimal WriteOff(string exchange, decimal equity)
    {
        _writeOffs.Add(exchange, equity);
        decimal onTheWay = 0m;
        foreach (Transfer transfer in OpenTransfers(exchange).ToList())
        {
            transfer.Lost = true;
            onTheWay += transfer.Amount;
        }

        return onTheWay;
    }

    internal bool Failed(string exchange, Failure kind, UnixNanos now) =>
        _failures.TryGetValue(exchange, out (Failure Kind, UnixNanos At) plan) && plan.Kind == kind && now >= plan.At;

    internal void PlanFailure(string exchange, Failure kind, UnixNanos at) => _failures.Add(exchange, (kind, at));

    internal void Tidy() => _unsettled.RemoveAll(t => t.Settled);

    internal bool TakeWriteOff(string exchange, out decimal equity) => _writeOffs.Remove(exchange, out equity);

    internal IReadOnlyList<(int Validator, decimal Eth, decimal Fee)> TakeHandedOver()
    {
        List<(int, decimal, decimal)> taken = [.. _handedOver];
        _handedOver.Clear();
        return taken;
    }

    /// <summary>The unlock time of a waiting validator, or null when it isn't waiting (any more).</summary>
    internal long? UnlockOf(int validator) => _waiting.TryGetValue(validator, out long unlock) ? unlock : null;

    internal void Report(Payment payment, bool payout)
    {
        if (payout)
        {
            _waiting.Remove(payment.Validator);
        }

        _payments.Enqueue(payment);
    }
}
