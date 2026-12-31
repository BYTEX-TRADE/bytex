using Bytex.Core.Model.Identifiers;

namespace FixedForFloating;

/// <summary>A signed quantity to trade in one instrument.</summary>
public readonly record struct Leg(MarketKey Contract, decimal Quantity);

/// <summary>
/// The legs held on one underlying, what they have earned, and the orders that take them to the target.
/// The perpetual is always sized off the dated leg, never the other way round: the dated future is the illiquid side,
/// so whatever part of it filled is what gets hedged.
/// </summary>
public sealed class SwapBook
{
    private readonly SortedDictionary<MarketKey, decimal> _dated = [];
    private decimal _cash;

    public SwapBook(MarketKey perpetual) => Perpetual = perpetual;

    public MarketKey Perpetual { get; }

    public Swap? Target { get; private set; }

    /// <summary>Base quantity wanted on each leg.</summary>
    public decimal Quantity { get; private set; }

    /// <summary>Value of one leg when the swap was opened or rolled into, the base the stop is measured on.</summary>
    public decimal EntryNotional { get; private set; }

    public string Reason { get; private set; } = "wait";

    public decimal PerpetualPosition { get; private set; }

    public decimal DatedPosition => _dated.Values.Sum();

    /// <summary>Base quantity one leg has that the other does not.</summary>
    public decimal Unmatched => DatedPosition + PerpetualPosition;

    public bool IsFlat => PerpetualPosition == 0m && _dated.Count == 0;

    public IEnumerable<MarketKey> HeldContracts => _dated.Keys;

    public decimal Position(MarketKey contract) =>
        contract == Perpetual ? PerpetualPosition : _dated.GetValueOrDefault(contract);

    /// <summary>Sets the target. A new contract is a new swap, so its profit and its stop start from today's marks.</summary>
    public void Aim(Decision decision, decimal quantity, Func<MarketKey, decimal> mark)
    {
        if (decision.Target is not null && decision.Target != Target)
        {
            _cash -= Profit(mark);
            EntryNotional = quantity * mark(Perpetual);
        }

        Target = decision.Target;
        Quantity = decision.Target is null ? 0m : quantity;
        Reason = decision.Reason;
    }

    public void ApplyFill(MarketKey contract, decimal signedQuantity, decimal price, decimal commission)
    {
        _cash -= (signedQuantity * price) + commission;
        if (contract == Perpetual)
        {
            PerpetualPosition += signedQuantity;
            return;
        }

        decimal position = _dated.GetValueOrDefault(contract) + signedQuantity;
        if (position == 0m)
        {
            _dated.Remove(contract);
        }
        else
        {
            _dated[contract] = position;
        }
    }

    /// <summary>A positive rate is paid by the long side and received by the short side.</summary>
    public void ApplyFunding(decimal rate, decimal price) => _cash -= PerpetualPosition * price * rate;

    /// <summary>Profit since the swap was opened or rolled into: both price legs, funding and costs, at the given marks.</summary>
    public decimal Profit(Func<MarketKey, decimal> mark)
    {
        decimal value = _cash;
        if (PerpetualPosition != 0m)
        {
            value += PerpetualPosition * mark(Perpetual);
        }

        foreach ((MarketKey contract, decimal position) in _dated)
        {
            value += position * mark(contract);
        }

        return value;
    }

    /// <summary>
    /// This hour's orders. <paramref name="clip"/> is the most of a contract that may trade now. The perpetual order
    /// brings the hedge to where the dated legs will be if they fill, so a short fill is corrected an hour later.
    /// </summary>
    public IReadOnlyList<Leg> Plan(Func<MarketKey, decimal> clip)
    {
        decimal opening = 0m;
        if (Target is { } target)
        {
            opening = Step((target.Side * Quantity) - Position(target.Contract), clip(target.Contract));
        }

        List<Leg> closing = [.. _dated
            .Where(leg => leg.Key != Target?.Contract)
            .Select(leg => new Leg(leg.Key, Step(-leg.Value, clip(leg.Key))))];
        decimal released = closing.Sum(leg => leg.Quantity);
        if (Math.Sign(opening) * Math.Sign(released) < 0)
        {
            // A roll. Moving both dated legs by the same amount leaves the perpetual with nothing to trade.
            decimal common = Math.Min(Math.Abs(opening), Math.Abs(released));
            opening = Clip(opening, common);
            for (int i = 0; i < closing.Count; i++)
            {
                closing[i] = closing[i] with { Quantity = Clip(closing[i].Quantity, common) };
                common -= Math.Abs(closing[i].Quantity);
            }
        }

        List<Leg> orders = [.. closing.Where(leg => leg.Quantity != 0m)];
        if (opening != 0m)
        {
            orders.Add(new Leg(Target!.Contract, opening));
        }

        decimal hedge = -(DatedPosition + orders.Sum(leg => leg.Quantity)) - PerpetualPosition;
        if (hedge != 0m)
        {
            orders.Add(new Leg(Perpetual, hedge));
        }

        return orders;
    }

    /// <summary>One clip of a dated leg, less any gap it would widen, so a hedge that is not filling cannot fall further behind.</summary>
    private decimal Step(decimal quantity, decimal clip) =>
        Clip(quantity, Math.Sign(quantity) == Math.Sign(Unmatched) ? Math.Max(0m, clip - Math.Abs(Unmatched)) : clip);

    private static decimal Clip(decimal quantity, decimal most) =>
        Math.Sign(quantity) * Math.Min(Math.Abs(quantity), most);
}
