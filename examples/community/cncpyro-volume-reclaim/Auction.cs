namespace VolumeReclaim;

internal readonly record struct Candle(decimal Low, decimal Close, decimal Volume);
internal readonly record struct Setup(decimal Floor, decimal Stop, decimal Required, decimal Cleared, int Age);
internal readonly record struct Ticket(decimal Quantity, decimal Stop, decimal Decision)
{
    public decimal Target => Decision + 2m * (Decision - Stop);
    public bool IsIntact(decimal executionBarLow) => executionBarLow > Stop;
}

// A low that is swept and reclaimed is a hypothesis. Require at least one more
// complete candle before a decision. Count no volume from bars straddling the floor.
internal sealed class Auction(bool requireTurnover, decimal notionalCap = 300m)
{
    private const int Lookback = 12;
    private const int Expiry = 4;
    private readonly Queue<Candle> _prior = new();
    private Setup? _setup;

    public Ticket? Observe(Candle bar, bool available)
    {
        Ticket? ticket = null;
        if (!available)
        {
            _setup = null;
        }
        else if (_setup is { } s)
        {
            _setup = null;
            if (bar.Close > s.Floor && bar.Low > s.Stop)
            {
                decimal cleared = bar.Low > s.Floor ? s.Cleared + bar.Volume : 0m;
                if (!requireTurnover || cleared >= s.Required)
                {
                    ticket = Size(bar.Close, s.Stop, notionalCap);
                }
                else if (s.Age + 1 < Expiry)
                {
                    _setup = s with { Age = s.Age + 1, Cleared = cleared };
                }
            }
        }
        else if (_prior.Count == Lookback)
        {
            decimal floor = _prior.Min(b => b.Low);
            decimal[] volumes = _prior.Select(b => b.Volume).Order().ToArray();
            decimal median = (volumes[5] + volumes[6]) / 2m;
            if (bar.Low < floor && bar.Close > floor && bar.Volume >= median && bar.Volume > 0m)
            {
                _setup = new Setup(floor, bar.Low, bar.Volume, 0m, 0);
            }
        }

        _prior.Enqueue(bar);
        if (_prior.Count > Lookback)
        {
            _prior.Dequeue();
        }

        return ticket;
    }

    // Budgets in USD at the decision close. Include both nominal taker fees.
    // Delay, gaps and close-based stops mean the eventual loss can exceed the budget.
    internal static Ticket? Size(decimal price, decimal low, decimal cap = 300m)
    {
        if (low <= 0m || price <= low)
        {
            return null;
        }

        decimal risk = price - low;
        decimal units = Math.Min(cap / price, 15m / (risk + (price + low) * 0.001m));
        decimal quantity = Math.Floor(units * 100_000_000m) / 100_000_000m;
        return quantity >= 0.00001m ? new Ticket(quantity, low, price) : null;
    }
}
