using System.Globalization;
using Bytex.Core.Model.Primitives;

namespace KeepYourKeys;

/// <summary>
/// Three yes-or-no questions about the daily close, each speaking for one third of the money: is it above its 50-day
/// average, is it above its 200-day average, and, asked only when a month ends, is it above the close a year earlier.
/// </summary>
public sealed class TrendRules
{
    public const int Count = 3;
    private const int _short = 50, _long = 200;
    private readonly Dictionary<DateOnly, decimal> _byDay = new();
    private readonly List<decimal> _closes = new();
    private DateOnly? _openDay;
    private decimal _lastPrice;
    private bool _aboveShort, _aboveLong, _aboveYearAgo;

    public int Votes => (_aboveShort ? 1 : 0) + (_aboveLong ? 1 : 0) + (_aboveYearAgo ? 1 : 0);

    /// <summary>Reads closes from before the run (columns: day, close), so the averages are ready on the first day.</summary>
    public void Load(string path)
    {
        foreach (string line in File.ReadLines(path).Skip(1).Where(l => l.Length > 0))
        {
            string[] parts = line.Split(',');
            FinishDay(
                DateOnly.ParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture),
                decimal.Parse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture));
        }

        if (_closes.Count < _long)
        {
            throw new InvalidOperationException($"'{path}' holds {_closes.Count} days; the 200-day average needs {_long}.");
        }
    }

    /// <summary>Takes the price at a moment and says whether a day has just ended. Days end at midnight UTC.</summary>
    public bool Add(UnixNanos time, decimal price)
    {
        // A candle stamped exactly midnight closes the day before.
        DateOnly day = DateOnly.FromDateTime(time.AddNanos(-1).ToDateTimeUtc());
        bool ended = false;
        if (_openDay is { } open && open != day)
        {
            FinishDay(open, _lastPrice);
            ended = true;
        }

        _openDay = day;
        _lastPrice = price;
        if (time.Value % UnixNanos.NanosPerDay == 0)
        {
            FinishDay(day, price);
            _openDay = null;
            ended = true;
        }

        return ended;
    }

    private void FinishDay(DateOnly day, decimal close)
    {
        _byDay[day] = close;
        _closes.Add(close);
        _aboveShort = IsAboveAverage(close, _short);
        _aboveLong = IsAboveAverage(close, _long);
        DateOnly next = day.AddDays(1);
        if (next.Day == 1)
        {
            _aboveYearAgo = _byDay.TryGetValue(next.AddYears(-1).AddDays(-1), out decimal yearAgo) && close > yearAgo;
        }
    }

    private bool IsAboveAverage(decimal close, int days) =>
        _closes.Count >= days && close > _closes.Skip(_closes.Count - days).Sum() / days;
}
