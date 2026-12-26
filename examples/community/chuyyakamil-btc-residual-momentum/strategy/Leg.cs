using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Chuyyakamil.ResidualMomentum;

/// <summary>One market: its daily closes and what the book wants of it.</summary>
internal sealed class Leg(CandleSeries series)
{
    private readonly SortedDictionary<long, decimal> _closes = [];

    public CandleSeries Series { get; } = series;

    public Instrument? Instrument { get; set; }

    public UnixNanos LastBar { get; private set; }

    public decimal Close { get; private set; }

    public int Side { get; set; }

    public decimal Weight { get; set; }

    public bool Stopped { get; set; }

    public CoinFit? Fit { get; set; }

    public decimal EntryPrice { get; set; }

    public decimal EntryBtc { get; set; }

    public decimal EntryBeta { get; set; }

    public decimal EntryVol { get; set; }

    /// <summary>The UTC day a bar belongs to, from the time it closed: midnight still counts as the day before.</summary>
    public static long DayOf(UnixNanos close) => (close.Value - 1) / UnixNanos.NanosPerDay;

    public static bool EndsDay(UnixNanos close) => DayOf(close.Add(TimeSpan.FromMinutes(1))) > DayOf(close);

    public void Record(Bar bar)
    {
        if (bar.EventTime <= LastBar)
        {
            return;
        }

        LastBar = bar.EventTime;
        Close = bar.Close.Value;
        _closes[DayOf(bar.EventTime)] = Close;
        while (_closes.Count > 400)
        {
            _closes.Remove(_closes.First().Key);
        }
    }

    /// <summary>Daily returns for the days up to and including the given one, or null when a day is missing.</summary>
    public decimal[]? Returns(long day, int count)
    {
        decimal[] result = new decimal[count];
        for (int i = 0; i < count; i++)
        {
            if (!_closes.TryGetValue(day - i, out decimal now) || !_closes.TryGetValue(day - i - 1, out decimal before))
            {
                return null;
            }

            result[count - 1 - i] = (now / before) - 1m;
        }

        return result;
    }
}
