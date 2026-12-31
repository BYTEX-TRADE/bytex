using Bytex.Backtest;
using Bytex.Core.Model.Primitives;

namespace ExitPilot;

/// <summary>Moves money between the accounts. Every account has one; each books only its own side of a transfer.</summary>
public sealed class TransferDesk(string desk) : ISimulationModule
{
    public const string ModuleName = "exitPilotTransferDesk";

    private const string Out = "out";
    private const string Way = "way";
    private const string Off = "off";
    private const string In = "in";

    public string Name => ModuleName;

    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        Desk shared = Desk.Join(desk);
        string account = venue.Venue.Value;
        foreach (Transfer transfer in shared.Unsettled)
        {
            bool delivered = now >= transfer.Due && !transfer.Lost && !Missing(shared, transfer, now);
            if (account == transfer.From && transfer.Booked.Add(Out))
            {
                Book(venue, -transfer.Amount, $"{transfer.Purpose}: to {transfer.To}", now);
                Book(venue, -shared.TransferFee, $"{transfer.Purpose}: fee for {transfer.From} to {transfer.To}", now);
            }
            else if (account == Markets.OnTheWay)
            {
                if (transfer.Booked.Add(Way))
                {
                    Book(venue, transfer.Amount, $"{transfer.Purpose}: {transfer.From} to {transfer.To}", now);
                }

                if ((delivered || transfer.Lost) && transfer.Booked.Add(Off))
                {
                    Book(venue, -transfer.Amount, transfer.Lost ? $"{transfer.Purpose}: lost between {transfer.From} and {transfer.To}" : $"{transfer.Purpose}: handed over to {transfer.To}", now);
                }
            }
            else if (account == transfer.To && delivered && transfer.Booked.Add(In))
            {
                Book(venue, transfer.Amount, $"{transfer.Purpose}: from {transfer.From}", now);
                transfer.Arrived = true;
            }
        }

        shared.Tidy();
        if (shared.TakeWriteOff(account, out decimal equity))
        {
            // The exchange closes what is still open there by itself, because nothing is left to back it.
            Book(venue, -equity, $"failed exchange: everything on {account} is written off", now);
        }
    }

    private static bool Missing(Desk shared, Transfer transfer, UnixNanos now) => shared.Failed(transfer.From, Failure.WithdrawalMissing, now);

    private void Book(ISimulatedVenueState venue, decimal amount, string reason, UnixNanos now) =>
        venue.Charge(Name, new Money(amount, Currencies.USDT), reason, now);
}
