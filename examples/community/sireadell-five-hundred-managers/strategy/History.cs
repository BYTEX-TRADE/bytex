namespace Sireadell.FiveHundredManagers;

/// <summary>One finished day of one coin. Volume is in USDT: coins traded times the close.</summary>
public readonly record struct Candle(double Open, double High, double Low, double Close, double Volume);

/// <summary>Finished daily candles of all coins. It holds nothing later than the last day, so a rule cannot look ahead.</summary>
public sealed class History(int coins)
{
    private readonly List<DateOnly> _days = [];
    private readonly List<Candle[]> _rows = [];

    public int Coins { get; } = coins;

    public int Count => _days.Count;

    public DateOnly Today => _days[^1];

    public void Add(DateOnly day, Candle[] row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Length != Coins || (_days.Count > 0 && day <= _days[^1]))
        {
            throw new ArgumentException("One candle per coin, and days in order.");
        }

        _days.Add(day);
        _rows.Add(row);
    }

    public DateOnly Day(int ago) => _days[^(ago + 1)];

    /// <summary>The candle of a coin some days ago; 0 is the last finished day.</summary>
    public Candle At(int coin, int ago = 0) => _rows[^(ago + 1)][coin];

    public double Close(int coin, int ago = 0) => At(coin, ago).Close;

    /// <summary>The change over one day, as a share of the price.</summary>
    public double Return(int coin, int ago = 0) => (Close(coin, ago) / Close(coin, ago + 1)) - 1;
}
