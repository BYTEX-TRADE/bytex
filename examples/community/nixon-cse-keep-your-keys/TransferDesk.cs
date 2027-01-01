using System.Collections.Concurrent;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace KeepYourKeys;

/// <summary>When an exchange honours a withdrawal. The strategy never reads this; it only sees whether money arrived.</summary>
public sealed record PayoutRule(UnixNanos? StopsPayingFrom, UnixNanos? PaysAgainFrom, decimal? KeepsOver)
{
    public static readonly PayoutRule AlwaysPays = new(null, null, null);

    /// <summary>When a withdrawal lands, or null when it never does.</summary>
    public UnixNanos? LandsAt(UnixNanos requestedAt, UnixNanos dueAt, decimal dollarValue)
    {
        if (KeepsOver is { } limit && dollarValue > limit)
        {
            return null;
        }

        if (StopsPayingFrom is not { } stop || requestedAt.Value < stop.Value)
        {
            return dueAt;
        }

        if (PaysAgainFrom is not { } again)
        {
            return null;
        }

        return requestedAt.Value >= again.Value ? dueAt : new UnixNanos(Math.Max(dueAt.Value, again.Value));
    }
}

/// <summary>
/// The books shared by the wallet and the exchanges of one run. Money stays on the sender's books until it lands, and
/// both sides move at the same instant, so the run's total never dips while a transfer is on its way.
/// </summary>
public sealed class TransferDesk
{
    private static readonly ConcurrentDictionary<string, TransferDesk> _desks = new(StringComparer.Ordinal);
    private readonly Dictionary<Venue, PayoutRule> _rules = new();
    private readonly Dictionary<long, Transfer> _open = new();
    private long _lastId;

    private TransferDesk(decimal transferFee) => TransferFee = transferFee;

    public decimal TransferFee { get; }

    /// <summary>The wallet opens the desk, so it has to be the first venue in the run. Opening clears any earlier run.</summary>
    public static TransferDesk Open(string name, decimal transferFee) => _desks[name] = new TransferDesk(transferFee);

    public static TransferDesk Find(string name) => _desks.TryGetValue(name, out TransferDesk? desk)
        ? desk
        : throw new InvalidOperationException($"No transfer desk called '{name}'. The wallet must be the first venue in the run.");

    /// <summary>Asks for money to be moved and returns a number to ask about later. A refusal is not announced.</summary>
    public long Send(Venue from, Venue to, Money amount, decimal dollarValue, UnixNanos now, UnixNanos dueAt)
    {
        PayoutRule rule = _rules.GetValueOrDefault(from, PayoutRule.AlwaysPays);
        long id = ++_lastId;
        _open.Add(id, new Transfer(from, to, amount, rule.LandsAt(now, dueAt, dollarValue)));
        return id;
    }

    public bool HasLanded(long id) => !_open.ContainsKey(id);

    /// <summary>Takes overdue money off the sender's books, so the run's total stops counting it. It can still land later.</summary>
    public void WriteOff(long id) => _open[id].IsWrittenOff = true;

    internal void SetRule(Venue venue, PayoutRule rule) => _rules[venue] = rule;

    internal void Settle(UnixNanos now, bool isWallet, string module, ISimulatedVenueState venue)
    {
        foreach ((long id, Transfer transfer) in _open.ToArray())
        {
            bool lands = transfer.LandsAt is { } landing && landing.Value <= now.Value;
            if (transfer.From == venue.Venue && !transfer.Left && (lands || transfer.IsWrittenOff))
            {
                string what = lands ? "out" : "written off";
                venue.Charge(module, -transfer.Amount, $"transfer {id} {transfer.From} to {transfer.To}: {what}", now);
                transfer.Left = true;
            }
            else if (transfer.To == venue.Venue && !transfer.Arrived && lands)
            {
                venue.Charge(module, transfer.Amount, $"transfer {id} {transfer.From} to {transfer.To}: in", now);
                transfer.Arrived = true;
            }
            else
            {
                continue;
            }

            if (isWallet && TransferFee > 0m)
            {
                venue.Charge(module, new Money(-TransferFee, Currencies.USDT), $"transfer {id}: fee", now);
            }

            if (transfer.Left && transfer.Arrived)
            {
                _open.Remove(id);
            }
        }
    }

    private sealed class Transfer(Venue from, Venue to, Money amount, UnixNanos? landsAt)
    {
        public Venue From { get; } = from;

        public Venue To { get; } = to;

        public Money Amount { get; } = amount;

        public UnixNanos? LandsAt { get; } = landsAt;

        public bool Left { get; set; }

        public bool Arrived { get; set; }

        public bool IsWrittenOff { get; set; }
    }
}

/// <summary>Puts the desk's transfers on one venue's real balance, which is what Bytex checks an order against.</summary>
internal sealed class TransferModule(string name, TransferDesk desk, bool isWallet, PayoutRule rule) : ISimulationModule
{
    private bool _known;

    public string Name { get; } = name;

    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        if (!_known)
        {
            desk.SetRule(venue.Venue, rule);
            _known = true;
        }

        desk.Settle(now, isWallet, Name, venue);
    }
}
