using System.Globalization;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;

namespace Sireadell.FastKnock;

/// <summary>One step of a ladder: its order, what it bought, and when.</summary>
public sealed class Rung
{
    public Order? Buy { get; set; }

    public decimal Held { get; set; }

    /// <summary>The stamp of the candle at which the first fill was seen. Zero until then.</summary>
    public long At { get; set; }

    public bool Filled { get; set; }
}

/// <summary>Everything the strategy knows about one coin.</summary>
public sealed class Ladder(Instrument instrument, int rungs)
{
    public Instrument Instrument { get; } = instrument;

    public string Coin { get; } = instrument.Id.Symbol.Value;

    public List<(long At, decimal Close)> Hours { get; } = [];

    public Rung[] Rungs { get; private set; } = [.. Enumerable.Range(0, rungs).Select(_ => new Rung())];

    public decimal LastClose { get; set; }

    /// <summary>The stamp of the last candle.</summary>
    public long Now { get; set; }

    public long Week { get; set; }

    public long Start { get; set; }

    public decimal Stop { get; set; }

    /// <summary>The stop was touched. All that is left is sold at the next opens.</summary>
    public bool Stopped { get; set; }

    public bool Pulled { get; set; }

    public Order? StopOrder { get; set; }

    public Order? Sale { get; set; }

    /// <summary>The stop is being cancelled. The next sale goes out once that is confirmed.</summary>
    public bool Waiting { get; set; }

    public decimal Held => Rungs.Sum(r => r.Held);

    public void Clear() => Rungs = [.. Rungs.Select(_ => new Rung())];

    /// <summary>Takes a sale from the lots, first the ones named by <paramref name="first"/>, then nearest step first.</summary>
    public void Take(decimal quantity, Func<Rung, bool> first)
    {
        foreach (Rung rung in Rungs.OrderBy(r => first(r) ? 0 : 1))
        {
            decimal part = Math.Min(rung.Held, quantity);
            rung.Held -= part;
            quantity -= part;
        }
    }

    public static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    public static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
