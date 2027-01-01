using Bytex.Core.Model.Primitives;

namespace SegregatedCarry;

public sealed partial class SegregatedCarryStrategy
{
    private decimal PendingDebit(string venue) =>
        TransferChannel.Legs(Config.Channel).Where(l => !l.Done && l.Amount < 0m && l.Venue == venue).Sum(l => -l.Amount);

    private void LandTransfers()
    {
        List<CashLeg> legs = TransferChannel.Legs(Config.Channel);
        if (legs.Count > 0 && legs.All(l => l.Done))
        {
            Note("transfer_landed", -1, Invariant($"amount={legs.Where(l => l.Amount > 0m).Max(l => l.Amount)}"));
            legs.Clear();
        }
    }

    /// <summary>Back to the alpha split when off by more than the threshold; one transfer in flight at a time.</summary>
    private void RequestTransfer(Tick tick)
    {
        List<CashLeg> legs = TransferChannel.Legs(Config.Channel);
        if (legs.Count > 0)
        {
            return;
        }

        decimal deviation = SpotWallet(tick) - (Config.Alpha * tick.Equity);
        if (Math.Abs(deviation) <= Config.TransferThreshold * tick.Equity)
        {
            return;
        }

        bool fromSpot = deviation > 0m;
        decimal amount;
        if (fromSpot)
        {
            amount = Math.Min(deviation, Free(SpotVenue) - tick.SpotReserved);
            if (Cash(PerpVenue) + PerpUnrealized() + amount <= 0m)
            {
                return; // the perp wallet would stay bankrupt: segregation caps the loss there
            }
        }
        else
        {
            var book = PerpBook(tick, tick.Target);
            decimal unrealized = PerpUnrealized();
            decimal initial = book.Notional / Config.Leverage;
            amount = Math.Min(-deviation, Cash(PerpVenue) - initial - Math.Max(0m, -unrealized));
            amount = Math.Min(amount, Free(PerpVenue) - Math.Max(0m, -unrealized));
            if (Config.Lar && book.Notional > 0m)
            {
                amount = Math.Min(amount, book.Equity - book.Maintenance - (book.Notional * Config.LarRestore * Config.Kappa * book.Excursion));
            }
        }

        amount = RiskEngine.Lattice(amount, 0.01m, up: false);
        if (amount <= 0m)
        {
            return;
        }

        string from = fromSpot ? SpotVenue : PerpVenue;
        string to = fromSpot ? PerpVenue : SpotVenue;
        UnixNanos arrive = Clock.Timestamp.Add(TimeSpan.FromHours(Config.TransferDelayHours));
        if (Config.BridgeVenue.Length > 0)
        {
            legs.Add(new CashLeg { Venue = from, Amount = -amount, Due = Now });
            legs.Add(new CashLeg { Venue = Config.BridgeVenue, Amount = amount, Due = Now });
            legs.Add(new CashLeg { Venue = Config.BridgeVenue, Amount = -amount, Due = arrive.Value });
        }
        else
        {
            legs.Add(new CashLeg { Venue = from, Amount = -amount, Due = arrive.Value });
        }

        legs.Add(new CashLeg { Venue = to, Amount = amount, Due = arrive.Value });
        SetTimeAlert("arrival", arrive, _ => { });
        Note(tick, "transfer_request", -1, Invariant($"amount={amount} from={from} to={to}"));
    }
}
