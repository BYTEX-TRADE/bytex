using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Tillson's T3 moving average (1998). It applies the generalized DEMA three times:
/// GD = (1 + v) * EMA - v * EMA(EMA), and T3 = GD(GD(GD(price))).
/// The six cascaded EMAs use the engine convention of seeding with the first input.
/// The published coefficients are
/// c1 = -v^3,
/// c2 = 3v^2 + 3v^3,
/// c3 = -6v^2 - 3v - 3v^3,
/// c4 = 1 + 3v + v^3 + 3v^2,
/// and T3 = c1*e6 + c2*e5 + c3*e4 + c4*e3.
/// A volume factor of 0 reduces T3 to the triple EMA. The default volume factor is 0.7.
/// </summary>
public sealed class TillsonT3 : MovingAverage
{
    /// <summary>The period Tillson used in the original examples.</summary>
    public const int DefaultT3Period = 5;

    /// <summary>The volume factor Tillson recommended.</summary>
    public const decimal DefaultVolumeFactor = 0.7m;

    private readonly decimal _alpha;
    private readonly decimal _c1;
    private readonly decimal _c2;
    private readonly decimal _c3;
    private readonly decimal _c4;
    private decimal _e1;
    private decimal _e2;
    private decimal _e3;
    private decimal _e4;
    private decimal _e5;
    private decimal _e6;
    private bool _started;

    /// <summary>
    /// Creates a T3 average.
    /// </summary>
    /// <param name="period">EMA period of each of the six stages. Must be at least 1.</param>
    /// <param name="volumeFactor">Tillson's volume factor v, from 0 to 1 inclusive.</param>
    /// <param name="priceType">Price extracted from quotes.</param>
    public TillsonT3(int period = DefaultT3Period, decimal volumeFactor = DefaultVolumeFactor, PriceType priceType = PriceType.Last)
        : base("T3", period, priceType)
    {
        if (volumeFactor < 0m || volumeFactor > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(volumeFactor), volumeFactor, "Volume factor must be between 0 and 1.");
        }

        VolumeFactor = volumeFactor;
        _alpha = 2m / (period + 1m);
        decimal v2 = volumeFactor * volumeFactor;
        decimal v3 = v2 * volumeFactor;
        _c1 = -v3;
        _c2 = 3m * v2 + 3m * v3;
        _c3 = -6m * v2 - 3m * volumeFactor - 3m * v3;
        _c4 = 1m + 3m * volumeFactor + v3 + 3m * v2;
    }

    /// <summary>The volume factor v used by the generalized DEMA.</summary>
    public decimal VolumeFactor { get; }

    /// <inheritdoc />
    public override void UpdateRaw(decimal value)
    {
        decimal e1 = Next(_e1, value, _started);
        decimal e2 = Next(_e2, e1, _started);
        decimal e3 = Next(_e3, e2, _started);
        decimal e4 = Next(_e4, e3, _started);
        decimal e5 = Next(_e5, e4, _started);
        decimal e6 = Next(_e6, e5, _started);
        decimal next = _c1 * e6 + _c2 * e5 + _c3 * e4 + _c4 * e3;
        int count = checked(Count + 1);

        _e1 = e1;
        _e2 = e2;
        _e3 = e3;
        _e4 = e4;
        _e5 = e5;
        _e6 = e6;
        _started = true;
        Value = next;
        Count = count;
        HasInputs = true;
        IsInitialized = count >= Period;
    }

    /// <inheritdoc />
    public override void Reset()
    {
        base.Reset();
        _e1 = _e2 = _e3 = _e4 = _e5 = _e6 = 0m;
        _started = false;
    }

    private decimal Next(decimal previous, decimal input, bool started)
    {
        if (!started)
        {
            return input;
        }

        if (input == previous)
        {
            return previous;
        }

        return _alpha * input + (1m - _alpha) * previous;
    }

}
