using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace ExitPilot;

internal enum ExitState
{
    /// <summary>On the list, nothing has happened yet.</summary>
    Listed,

    /// <summary>The deposits for its short are on their way.</summary>
    Planned,

    /// <summary>In Ethereum's queue, with a promise.</summary>
    Waiting,

    /// <summary>Paid. ETH and short are being closed.</summary>
    Closing,

    /// <summary>The receipt is written.</summary>
    Finished,

    /// <summary>No promise was given.</summary>
    Refused,
}

internal enum Purpose
{
    Entry,
    Sale,
    Short,
    Cover,
    Stop,
    Rest,
    ResetBuy,
    ResetSell,
}

/// <summary>What one exit has on one exchange.</summary>
internal sealed class Part
{
    /// <summary>The part of the ETH that this exchange covers.</summary>
    public decimal Share { get; set; }

    /// <summary>Short that is open now.</summary>
    public decimal Held { get; private set; }

    /// <summary>What the open short was sold for.</summary>
    public decimal Value { get; private set; }

    public decimal Gain { get; set; }

    public decimal Funding { get; set; }

    public decimal Fees { get; set; }

    public Order? Order { get; set; }

    public void Open(decimal quantity, decimal price)
    {
        Held += quantity;
        Value += quantity * price;
    }

    public void Close(decimal quantity, decimal price)
    {
        decimal soldFor = quantity == Held ? Value : Value * quantity / Held;
        Gain += soldFor - (quantity * price);
        Value -= soldFor;
        Held -= quantity;
    }
}

/// <summary>One exit, from the plan to the receipt.</summary>
internal sealed class Exit(string day, long asked, IReadOnlyList<(int Validator, long Unlock)> validators, int exchanges)
{
    public string Day { get; } = day;

    public long Asked { get; } = asked;

    public IReadOnlyList<(int Validator, long Unlock)> Validators { get; } = validators;

    public IReadOnlyList<Part> Parts { get; } = [.. Enumerable.Range(0, exchanges).Select(_ => new Part())];

    public ExitState State { get; set; }

    public Pick? Pick { get; set; }

    public decimal Price { get; set; }

    public decimal Promised { get; set; }

    public Payment? Payout { get; set; }

    public decimal EthLeft { get; set; }

    public decimal Sale { get; set; }

    public decimal SaleFee { get; set; }

    public UnixNanos? Sold { get; set; }

    public Order? SaleOrder { get; set; }

    /// <summary>True once a sale was tried and did not go through completely.</summary>
    public bool SoldInParts { get; set; }

    public decimal Transfers { get; set; }

    public decimal Lost { get; set; }

    public int Stops { get; set; }

    /// <summary>When a part of the protection ended before the payout.</summary>
    public UnixNanos? Ended { get; set; }

    public bool Live => State is ExitState.Planned or ExitState.Waiting or ExitState.Closing;

    /// <summary>The short this exit needs on an exchange: its share of the ETH that is not sold yet.</summary>
    public decimal Wanted(int exchange, decimal eth) => State switch
    {
        ExitState.Planned or ExitState.Waiting => Parts[exchange].Share,

        // ETH and short are closed together. Whatever the sale leaves over is covered again in the next minute.
        ExitState.Closing when SoldInParts => Math.Round(Parts[exchange].Share * EthLeft / eth, 3, MidpointRounding.ToZero),
        _ => 0m,
    };
}

/// <summary>What the strategy knows about one exchange.</summary>
internal sealed class ExchangeAccount(int index, Instrument market)
{
    public int Index { get; } = index;

    public Instrument Market { get; } = market;

    public string Name { get; } = market.Venue.Value;

    public decimal Last { get; set; }

    public decimal Volume { get; set; }

    public bool Failed { get; set; }

    /// <summary>The stop order was hit. What is left closes, then new money is sent or the protection ends.</summary>
    public bool Stopped { get; set; }

    /// <summary>New deposit after a stop. Nothing opens before it has arrived.</summary>
    public Transfer? Refill { get; set; }

    /// <summary>Money is to be taken back.</summary>
    public bool TakeBack { get; set; }

    public Order? Stop { get; set; }

    public Order? Rest { get; set; }

    public Order? ResetBuy { get; set; }

    public Order? ResetSell { get; set; }

    /// <summary>ETH bought back to realise a gain and not sold again yet.</summary>
    public decimal Gap { get; set; }

    /// <summary>What buying back and selling again has brought in.</summary>
    public decimal GapCash { get; set; }

    /// <summary>The last exit has already paid for bringing the money home.</summary>
    public bool WayHomePaid { get; set; }

    /// <summary>Who had a short here when the exchange failed.</summary>
    public IReadOnlyList<(Exit Exit, decimal Share)> Owners { get; set; } = [];

    public bool Resetting => ResetBuy is { IsClosed: false } || ResetSell is { IsClosed: false };
}
