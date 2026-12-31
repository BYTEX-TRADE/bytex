using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Microsoft.Extensions.Logging;

namespace ExitPilot;

/// <content>Deposits, transfers, failed exchanges and the books.</content>
public sealed partial class ExitPilotStrategy
{
    /// <summary>Smaller corrections of a deposit are not worth a transfer. Share of the short.</summary>
    private const decimal SmallestTransfer = 0.002m;

    /// <summary>Buying back and selling again takes at most this share of the last candle's volume in one minute.</summary>
    private const decimal ResetVolume = 0.04m;

    /// <summary>So much more than needed is realised, because the price moves on before the transfer is sent. Share of the short.</summary>
    private const decimal ResetReserve = 0.01m;

    /// <summary>The largest difference between these books and Bytex's accounts, from rounding.</summary>
    private const decimal Tolerance = 0.01m;

    // ----- What the accounts say -----

    private Instrument Market(string venue) =>
        Cache.Instrument(new MarketKey(new Symbol("ETHUSDT"), new Venue(venue)))
        ?? throw new InvalidOperationException($"The catalog has no ETHUSDT for {venue}.");

    private decimal Balance(string account) => Cache.AccountForVenue(new Venue(account))?.BalanceTotal(Currencies.USDT)?.Amount ?? 0m;

    private Position? Short(ExchangeAccount exchange) => Cache.PositionsOpen(marketKey: exchange.Market.Id).SingleOrDefault();

    private decimal Quantity(ExchangeAccount exchange) => Short(exchange)?.Quantity.Value ?? 0m;

    /// <summary>Gain of the open short that is not realised yet.</summary>
    private decimal OpenGain(ExchangeAccount exchange) =>
        Short(exchange) is { } position ? position.Quantity.Value * (position.AvgPxOpen - exchange.Last) : 0m;

    private decimal Equity(ExchangeAccount exchange) => Balance(exchange.Name) + OpenGain(exchange);

    /// <summary>The short that all exits together need on this exchange.</summary>
    private decimal Wanted(ExchangeAccount exchange) => Live.Sum(e => e.Wanted(exchange.Index, Config.Eth));

    /// <summary>The money on an exchange without what is about to leave it. Two exits can finish in the same minute, and only one pays the way home.</summary>
    private decimal Remaining(ExchangeAccount exchange) =>
        Balance(exchange.Name) - _desk.Unsettled.Where(t => t.From == exchange.Name && t.Booked.Count == 0).Sum(t => t.Amount + _desk.TransferFee);

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.ToZero);

    // ----- Transfers -----

    private Transfer Send(ExchangeAccount exchange, decimal amount, UnixNanos now, string purpose)
    {
        _home -= amount + _desk.TransferFee;
        _lowestHome = Math.Min(_lowestHome, _home);
        return _desk.Send(Markets.Wallet, exchange.Name, amount, now, purpose);
    }

    private bool SendHome(ExchangeAccount exchange, decimal amount, UnixNanos now, string purpose)
    {
        amount = Cents(amount);
        if (amount <= _desk.TransferFee)
        {
            return false;
        }

        _returning.Add(_desk.Send(exchange.Name, Markets.Wallet, amount, now, purpose));
        return true;
    }

    private void TakeReturns()
    {
        _home += _returning.Where(t => t.Arrived).Sum(t => t.Amount);
        _returning.RemoveAll(t => !t.Open);
    }

    /// <summary>Every hour: exchanges with too little money get more, exchanges with too much give some back.</summary>
    private void CheckDeposits(UnixNanos now)
    {
        List<(ExchangeAccount Exchange, decimal Amount)> needs = [];
        foreach (ExchangeAccount exchange in Working.Where(e => !e.Stopped && !e.TakeBack && !_desk.OpenTransfers(e.Name).Any()))
        {
            decimal value = Wanted(exchange) * exchange.Last;
            decimal equity = Equity(exchange);
            if (value == 0m)
            {
                if (Short(exchange) is null && SendHome(exchange, equity - _desk.TransferFee, now, "nothing left to cover"))
                {
                    DivideTransferFee(exchange);
                }
            }
            else if (equity < Config.LowDeposit * value)
            {
                needs.Add((exchange, (Config.Deposit * value) - equity));
            }
            else if (equity > Config.HighDeposit * value)
            {
                exchange.TakeBack = true;
            }
        }

        if (needs.Count == 0)
        {
            return;
        }

        // When the cash doesn't cover everything, each exchange gets the same part of what it needs.
        decimal available = _home - (needs.Count * _desk.TransferFee);
        decimal total = needs.Sum(n => n.Amount);
        decimal part = total <= available ? 1m : Math.Max(0m, available) / total;
        foreach ((ExchangeAccount exchange, decimal amount) in needs)
        {
            decimal sent = Cents(amount * part);
            if (sent > SmallestTransfer * Wanted(exchange) * exchange.Last)
            {
                DivideTransferFee(exchange);
                Send(exchange, sent, now, "more money for the short");
            }
        }
    }

    /// <summary>
    /// Takes the surplus home. Exchanges pay out only realised gains, so if too little realised money would stay there,
    /// a part of the short is bought back and sold again at the same opening price first.
    /// </summary>
    private void TakeBack(ExchangeAccount exchange, UnixNanos now)
    {
        if (exchange.Gap != 0m && !exchange.Resetting)
        {
            CloseGap(exchange);
            return;
        }

        if (!exchange.TakeBack || exchange.Stopped || exchange.Resetting || _desk.OpenTransfers(exchange.Name).Any())
        {
            return;
        }

        decimal value = Wanted(exchange) * exchange.Last;
        decimal surplus = Equity(exchange) - (Config.Deposit * value) - _desk.TransferFee;
        if (value == 0m || surplus <= SmallestTransfer * value)
        {
            exchange.TakeBack = false;
            return;
        }

        decimal missing = (Config.RealisedShare * value) - (Balance(exchange.Name) - surplus - _desk.TransferFee);
        if (missing <= 0m)
        {
            exchange.TakeBack = false;
            if (SendHome(exchange, surplus, now, "surplus of the short"))
            {
                DivideTransferFee(exchange);
            }
        }
        else if (Short(exchange) is { } position && position.AvgPxOpen > exchange.Last && exchange.Volume > 0m)
        {
            decimal step = exchange.Market.SizeIncrement.Value;
            decimal gain = missing + (ResetReserve * value);
            decimal quantity = Math.Min(gain / (position.AvgPxOpen - exchange.Last), Math.Min(ResetVolume * exchange.Volume, position.Quantity.Value));
            quantity = Math.Ceiling(quantity / step) * step;
            exchange.ResetBuy = SubmitReset(exchange, Purpose.ResetBuy, Math.Min(quantity, position.Quantity.Value));
            exchange.ResetSell = SubmitReset(exchange, Purpose.ResetSell, Math.Min(quantity, position.Quantity.Value));
        }
    }

    // One of the two orders was filled only in part. The rest follows in the next minute.
    private void CloseGap(ExchangeAccount exchange)
    {
        if (exchange.Gap > 0m)
        {
            exchange.ResetSell = SubmitReset(exchange, Purpose.ResetSell, exchange.Gap);
        }
        else
        {
            exchange.ResetBuy = SubmitReset(exchange, Purpose.ResetBuy, -exchange.Gap);
        }
    }

    private Order SubmitReset(ExchangeAccount exchange, Purpose purpose, decimal quantity) => Submit(purpose, null, exchange, id =>
        OrderFactory.MarketToLimit(
            exchange.Market.Id, purpose == Purpose.ResetBuy ? OrderSide.Buy : OrderSide.Sell, exchange.Market.MakeQuantity(quantity),
            TimeInForce.AtTheOpen, reduceOnly: purpose == Purpose.ResetBuy, clientOrderId: id));

    private void Reset(ExchangeAccount exchange, decimal bought, decimal price, decimal fee)
    {
        exchange.Gap += bought;
        exchange.GapCash -= bought * price;
        Divide(exchange, fee, (part, amount) => part.Fees += amount);
        if (exchange.Gap == 0m)
        {
            Divide(exchange, exchange.GapCash, (part, amount) => part.Gain += amount);
            exchange.GapCash = 0m;
        }
    }

    // ----- Shared costs and gains -----

    /// <summary>Everybody with a short on the exchange gets the share that belongs to its size.</summary>
    private IReadOnlyList<(Exit Exit, decimal Share)> Owners(ExchangeAccount exchange)
    {
        List<Exit> owners = [.. Live.Where(e => e.Parts[exchange.Index].Held > 0m)];
        Func<Exit, decimal> size = e => e.Parts[exchange.Index].Held;
        if (owners.Count == 0)
        {
            owners = [.. Live.Where(e => e.Wanted(exchange.Index, Config.Eth) > 0m)];
            size = e => e.Wanted(exchange.Index, Config.Eth);
        }

        if (owners.Count == 0)
        {
            owners = [.. Live];
            size = _ => 1m;
        }

        decimal total = owners.Sum(size);
        return [.. owners.Select(e => (e, size(e) / total))];
    }

    private void Divide(ExchangeAccount exchange, decimal amount, Action<Part, decimal> add)
    {
        foreach ((Exit exit, decimal share) in Owners(exchange))
        {
            add(exit.Parts[exchange.Index], amount * share);
        }
    }

    private void DivideTransferFee(ExchangeAccount exchange)
    {
        if (exchange.WayHomePaid)
        {
            exchange.WayHomePaid = false;
            return;
        }

        IReadOnlyList<(Exit Exit, decimal Share)> owners = Owners(exchange);
        Unclaimed += owners.Count == 0 ? _desk.TransferFee : 0m;
        foreach ((Exit exit, decimal share) in owners)
        {
            exit.Transfers += _desk.TransferFee * share;
        }
    }

    /// <summary>The stop order was hit: every exit loses the same part of its short on this exchange.</summary>
    private void CloseForAll(ExchangeAccount exchange, decimal quantity, decimal price, decimal fee)
    {
        if (!exchange.Stopped)
        {
            exchange.Stopped = true;
            foreach (Exit exit in Live.Where(e => e.Parts[exchange.Index].Held > 0m))
            {
                exit.Stops++;
            }
        }

        Divide(exchange, fee, (part, amount) => part.Fees += amount);
        List<Part> parts = [.. Live.Select(e => e.Parts[exchange.Index]).Where(p => p.Held > 0m)];
        decimal held = parts.Sum(p => p.Held);
        decimal left = quantity;
        for (int i = 0; i < parts.Count; i++)
        {
            decimal closed = quantity == held ? parts[i].Held : i == parts.Count - 1 ? left : quantity * parts[i].Held / held;
            parts[i].Close(closed, price);
            left -= closed;
        }
    }

    // ----- Failed exchanges -----

    private bool HasFailed(ExchangeAccount exchange, UnixNanos now) =>
        !_desk.Answers(exchange.Name, now)
        || _desk.WithdrawalsPaused(exchange.Name, now)
        || _returning.Exists(t => t.From == exchange.Name && t.Open && t.Due + Overdue < now);

    /// <summary>Writes off everything on a failed exchange and lets the others cover its part.</summary>
    private void Leave(ExchangeAccount exchange, UnixNanos now)
    {
        decimal last = exchange.Last;
        exchange.Owners = Owners(exchange);
        exchange.Failed = true;
        decimal lost = Equity(exchange);
        lost += _desk.WriteOff(exchange.Name, lost);

        Unclaimed += exchange.Owners.Count == 0 ? lost : 0m;

        // A gap between buying back and selling again belongs to the short too.
        Divide(exchange, exchange.GapCash + (exchange.Gap * last), (part, amount) => part.Gain += amount);
        foreach ((Exit exit, decimal share) in exchange.Owners)
        {
            Part part = exit.Parts[exchange.Index];
            part.Close(part.Held, last);
            exit.Lost += lost * share;
        }

        List<ExchangeAccount> working = [.. Working];
        foreach (Exit exit in Live.Where(e => e.Parts[exchange.Index].Share > 0m))
        {
            if (working.Count == 0)
            {
                exit.Ended ??= now;
            }

            decimal moved = exit.Parts[exchange.Index].Share;
            exit.Parts[exchange.Index].Share = 0m;
            foreach ((ExchangeAccount other, decimal share) in Split(moved, working))
            {
                exit.Parts[other.Index].Share += share;
            }
        }

        _checkNow = true;
        Log.LogWarning("{Exchange} has failed. {Lost:0.00} USDT are written off, {Count} others take over its part", exchange.Name, lost, working.Count);
    }

    /// <summary>The failed exchange closes what was open there. Its fee and a price difference are lost too.</summary>
    private void ClosedByExchange(ExchangeAccount exchange, decimal quantity, decimal price, decimal fee)
    {
        decimal lost = fee + (quantity * (price - exchange.Last));
        Unclaimed += exchange.Owners.Count == 0 ? lost : 0m;
        foreach ((Exit exit, decimal share) in exchange.Owners)
        {
            exit.Lost += lost * share;
        }
    }

    // ----- Shares -----

    private static void SetShares(Exit exit, decimal eth, IReadOnlyList<ExchangeAccount> working)
    {
        foreach (Part part in exit.Parts)
        {
            part.Share = 0m;
        }

        foreach ((ExchangeAccount exchange, decimal share) in Split(eth, working))
        {
            exit.Parts[exchange.Index].Share = share;
        }
    }

    /// <summary>Equal parts in steps of 0.001 ETH. The first exchanges get the thousandths that are left over.</summary>
    private static IEnumerable<(ExchangeAccount Exchange, decimal Share)> Split(decimal eth, IReadOnlyList<ExchangeAccount> working)
    {
        decimal left = eth;
        for (int i = 0; i < working.Count; i++)
        {
            decimal share = Math.Round(left / (working.Count - i), 3, MidpointRounding.ToPositiveInfinity);
            left -= share;
            yield return (working[i], share);
        }
    }

    // ----- Books -----

    /// <summary>Compares these books with Bytex's accounts every minute. The run stops when they differ.</summary>
    private void CheckBooks()
    {
        decimal underway = _desk.Unsettled.Where(t => t.From == Markets.Wallet && t.Booked.Count == 0).Sum(t => t.Amount + _desk.TransferFee);
        decimal wallet = _reserve + _home + _setAside + underway;
        if (Math.Abs(wallet - Balance(Markets.Wallet)) > Tolerance)
        {
            throw new InvalidOperationException($"The wallet holds {Balance(Markets.Wallet)}, but the books say {wallet}.");
        }

        foreach (ExchangeAccount exchange in Working)
        {
            decimal held = Live.Sum(e => e.Parts[exchange.Index].Held) - exchange.Gap;
            if (Math.Abs(held - Quantity(exchange)) > Tolerance / 1000m)
            {
                throw new InvalidOperationException($"{exchange.Name} has a short of {Quantity(exchange)} ETH, but the books say {held}.");
            }
        }
    }
}
