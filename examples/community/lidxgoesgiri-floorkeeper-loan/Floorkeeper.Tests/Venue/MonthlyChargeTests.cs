using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Floorkeeper.Strategies.Venue;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Floorkeeper.Tests.Venue;

public sealed class MonthlyChargeTests
{
    [Fact]
    public void Twelve_charges_on_the_first_at_midnight()
    {
        FakeVenue venue = new() { HasPosition = true };

        Tick(new MonthlyCharge(Interest()), venue, "2025-10-01T01:00:00Z", "2026-12-31T00:00:00Z");

        Assert.Equal(
            [
                "2025-11-01T00:00:00.0000000Z -50 interest 2025-11", "2025-12-01T00:00:00.0000000Z -50 interest 2025-12",
                "2026-01-01T00:00:00.0000000Z -50 interest 2026-01", "2026-02-01T00:00:00.0000000Z -50 interest 2026-02",
                "2026-03-01T00:00:00.0000000Z -50 interest 2026-03", "2026-04-01T00:00:00.0000000Z -50 interest 2026-04",
                "2026-05-01T00:00:00.0000000Z -50 interest 2026-05", "2026-06-01T00:00:00.0000000Z -50 interest 2026-06",
                "2026-07-01T00:00:00.0000000Z -50 interest 2026-07", "2026-08-01T00:00:00.0000000Z -50 interest 2026-08",
                "2026-09-01T00:00:00.0000000Z -50 interest 2026-09", "2026-10-01T00:00:00.0000000Z -50 interest 2026-10",
            ],
            venue.Charges);
    }

    [Fact]
    public void A_jump_over_two_months_charges_twice()
    {
        FakeVenue venue = new() { HasPosition = true };
        MonthlyCharge charge = new(Interest());

        charge.OnTime(UnixNanos.Parse("2025-10-15T00:00:00Z"), venue);
        charge.OnTime(UnixNanos.Parse("2025-12-02T05:00:00Z"), venue);

        Assert.Equal(
            ["2025-12-02T05:00:00.0000000Z -50 interest 2025-11", "2025-12-02T05:00:00.0000000Z -50 interest 2025-12"],
            venue.Charges);
    }

    [Fact]
    public void No_charge_without_an_open_position()
    {
        FakeVenue venue = new() { HasPosition = false };
        MonthlyCharge charge = new(Interest(("months", "2")));

        Tick(charge, venue, "2025-10-01T01:00:00Z", "2025-11-15T00:00:00Z");
        Assert.Empty(venue.Charges);

        // The skipped month still counts: a two-month loan does not grow a third month.
        venue.HasPosition = true;
        Tick(charge, venue, "2025-11-15T01:00:00Z", "2026-03-01T00:00:00Z");
        Assert.Equal(["2025-12-01T00:00:00.0000000Z -50 interest 2025-12"], venue.Charges);
    }

    [Fact]
    public void A_charge_can_be_due_even_when_nothing_is_held()
    {
        FakeVenue venue = new() { HasPosition = false };

        Tick(new MonthlyCharge(Interest(("onlyWhileOpen", "false"), ("label", "rent"))), venue, "2025-10-01T01:00:00Z", "2025-11-02T00:00:00Z");

        Assert.Equal(["2025-11-01T00:00:00.0000000Z -50 rent 2025-11"], venue.Charges);
    }

    [Theory]
    [InlineData("2025-10-01T00:00:00Z", 1, "2025-11-01T00:00:00Z")]
    [InlineData("2025-10-01T01:00:00Z", 1, "2025-11-01T00:00:00Z")]
    [InlineData("2025-10-31T23:00:00Z", 1, "2025-11-01T00:00:00Z")]
    [InlineData("2025-10-01T01:00:00Z", 3, "2026-01-01T00:00:00Z")]
    [InlineData("2024-01-31T12:00:00Z", 1, "2024-02-01T00:00:00Z")]
    public void Due_dates_are_the_first_of_the_following_months(string start, int month, string expected) =>
        Assert.Equal(UnixNanos.Parse(expected), MonthCalendar.Due(UnixNanos.Parse(start), month));

    [Theory]
    [InlineData("amount", null)]
    [InlineData("amount", "fifty")]
    [InlineData("amount", "-50")]
    [InlineData("currency", "NOPE")]
    [InlineData("months", "0")]
    [InlineData("months", "1.5")]
    [InlineData("onlyWhileOpen", "maybe")]
    [InlineData("label", " ")]
    [InlineData("interval", "7")]
    public void Bad_or_unknown_parameter_is_named(string key, string? value)
    {
        Dictionary<string, string> parameters = Interest();
        if (value is null)
        {
            parameters.Remove(key);
        }
        else
        {
            parameters[key] = value;
        }

        ArgumentException error = Assert.Throws<ArgumentException>(() => new MonthlyCharge(parameters));

        Assert.Contains($"'{key}'", error.Message, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> Interest(params (string Key, string Value)[] changes)
    {
        Dictionary<string, string> parameters = new()
        {
            ["amount"] = "50",
            ["currency"] = "USDT",
            ["months"] = "12",
            ["onlyWhileOpen"] = "true",
            ["label"] = "interest",
        };
        foreach ((string key, string value) in changes)
        {
            parameters[key] = value;
        }

        return parameters;
    }

    /// <summary>Shows the module every hour from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    private static void Tick(MonthlyCharge charge, FakeVenue venue, string from, string to)
    {
        UnixNanos end = UnixNanos.Parse(to);
        for (UnixNanos now = UnixNanos.Parse(from); now <= end; now = now.AddNanos(UnixNanos.NanosPerHour))
        {
            charge.OnTime(now, venue);
        }
    }

    private sealed class FakeVenue : ISimulatedVenueState
    {
        public bool HasPosition { get; set; }

        public List<string> Charges { get; } = [];

        public Bytex.Core.Model.Identifiers.Venue Venue => new("BINANCE");

        public ILogger Log => NullLogger.Instance;

        public IReadOnlyList<(MarketKey MarketKey, decimal SignedQuantity)> OpenPositions =>
            HasPosition ? [(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT"), 0.1m)] : [];

        public Instrument? Instrument(MarketKey marketKey) => null;

        public decimal? Price(MarketKey marketKey) => null;

        public decimal? Notional(MarketKey marketKey) => null;

        public void Charge(string module, Money amount, string reason, UnixNanos ts)
        {
            Assert.Equal("floorkeeper.monthlyCharge", module);
            Assert.Equal("USDT", amount.Currency.Code);
            Charges.Add(FormattableString.Invariant($"{ts} {amount.Amount} {reason}"));
        }
    }
}
