using Bytex.Core.Model.Identifiers;

namespace FixedForFloating;

/// <summary>A dated future with a price from the hour that just closed.</summary>
public readonly record struct DatedQuote(MarketKey Contract, decimal Price, decimal DaysToExpiry);

/// <summary>
/// A position in the spread. Side +1 receives floating (long the dated future, short the perpetual) and side -1 pays
/// it. The fixed rate is the dated future's premium, locked in by the prices the two legs filled at.
/// </summary>
public sealed record Swap(MarketKey Contract, int Side);

/// <summary>What the book should hold from now on (null is flat) and why.</summary>
public sealed record Decision(Swap? Target, string Reason);

/// <summary>
/// Decides which swap to hold from prices and funding alone. No engine state and no clock, so every branch is testable.
/// </summary>
public sealed class SwapRule
{
    private const decimal DaysPerYear = 365m;
    private const int FillsPerRoundTrip = 4;
    private const int FillsPerRoll = 2;

    private readonly FixedForFloatingConfig _config;

    public SwapRule(FixedForFloatingConfig config) => _config = config;

    /// <summary>The fixed rate: the dated future's premium over the perpetual, as a simple annual rate.</summary>
    public static decimal FixedRate(decimal dated, decimal perpetual, decimal days) =>
        ((dated / perpetual) - 1m) * DaysPerYear / days;

    /// <summary>
    /// The funding rate expected on average from now to expiry. Funding is pulled back to the interest component of
    /// the exchange's formula, so today's level counts fully for a swap that ends tomorrow and hardly at all for one
    /// that ends in a year. This is the mean of an exponential decay over the life of the swap.
    /// </summary>
    public static decimal ExpectedFloating(decimal trailing, decimal neutral, decimal halfLifeDays, decimal days)
    {
        double decay = Math.Log(2d) * (double)(days / halfLifeDays);
        decimal weight = decay < 1e-6 ? 1m : Math.Round((decimal)((1d - Math.Exp(-decay)) / decay), 10);
        return neutral + ((trailing - neutral) * weight);
    }

    /// <summary>What a receiver of floating expects to earn by expiry, before costs, as a fraction of one leg.</summary>
    public decimal ExpectedCarry(DatedQuote quote, decimal perpetual, decimal trailing)
    {
        decimal floating = ExpectedFloating(trailing, _config.NeutralFundingRate, _config.FundingHalfLifeDays, quote.DaysToExpiry);
        return (floating - FixedRate(quote.Price, perpetual, quote.DaysToExpiry)) * quote.DaysToExpiry / DaysPerYear;
    }

    public Decision Decide(Swap? held, decimal heldDaysToExpiry, IReadOnlyList<DatedQuote> quotes, decimal perpetual, decimal trailing)
    {
        if (held is null)
        {
            Swap? entry = Best(quotes, perpetual, trailing, FillsPerRoundTrip, except: null, side: null);
            return new Decision(entry, entry is null ? "wait" : "enter");
        }

        if (heldDaysToExpiry <= _config.ExitDaysBeforeExpiry)
        {
            // Only the dated leg expires. Keeping the perpetual leg makes a roll cost two fills instead of four.
            Swap? next = Best(quotes, perpetual, trailing, FillsPerRoll, held.Contract, held.Side);
            return new Decision(next, next is null ? "exit:expiry" : "roll");
        }

        foreach (DatedQuote quote in quotes)
        {
            if (quote.Contract == held.Contract && held.Side * ExpectedCarry(quote, perpetual, trailing) < -_config.ExitBand)
            {
                return new Decision(null, "exit:carry");
            }
        }

        return new Decision(held, "hold");
    }

    /// <summary>The swap with the most expected carry, if it clears the fills still to be paid plus the hurdle.</summary>
    private Swap? Best(IReadOnlyList<DatedQuote> quotes, decimal perpetual, decimal trailing, int fills, MarketKey? except, int? side)
    {
        decimal best = (fills * _config.CostPerFill) + _config.EntryHurdle;
        Swap? choice = null;
        foreach (DatedQuote quote in quotes)
        {
            if (quote.Contract == except || quote.DaysToExpiry < _config.MinDaysToEnter)
            {
                continue;
            }

            decimal carry = ExpectedCarry(quote, perpetual, trailing);
            int direction = side ?? (carry < 0m && _config.AllowPayFloating ? -1 : 1);
            if (direction * carry > best)
            {
                best = direction * carry;
                choice = new Swap(quote.Contract, direction);
            }
        }

        return choice;
    }
}
