using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace ExitPilot;

/// <summary>
/// Protects the price of ETH that leaves Ethereum's staking. Picks the validator that should be paid first, promises today's price
/// and holds it with an equal short on three exchanges until Ethereum has really paid.
/// All decisions are made when a minute has ended. Orders then fill at the opening price of the next minute.
/// </summary>
public sealed partial class ExitPilotStrategy : Strategy<ExitPilotConfig>
{
    private const long SecondsPerMinute = 60;
    private const long SecondsPerHour = 3600;

    /// <summary>A withdrawal this much later than promised is missing, and the exchange counts as failed.</summary>
    private static readonly TimeSpan Overdue = TimeSpan.FromMinutes(5);

    private readonly List<Exit> _exits = [];
    private readonly List<Receipt> _receipts = [];
    private readonly List<ExchangeAccount> _exchanges = [];
    private readonly List<Transfer> _returning = [];
    private readonly Dictionary<ClientOrderId, (Purpose Purpose, Exit? Exit, ExchangeAccount? Exchange)> _orders = [];
    private IReadOnlyList<LineReading> _line = [];
    private Desk _desk = new();
    private Instrument _spot = Markets.Spot();
    private decimal _reserve;
    private decimal _home;
    private decimal _setAside;
    private decimal _lowestHome;
    private bool _checkNow;
    private int _orderNumber;

    public ExitPilotStrategy(ExitPilotConfig config)
        : base(config)
    {
    }

    /// <summary>One receipt for every exit that is finished, was refused or is still open at the end.</summary>
    public IReadOnlyList<Receipt> Receipts => _receipts;

    /// <summary>The least cash that was ever left at home.</summary>
    public decimal LowestCash => _lowestHome;

    /// <summary>Transfer fees and losses at a time when no exit was waiting. They belong to the wallet, not to a receipt.</summary>
    public decimal Unclaimed { get; private set; }

    private IEnumerable<Exit> Live => _exits.Where(e => e.Live);

    private IEnumerable<ExchangeAccount> Working => _exchanges.Where(e => !e.Failed);

    protected override void OnStart()
    {
        _desk = Desk.Join(Config.Desk);
        _desk.Start();
        _line = Lists.ReadLine(Config.PayoutLine);
        _spot = Market(Markets.Wallet);
        _exchanges.AddRange(Markets.Exchanges.Select((name, i) => new ExchangeAccount(i, Market(name))));
        _exits.AddRange(Lists.ReadExits(Config.Exits)
            .GroupBy(e => e.Day)
            .Select(g => new Exit(g.Key, g.First().Asked, [.. g.Select(e => (e.Validator, e.Unlock))], _exchanges.Count))
            .OrderBy(e => e.Asked));

        _home = Config.Cash;
        _lowestHome = _home;
        _reserve = Balance(Markets.Wallet) - Config.Cash;
        if (_reserve < 0m)
        {
            throw new InvalidOperationException("The wallet holds less than the cash that the settings name.");
        }

        foreach (Exit exit in _exits)
        {
            SetTimeAlert($"exit-{exit.Day}", UnixNanos.FromSeconds(exit.Asked), _ => Promise(exit));
        }

        SubscribeBars(Markets.Minutes(_spot.Id));
        foreach (ExchangeAccount exchange in _exchanges)
        {
            SubscribeBars(Markets.Minutes(exchange.Market.Id));
            SubscribeFundingRates(exchange.Market.Id);
        }
    }

    protected override void OnStop()
    {
        foreach (Exit exit in _exits.Where(e => e.State is ExitState.Waiting or ExitState.Closing))
        {
            _receipts.Add(Write(exit, "still open"));
        }

        if (Config.Receipts is { } path)
        {
            Lists.Write(path, Receipt.Header, _receipts.OrderBy(r => r.Asked).Select(r => r.ToCsv()));
        }

        Log.LogInformation(
            "{Receipts} receipts. Promised {Promised:0.00}, delivered {Delivered:0.00}. Least cash at home {Cash:0.00}, costs without a receipt {Unclaimed:0.00}",
            _receipts.Count, _receipts.Sum(r => r.Promised), _receipts.Sum(r => r.Delivered), _lowestHome, Unclaimed);
    }

    protected override void OnBar(Bar bar)
    {
        if (_exchanges.Find(e => e.Market.Id == bar.CandleSeries.MarketKey) is not { } exchange)
        {
            return;
        }

        exchange.Last = bar.Close.Value;
        exchange.Volume = bar.Volume.Value;
        if (exchange.Index == _exchanges.Count - 1)
        {
            // The candles of all markets have arrived.
            EndOfMinute(bar.EventTime);
        }
    }

    /// <summary>The account already holds the payment. Every exit gets the share that belongs to its short.</summary>
    protected override void OnFundingRate(FundingRateUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        ExchangeAccount exchange = _exchanges.Single(e => e.Market.Id == update.MarketKey);
        if (!exchange.Failed && Short(exchange) is { } position)
        {
            Money payment = new(position.Quantity.Value * exchange.Last * update.Rate, Currencies.USDT);
            Divide(exchange, payment.Amount, (part, amount) => part.Funding += amount);
        }
    }

    private void EndOfMinute(UnixNanos now)
    {
        TakePayments(now);
        TakeReturns();
        foreach (ExchangeAccount exchange in Working.ToList())
        {
            if (HasFailed(exchange, now))
            {
                Leave(exchange, now);
            }
        }

        foreach (Exit exit in _exits.Where(e => e.State == ExitState.Listed && Arrival(e) <= now + _desk.TransferTime))
        {
            Plan(exit, now);
        }

        foreach (Exit exit in Live.Where(e => e.State == ExitState.Waiting && e.Payout is { } paid && UnixNanos.FromSeconds(paid.Time) + Config.SaleDelay < now))
        {
            exit.State = ExitState.Closing;
        }

        foreach (ExchangeAccount exchange in Working)
        {
            FollowStop(exchange, now);
        }

        foreach (Exit exit in Live.ToList())
        {
            Align(exit);
        }

        foreach (Exit exit in Live.Where(IsClosed).ToList())
        {
            Finish(exit, now);
        }

        if (_checkNow || now.ToSeconds() % SecondsPerHour == 0)
        {
            _checkNow = false;
            CheckDeposits(now);
        }

        foreach (ExchangeAccount exchange in Working)
        {
            TakeBack(exchange, now);
            MoveStop(exchange);
        }

        CheckBooks();
    }

    // ----- Plan, promise, receipt -----

    // The deposits must be there in the full minute before the exit.
    private static UnixNanos Arrival(Exit exit) => UnixNanos.FromSeconds(exit.Asked / SecondsPerMinute * SecondsPerMinute);

    /// <summary>The owner chooses the moment of the exit. The deposits for its short are sent early enough to be there.</summary>
    private void Plan(Exit exit, UnixNanos now)
    {
        List<ExchangeAccount> working = [.. Working];
        SetShares(exit, Config.Eth, working);
        List<(ExchangeAccount Exchange, decimal Amount)> deposits =
            [.. working.Select(e => (e, Cents(Config.Deposit * exit.Parts[e.Index].Share * e.Last)))];
        if (working.Count == 0 || deposits.Sum(d => d.Amount + _desk.TransferFee) > _home)
        {
            Refuse(exit, "not enough cash for the deposits");
            return;
        }

        exit.State = ExitState.Planned;
        foreach ((ExchangeAccount exchange, decimal amount) in deposits)
        {
            Send(exchange, amount, now, $"exit of {exit.Day}, deposit");
            exit.Transfers += _desk.TransferFee;
        }
    }

    /// <summary>The exit is accepted. Picks the validator and records the last price as the promise.</summary>
    private void Promise(Exit exit)
    {
        if (exit.State != ExitState.Planned)
        {
            return;
        }

        exit.Pick = new PayoutLine(_line, exit.Asked).Choose(exit.Validators);
        Submit(Purpose.Entry, exit, null, id => OrderFactory.MarketToLimit(_spot.Id, OrderSide.Buy, _spot.MakeQuantity(Config.Eth), clientOrderId: id));
    }

    private void Refuse(Exit exit, string reason)
    {
        exit.State = ExitState.Refused;
        SetShares(exit, 0m, _exchanges);
        _receipts.Add(Write(exit, $"no promise: {reason}"));
        Log.LogWarning("Exit of {Day}: no promise, {Reason}", exit.Day, reason);
    }

    private bool IsClosed(Exit exit) =>
        exit.State == ExitState.Closing && exit.EthLeft == 0m && exit.Parts.All(p => p.Held == 0m && p.Order is not { IsClosed: false });

    private void Finish(Exit exit, UnixNanos now)
    {
        exit.State = ExitState.Finished;
        foreach (ExchangeAccount exchange in Working.Where(e => Wanted(e) == 0m && Short(e) is null && !e.WayHomePaid && Remaining(e) > 2m * _desk.TransferFee))
        {
            // Nobody is left on this exchange, so its money goes home and the last one pays for the trip.
            // While another transfer is under way, the trip has to wait.
            exit.Transfers += _desk.TransferFee;
            exchange.WayHomePaid = _desk.OpenTransfers(exchange.Name).Any()
                || !SendHome(exchange, Remaining(exchange) - _desk.TransferFee, now, $"exit of {exit.Day}, way home");
        }

        Receipt receipt = Write(exit, exit.Ended is { } ended ? $"ended {Lists.Utc(ended.ToSeconds())}" : Receipt.Kept);
        _receipts.Add(receipt);
        _home -= receipt.Delivered;
        _setAside += receipt.Delivered;
        Log.LogInformation(
            "Validator {Validator}: promised {Promised:0.00}, delivered {Delivered:0.00}, {Percent:0.00}%",
            receipt.Validator, receipt.Promised, receipt.Delivered, receipt.Percent);
    }

    private static Receipt Write(Exit exit, string protection)
    {
        Pick pick = exit.Pick ?? new Pick(exit.Validators[0].Validator, exit.Validators[0].Unlock, 0);
        return new Receipt(
            exit.Day, pick.Validator, exit.Asked, exit.Price, exit.Promised, pick.Unlock, pick.Expected,
            PayoutLine.Margin(exit.Asked, pick.Unlock), exit.Payout?.Time, exit.Sold?.ToSeconds(), exit.Sale, exit.SaleFee,
            exit.Parts.Sum(p => p.Gain), exit.Parts.Sum(p => p.Funding), exit.Parts.Sum(p => p.Fees), exit.Transfers, exit.Lost, protection);
    }

    private void TakePayments(UnixNanos now)
    {
        while (_desk.NextPayment() is { } payment)
        {
            Exit exit = _exits.Single(e => e.State == ExitState.Waiting && e.Pick?.Validator == payment.Validator);
            if (PayoutLock.IsPayout(payment, exit.Pick!.Unlock))
            {
                exit.Payout = payment;

                // A validator that was penalised comes back with less than 32 ETH. The market trades steps of 0.0001 ETH.
                exit.EthLeft = Math.Round(Math.Min(Config.Eth, payment.Eth), _spot.SizePrecision, MidpointRounding.ToZero);
            }
            else
            {
                Log.LogInformation("Validator {Validator}: {Eth} ETH is a reward, not the payout. The short stays open, {Now}", payment.Validator, payment.Eth, now);
            }
        }
    }

    // ----- Shorts -----

    /// <summary>Brings the short of one exit to the size that it needs now, and sells its ETH when it was paid.</summary>
    private void Align(Exit exit)
    {
        if (exit.State == ExitState.Planned)
        {
            return;
        }

        if (exit.State == ExitState.Closing && exit.EthLeft > 0m && exit.SaleOrder is not { IsClosed: false })
        {
            exit.SoldInParts = exit.SaleOrder is not null;
            exit.SaleOrder = Submit(Purpose.Sale, exit, null, id =>
                OrderFactory.MarketToLimit(_spot.Id, OrderSide.Sell, _spot.MakeQuantity(exit.EthLeft), TimeInForce.AtTheOpen, clientOrderId: id));
        }

        foreach (ExchangeAccount exchange in Working.Where(e => !e.Stopped))
        {
            Part part = exit.Parts[exchange.Index];
            decimal missing = exit.Wanted(exchange.Index, Config.Eth) - part.Held;
            if (missing == 0m || part.Order is { IsClosed: false })
            {
                continue;
            }

            if (missing < 0m)
            {
                part.Order = Submit(Purpose.Cover, exit, exchange, id =>
                    OrderFactory.MarketToLimit(exchange.Market.Id, OrderSide.Buy, exchange.Market.MakeQuantity(-missing), TimeInForce.AtTheOpen, reduceOnly: true, clientOrderId: id));
            }
            else if (exchange.Refill is not { Open: true } && CanCarry(exchange, missing))
            {
                part.Order = Submit(Purpose.Short, exit, exchange, id =>
                    OrderFactory.MarketToLimit(exchange.Market.Id, OrderSide.Sell, exchange.Market.MakeQuantity(missing), TimeInForce.AtTheOpen, clientOrderId: id));
            }
            else
            {
                _checkNow = true;
            }
        }
    }

    private bool CanCarry(ExchangeAccount exchange, decimal more) =>
        Equity(exchange) >= Config.OpeningShare * (Quantity(exchange) + more) * exchange.Last;

    /// <summary>After the stop order was hit: closes what is left, then sends new money. Without cash the protection on this exchange ends.</summary>
    private void FollowStop(ExchangeAccount exchange, UnixNanos now)
    {
        if (!exchange.Stopped || exchange.Rest is { IsClosed: false })
        {
            return;
        }

        decimal left = Quantity(exchange);
        if (left > 0m)
        {
            exchange.Rest = Submit(Purpose.Rest, null, exchange, id =>
                OrderFactory.MarketToLimit(exchange.Market.Id, OrderSide.Buy, exchange.Market.MakeQuantity(left), TimeInForce.AtTheOpen, reduceOnly: true, clientOrderId: id));
            return;
        }

        exchange.Stopped = false;
        exchange.TakeBack = false;
        decimal wanted = Wanted(exchange);
        decimal amount = Cents((Config.Deposit * wanted * exchange.Last) - Balance(exchange.Name));
        if (wanted == 0m || amount <= 0m)
        {
            return;
        }

        if (amount + _desk.TransferFee <= _home)
        {
            DivideTransferFee(exchange);
            exchange.Refill = Send(exchange, amount, now, "new deposit after a stop");
            return;
        }

        foreach (Exit exit in Live.Where(e => e.Wanted(exchange.Index, Config.Eth) > 0m))
        {
            exit.Parts[exchange.Index].Share = 0m;
            exit.Ended ??= now;
        }

        Log.LogWarning("{Exchange}: the stop order was hit and there is no cash for a new deposit. The protection there has ended", exchange.Name);
    }

    /// <summary>The stop order rests where only a small share of the short is left, long before the exchange would close it.</summary>
    private void MoveStop(ExchangeAccount exchange)
    {
        bool resting = exchange.Stop is { IsClosed: false };
        if (Short(exchange) is not { } position)
        {
            if (resting)
            {
                CancelOrder(exchange.Stop!);
            }

            return;
        }

        if (exchange.Stopped)
        {
            return;
        }

        decimal quantity = position.Quantity.Value;
        decimal trigger = (Balance(exchange.Name) + (quantity * position.AvgPxOpen)) / ((1m + Config.StopShare) * quantity);
        Price price = new(Math.Round(trigger, exchange.Market.PricePrecision, MidpointRounding.ToZero), exchange.Market.PricePrecision);
        if (!resting)
        {
            exchange.Stop = Submit(Purpose.Stop, null, exchange, id =>
                OrderFactory.StopMarket(exchange.Market.Id, OrderSide.Buy, position.Quantity, price, reduceOnly: true, clientOrderId: id));
        }
        else if (exchange.Stop!.Quantity.Value - exchange.Stop.FilledQuantity.Value != quantity || exchange.Stop.TriggerPrice?.Value != price.Value)
        {
            ModifyOrder(exchange.Stop, position.Quantity, triggerPrice: price);
        }
    }

    // ----- Orders -----

    private Order Submit(Purpose purpose, Exit? exit, ExchangeAccount? exchange, Func<ClientOrderId, Order> create)
    {
        // The name says what the order is for, so that the receipts can be recalculated from Bytex's own report files.
        string owner = exit is null ? "ALL" : exit.Pick!.Validator.ToString(CultureInfo.InvariantCulture);
        string place = exchange is null ? "WALLET" : exchange.Name;
        ClientOrderId id = new(string.Create(CultureInfo.InvariantCulture, $"{owner}-{purpose.ToString().ToUpperInvariant()}-{place}-{++_orderNumber}"));
        _orders.Add(id, (purpose, exit, exchange));
        Order order = create(id);
        SubmitOrder(order);
        return order;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        decimal quantity = e.LastQty.Value;
        decimal price = e.LastPx.Value;
        decimal fee = e.Commission.Amount;
        if (!_orders.TryGetValue(e.ClientOrderId, out (Purpose Purpose, Exit? Exit, ExchangeAccount? Exchange) order))
        {
            ClosedByExchange(_exchanges.Single(x => x.Market.Id == e.MarketKey), quantity, price, fee);
            return;
        }

        switch (order.Purpose)
        {
            case Purpose.Entry:
                order.Exit!.Price = price;
                order.Exit.Promised += quantity * price;
                order.Exit.State = ExitState.Waiting;
                _reserve -= quantity * price;
                _desk.HandOver(order.Exit.Pick!.Validator, order.Exit.Pick.Unlock, quantity, fee);
                break;
            case Purpose.Sale:
                order.Exit!.EthLeft -= quantity;
                order.Exit.Sale += quantity * price;
                order.Exit.SaleFee += fee;
                order.Exit.Sold = e.EventTime;
                _home += (quantity * price) - fee;
                break;
            case Purpose.Short:
                order.Exit!.Parts[order.Exchange!.Index].Open(quantity, price);
                order.Exit.Parts[order.Exchange.Index].Fees += fee;
                break;
            case Purpose.Cover:
                order.Exit!.Parts[order.Exchange!.Index].Close(quantity, price);
                order.Exit.Parts[order.Exchange.Index].Fees += fee;
                break;
            case Purpose.Stop:
            case Purpose.Rest:
                CloseForAll(order.Exchange!, quantity, price, fee);
                break;
            case Purpose.ResetBuy:
            case Purpose.ResetSell:
                Reset(order.Exchange!, e.IsBuy ? quantity : -quantity, price, fee);
                break;
            default:
                throw new InvalidOperationException($"Unknown purpose {order.Purpose}.");
        }
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        ArgumentNullException.ThrowIfNull(e);
        NotAccepted(e.ClientOrderId, e.Reason);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        ArgumentNullException.ThrowIfNull(e);
        NotAccepted(e.ClientOrderId, e.Reason);
    }

    // Everything except the book entry is tried again when the next minute has ended.
    private void NotAccepted(ClientOrderId id, string reason)
    {
        Log.LogWarning("Order {Order} was not accepted: {Reason}", id, reason);
        if (_orders.TryGetValue(id, out (Purpose Purpose, Exit? Exit, ExchangeAccount? Exchange) order) && order.Purpose == Purpose.Entry)
        {
            Refuse(order.Exit!, "the book entry was not accepted");
        }
    }
}
