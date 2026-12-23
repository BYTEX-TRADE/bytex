using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Strategies.Venue;

/// <summary>Takes a fixed amount from the account on the first of every month: the interest on a loan, or a wage bill.</summary>
public sealed class MonthlyCharge : ISimulationModule
{
    public const string ModuleName = "floorkeeper.monthlyCharge";

    private static readonly string[] _settings = ["amount", "currency", "months", "onlyWhileOpen", "label"];

    private readonly Money _amount;
    private readonly int _months;
    private readonly bool _onlyWhileOpen;
    private readonly string _label;
    private UnixNanos? _firstTick;
    private int _monthsPassed;

    public MonthlyCharge(IReadOnlyDictionary<string, string> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.Keys.Except(_settings, StringComparer.Ordinal).FirstOrDefault() is { } unknown)
        {
            throw Invalid(unknown, $"is not a setting of this module; it has {string.Join(", ", _settings)}");
        }

        if (!decimal.TryParse(Read("amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount))
        {
            throw Invalid("amount", "must be a number, zero or more");
        }

        if (!Currency.IsRegistered(Read("currency")))
        {
            throw Invalid("currency", "is not a currency the Engine knows");
        }

        if (!int.TryParse(Read("months"), NumberStyles.None, CultureInfo.InvariantCulture, out _months) || _months == 0)
        {
            throw Invalid("months", "must be a whole number above zero");
        }

        if (!bool.TryParse(Read("onlyWhileOpen"), out _onlyWhileOpen))
        {
            throw Invalid("onlyWhileOpen", "must be true or false");
        }

        _amount = new Money(amount, Currency.FromCode(Read("currency")));
        _label = Read("label");

        string Read(string key) =>
            parameters.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value : throw Invalid(key, "is missing");
    }

    public string Name => ModuleName;

    /// <summary>The Engine calls this before it handles the data of the same time, so a check at midnight already sees the charge.</summary>
    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        _firstTick ??= now;
        while (_monthsPassed < _months && MonthCalendar.Due(_firstTick.Value, _monthsPassed + 1) is var due && due <= now)
        {
            _monthsPassed++;
            if (!_onlyWhileOpen || venue.OpenPositions.Count > 0)
            {
                venue.Charge(Name, -_amount, string.Create(CultureInfo.InvariantCulture, $"{_label} {due.ToDateTimeOffset():yyyy-MM}"), now);
            }
        }
    }

    private static ArgumentException Invalid(string key, string problem) => new($"{ModuleName}: '{key}' {problem}.");
}
