using System.Globalization;

namespace Sireadell.BaselTrafficLight;

/// <summary>What one daily close said.</summary>
/// <param name="Loss">The day's loss as a share of yesterday's close; negative on a day the price rose.</param>
/// <param name="Graded">True when yesterday had a forecast, so today could be graded against it.</param>
/// <param name="Exception">True when the loss was larger than yesterday's forecast.</param>
/// <param name="GradedDays">Graded days on record, at most 250.</param>
/// <param name="Exceptions">Exceptions among them.</param>
/// <param name="Forecast">The new one-day forecast, or null while there are too few losses to make one.</param>
/// <param name="StressedForecast">The largest forecast so far.</param>
/// <param name="AverageForecast">Mean of the last forecasts, or null while there are too few.</param>
/// <param name="AverageStressed">Mean of the last stressed forecasts, or null while there are too few.</param>
/// <param name="Multiplier">What the averages are multiplied by.</param>
/// <param name="MultiplierRose">True when the graded rule's multiplier is higher than at the previous close.</param>
/// <param name="Weight">The share of equity to hold, or null while the strategy is still waiting for its averages.</param>
public sealed record Reading(
    decimal Loss, bool Graded, bool Exception, int GradedDays, int Exceptions, decimal? Forecast, decimal StressedForecast,
    decimal? AverageForecast, decimal? AverageStressed, decimal Multiplier, bool MultiplierRose, decimal? Weight)
{
    public Zone Zone => BaselTable.ZoneOf(Exceptions, GradedDays);
}

/// <summary>
/// The rule without any trading in it: feed it one daily close at a time and it says what share of the account to hold.
/// Each step uses that close and the ones before it, never a later one.
/// </summary>
public sealed class TrafficLight
{
    /// <summary>Scales a one-day loss to ten days, the supervisory horizon.</summary>
    public const decimal SquareRootOfTen = 3.16227766m;

    /// <summary>No forecast is allowed to be smaller, so a run of still days cannot divide by zero.</summary>
    public const decimal LeastForecast = 0.001m;

    private readonly HoldingRule _rule;
    private readonly int _window;
    private readonly int _rank;
    private readonly int _averageDays;
    private readonly decimal _maxExposure;
    private readonly decimal _fixedMultiplier;
    private readonly decimal _volatilityTarget;
    private readonly decimal _weight;

    private readonly Queue<decimal> _losses = new();
    private readonly Queue<bool> _record = new();
    private readonly Queue<decimal> _forecasts = new();
    private readonly Queue<decimal> _stressed = new();
    private decimal? _close;
    private decimal? _forecast;
    private decimal _largest;
    private decimal _multiplier = BaselTable.Highest;

    public TrafficLight(BaselTrafficLightConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Coverage is <= 0m or >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.Coverage, "The coverage is a share of days between 0 and 1.");
        }

        if (config.VarWindow < 1 || config.AverageDays < 2 || config.VarWindow < config.AverageDays)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.VarWindow, "The forecast window must be at least as long as the averages, and those at least 2 days.");
        }

        if (config.MaxExposure is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.MaxExposure, "The largest exposure is a share of equity between 0 and 1.");
        }

        if (config.Weight is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.Weight, "The control weight is a share of equity between 0 and 1.");
        }

        if (config.FixedMultiplier <= 0m || config.VolatilityTarget <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "The control's multiplier and volatility target must be above 0.");
        }

        _rank = Rank(config.VarWindow, config.Coverage);
        if (_rank < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.VarWindow, "The window is too short to read this coverage from it.");
        }

        _rule = config.Rule;
        _window = config.VarWindow;
        _averageDays = config.AverageDays;
        _maxExposure = config.MaxExposure;
        _fixedMultiplier = config.FixedMultiplier;
        _volatilityTarget = config.VolatilityTarget;
        _weight = config.Weight;
    }

    /// <summary>Which of the losses, counted from the largest, is the forecast: the 2nd of 250 at 1 %.</summary>
    public static int Rank(int window, decimal coverage) => (int)decimal.Floor(coverage * (window + 1));

    /// <summary>The k-th largest value, counting equal values separately. The input is not changed.</summary>
    public static decimal KthLargest(IEnumerable<decimal> values, int k)
    {
        decimal[] sorted = [.. values];
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(k, sorted.Length);
        Array.Sort(sorted);
        return sorted[^k];
    }

    /// <summary>The charge for one unit of the coin: ten-day scaling of the larger of today's figure and the multiplied average, for both forecasts.</summary>
    public static decimal Charge(decimal forecast, decimal averageForecast, decimal stressed, decimal averageStressed, decimal multiplier) =>
        SquareRootOfTen * (Math.Max(forecast, multiplier * averageForecast) + Math.Max(stressed, multiplier * averageStressed));

    /// <summary>The largest share of the account whose charge the whole account covers.</summary>
    public static decimal WeightFor(decimal charge, decimal maxExposure) => charge <= 0m ? maxExposure : Math.Min(maxExposure, 1m / charge);

    /// <summary>How far under the close the stop rests: a one-day fall as large as the ten-day forecast loss, at most half.</summary>
    public static decimal StopDistance(decimal forecast) => Math.Min(0.50m, SquareRootOfTen * forecast);

    /// <summary>Sample standard deviation.</summary>
    public static decimal Deviation(IReadOnlyCollection<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentOutOfRangeException.ThrowIfLessThan(values.Count, 2);
        decimal mean = values.Sum() / values.Count;
        return SquareRoot(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
    }

    /// <summary>Newton's method in decimal, so that no step of a run passes through binary floating point.</summary>
    public static decimal SquareRoot(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value == 0m)
        {
            return 0m;
        }

        // From above the root every step comes down, until rounding stops it.
        decimal guess = Math.Max(1m, value);
        while (true)
        {
            decimal next = (guess + (value / guess)) / 2m;
            if (next >= guess)
            {
                return guess;
            }

            guess = next;
        }
    }

    public Reading Add(decimal close)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(close);
        if (_close is not { } before)
        {
            _close = close;
            return new Reading(0m, false, false, 0, 0, null, 0m, null, null, _multiplier, false, null);
        }

        _close = close;
        decimal loss = 1m - (close / before);

        // First grade the forecast made at the previous close. Only then may today's loss enter the next forecast:
        // the other way round, a forecast would be graded on a day it had already seen.
        bool graded = _forecast is not null;
        bool exception = _forecast is { } made && loss > made;
        if (graded)
        {
            Push(_record, exception, BaselTable.RecordDays);
        }

        int exceptions = _record.Count(e => e);

        Push(_losses, loss, _window);
        if (_losses.Count == _window)
        {
            decimal forecast = Math.Max(LeastForecast, KthLargest(_losses, _rank));
            _forecast = forecast;
            _largest = Math.Max(_largest, forecast);
            Push(_forecasts, forecast, _averageDays);
            Push(_stressed, _largest, _averageDays);
        }

        // Without a full record the multiplier is the highest one for every rule. The control must share this, or the
        // caution of the first graded year would be mistaken for something the exception count did.
        decimal multiplier = _record.Count < BaselTable.RecordDays ? BaselTable.Highest
            : _rule == HoldingRule.Ungraded ? _fixedMultiplier
            : BaselTable.Multiplier(exceptions);
        bool rose = _rule == HoldingRule.Graded && multiplier > _multiplier;
        _multiplier = multiplier;

        if (_forecasts.Count < _averageDays)
        {
            return new Reading(loss, graded, exception, _record.Count, exceptions, _forecast, _largest, null, null, multiplier, rose, null);
        }

        decimal average = _forecasts.Sum() / _averageDays;
        decimal averageStressed = _stressed.Sum() / _averageDays;
        decimal weight = _rule switch
        {
            HoldingRule.Volatility => VolatilityWeight(),
            HoldingRule.ConstantMix => _weight,
            HoldingRule.BuyAndHold => _maxExposure,
            _ => WeightFor(Charge(_forecast!.Value, average, _largest, averageStressed, multiplier), _maxExposure),
        };
        return new Reading(loss, graded, exception, _record.Count, exceptions, _forecast, _largest, average, averageStressed, multiplier, rose, weight);
    }

    private decimal VolatilityWeight()
    {
        decimal deviation = Deviation([.. _losses.Skip(_losses.Count - _averageDays)]);
        return deviation == 0m ? _maxExposure : Math.Min(_maxExposure, _volatilityTarget / deviation);
    }

    /// <summary>Everything the next close needs, as text. Restoring it continues the run as if it had never stopped.</summary>
    public string Snapshot()
    {
        static string Join(IEnumerable<decimal> values) => string.Join(',', values.Select(Text));
        return string.Join(';',
            _close is { } close ? Text(close) : string.Empty,
            _forecast is { } forecast ? Text(forecast) : string.Empty,
            Text(_largest),
            Text(_multiplier),
            Join(_losses),
            string.Concat(_record.Select(e => e ? '1' : '0')),
            Join(_forecasts),
            Join(_stressed));
    }

    public void Restore(string snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string[] parts = snapshot.Split(';');
        if (parts.Length != 8)
        {
            throw new FormatException("The saved state does not have the eight parts this version writes.");
        }

        _close = parts[0].Length == 0 ? null : Number(parts[0]);
        _forecast = parts[1].Length == 0 ? null : Number(parts[1]);
        _largest = Number(parts[2]);
        _multiplier = Number(parts[3]);
        Fill(_losses, parts[4]);
        _record.Clear();
        foreach (char mark in parts[5])
        {
            _record.Enqueue(mark == '1');
        }

        Fill(_forecasts, parts[6]);
        Fill(_stressed, parts[7]);
    }

    private static void Fill(Queue<decimal> queue, string text)
    {
        queue.Clear();
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            queue.Enqueue(Number(part));
        }
    }

    private static void Push<T>(Queue<T> queue, T value, int most)
    {
        queue.Enqueue(value);
        while (queue.Count > most)
        {
            queue.Dequeue();
        }
    }

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
