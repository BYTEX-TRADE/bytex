using Bytex.Core.Model.Primitives;

namespace HomemadeCalls;

/// <summary>
/// One call option, made by trading the coin itself.
///
/// <para>
/// Above its strike the ticket should hold <c>slope x (price - strike)</c> coins, up to <c>mostCoins</c>. Somebody who
/// held exactly that at every price on the way up, for nothing, would have earned <see cref="Payoff"/>. Real trades come
/// in steps and pay fees, so the ticket has less than that, and the shortfall is what the option has cost so far: its
/// <see cref="Premium"/>. A payoff is never negative, so a ticket can never have lost more than its premium.
/// </para>
/// </summary>
public sealed class Ticket
{
    private readonly decimal _slope;
    private readonly decimal _mostCoins;
    private readonly decimal _stepSquared;
    private decimal _hedgedAt;
    private decimal _feeRate;

    /// <param name="name">Starts the id of every order the ticket sends.</param>
    /// <param name="expires">When the ticket is sold, whatever it is worth.</param>
    /// <param name="strike">The price it was struck at, below which it holds nothing.</param>
    /// <param name="slope">Coins to hold for every unit of price above the strike.</param>
    /// <param name="mostCoins">The most coins it may hold.</param>
    /// <param name="stepSquared">The square of the price move that calls for a trade.</param>
    public Ticket(string name, UnixNanos expires, decimal strike, decimal slope, decimal mostCoins, decimal stepSquared)
    {
        Name = name;
        Expires = expires;
        Strike = strike;
        _slope = slope;
        _mostCoins = mostCoins;
        _stepSquared = stepSquared;
        _hedgedAt = strike;
    }

    public string Name { get; }

    public UnixNanos Expires { get; }

    public decimal Strike { get; }

    /// <summary>Coins held now.</summary>
    public decimal Coins { get; private set; }

    /// <summary>What its trades have brought in, less what they cost, fees included.</summary>
    public decimal Cash { get; private set; }

    /// <summary>The coins the payoff calls for at a price: its slope there.</summary>
    public decimal CoinsAt(decimal price) => Math.Clamp(_slope * (price - Strike), 0m, _mostCoins);

    /// <summary>What a free and perfect copy of the option would have earned at a price.</summary>
    public decimal Payoff(decimal price)
    {
        decimal coins = CoinsAt(price);
        decimal climb = coins / _slope; // the part of the rise on which the holding was still growing
        return (coins * climb / 2m) + (coins * Math.Max(0m, price - Strike - climb));
    }

    /// <summary>What the option has cost so far: its payoff less what the ticket really has.</summary>
    public decimal Premium(decimal price) => Payoff(price) - Cash - (Coins * price);

    /// <summary>The fee for selling everything, at the rate its last trade paid.</summary>
    public decimal CostOfLeaving(decimal price) => Coins * price * _feeRate;

    /// <summary>Whether the price has moved a step since the holding was last put right.</summary>
    public bool IsDue(decimal price) => (price - _hedgedAt) * (price - _hedgedAt) >= _stepSquared;

    /// <summary>Records that the holding is what the payoff calls for at this price.</summary>
    public void Hedged(decimal price) => _hedgedAt = price;

    public void Bought(decimal coins, decimal price, decimal fee)
    {
        Coins += coins;
        Cash -= (coins * price) + fee;
        _feeRate = fee / (coins * price);
    }

    public void Sold(decimal coins, decimal price, decimal fee)
    {
        Coins -= coins;
        Cash += (coins * price) - fee;
        _feeRate = fee / (coins * price);
    }
}
