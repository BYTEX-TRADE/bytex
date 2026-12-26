using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>One coin's funding history and what a rule made of it, without prices or orders.</summary>
public sealed record Ledger(string Code, IReadOnlyList<long> Times, IReadOnlyList<decimal> Rates, IReadOnlyList<bool> On, decimal Cost, decimal Spill, int Switches, decimal Best, int Broken)
{
    public decimal Ratio => Best == 0m ? 0m : Cost / Best;

    /// <summary>
    /// Runs the rule over the payments. <see cref="Broken"/> counts the payments after which the cost stood above three
    /// times the best schedule plus the spill, which the proof says is never. <see cref="On"/> is what each payment met.
    /// </summary>
    public static Ledger Of(string code, IReadOnlyList<long> times, IReadOnlyList<decimal> rates, SwitchRule rule, decimal fee, decimal scale = 1m)
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(rates);
        decimal[] best = Hindsight.Best(rates, fee);
        SwitchBook book = new(rule, fee, scale);
        bool[] on = new bool[rates.Count];
        int broken = 0;
        for (int i = 0; i < rates.Count; i++)
        {
            on[i] = book.On;
            book.Add(times[i], rates[i]);
            if (book.Cost > (3m * best[i]) + book.Spill + 0.000000001m)
            {
                broken++;
            }
        }

        return new Ledger(code, times, rates, on, book.Cost, book.Spill, book.Switches, best.Length == 0 ? 0m : best[^1], broken);
    }

    public static (long[] Times, decimal[] Rates) Read(string catalog, string code)
    {
        List<FundingRateUpdate> all = [];
        IAsyncEnumerator<FundingRateUpdate> stream = new MarketArchive(catalog).StreamFundingRatesAsync(Coins.PerpKey(code)).GetAsyncEnumerator();
        try
        {
            while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                all.Add(stream.Current);
            }
        }
        finally
        {
            stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return all.Count == 0
            ? throw new InvalidOperationException($"The catalog has no funding payments for {code}.")
            : ([.. all.Select(p => p.EventTime.Value)], [.. all.Select(p => p.Rate)]);
    }
}
