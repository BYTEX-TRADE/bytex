using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Portfolios;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace KeepYourKeys;

/// <summary>How a swap is spread over the exchanges. Only the first is the strategy; the rest are there to compare with.</summary>
public enum SwapMethod
{
    /// <summary>1%, then 2%, then 4%, each after the last one came home.</summary>
    Doubling = 1,

    /// <summary>One small test payment, then everything that is left.</summary>
    TestPayment = 2,

    /// <summary>Everything at once, split over the exchanges.</summary>
    SplitAtOnce = 3,

    /// <summary>All the money sits on the first exchange and never moves.</summary>
    OneExchange = 4,
}

public sealed record KeepYourKeysConfig : StrategyConfig
{
    /// <summary>The transfer desk named by the wallet and the exchanges in the same run.</summary>
    public required string Desk { get; init; }

    public required string Wallet { get; init; }

    /// <summary>One candle series per exchange. The strategy acts on the hour.</summary>
    public required IReadOnlyList<CandleSeries> Exchanges { get; init; }

    /// <summary>Daily closes from before the run, for the averages.</summary>
    public required string EarlierClosesPath { get; init; }

    /// <summary>Where to write one line per swap. Leave out for none.</summary>
    public string? ReceiptsPath { get; init; }

    public SwapMethod Method { get; init; } = SwapMethod.Doubling;

    public decimal FirstSlice { get; init; } = 0.01m;

    public decimal LargestSlice { get; init; } = 0.04m;

    public int TransferMinutes { get; init; } = 60;

    /// <summary>A slice is late this long after it was sent, or asked back, without moving on.</summary>
    public int LateAfterMinutes { get; init; } = 120;

    /// <summary>The exchange's fee as a fraction. It must equal the fee in the run's venue settings.</summary>
    public decimal FeeRate { get; init; } = 0.001m;

    /// <summary>A swap is finished when less than this share of the money is left to move.</summary>
    public decimal FinishedWithin { get; init; } = 0.0025m;
}

/// <summary>
/// Follows three slow trend rules with money that lives in the owner's own wallet. An exchange only ever holds one
/// small slice, and gets the next one after the last has come home.
/// </summary>
public sealed class KeepYourKeysStrategy : Strategy<KeepYourKeysConfig>
{
    /// <summary>Unspent dollars worth less than this stay on the exchange for its next slice.</summary>
    private const decimal _smallChange = 25m;

    private readonly TrendRules _trend = new();
    private readonly List<Receipt> _receipts = new();
    private readonly ExchangeGate[] _gates;
    private readonly Slice?[] _slices;
    private readonly Bar?[] _bars;
    private readonly Instrument[] _markets;
    private readonly Venue _wallet;
    private readonly TransferDesk _desk;
    private decimal _dollars;
    private decimal _bitcoin;
    private decimal _targetBitcoin;
    private int _votes;
    private bool _isSwapping;
    private Order? _lastOrder;

    public KeepYourKeysStrategy(KeepYourKeysConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _gates = config.Exchanges.Select(_ => new ExchangeGate(config.FirstSlice, config.LargestSlice)).ToArray();
        _slices = new Slice?[config.Exchanges.Count];
        _bars = new Bar?[config.Exchanges.Count];
        _markets = new Instrument[config.Exchanges.Count];
        _wallet = new Venue(config.Wallet);
        _desk = TransferDesk.Find(config.Desk);
    }

    protected override void OnStart()
    {
        for (int i = 0; i < _markets.Length; i++)
        {
            MarketKey key = Config.Exchanges[i].MarketKey;
            _markets[i] = Cache.Instrument(key) ?? throw new InvalidOperationException($"{key} is not in the catalog.");
        }

        _trend.Load(Config.EarlierClosesPath);
        Venue home = Config.Method == SwapMethod.OneExchange ? _markets[0].Venue : _wallet;
        _dollars = Balance(home, Currencies.USDT);
        _bitcoin = Balance(home, Bitcoin);
        foreach (CandleSeries series in Config.Exchanges)
        {
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        int exchange = IndexOf(bar.CandleSeries);
        _bars[exchange] = bar;
        TradeSlice(exchange, bar);
        if (_bars.All(b => b?.EventTime == bar.EventTime))
        {
            Step(bar.EventTime, bar.Close.Value);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.Commission.Currency != Currencies.USDT)
        {
            throw new InvalidOperationException($"Fees are expected in USDT, not {e.Commission.Currency}.");
        }

        decimal dollars = e.LastQty.Value * e.LastPx.Value;
        if (Config.Method == SwapMethod.OneExchange)
        {
            _bitcoin += e.IsBuy ? e.LastQty.Value : -e.LastQty.Value;
            _dollars += (e.IsBuy ? -dollars : dollars) - e.Commission.Amount;
            return;
        }

        Slice slice = _slices.First(s => s?.Order?.ClientOrderId == e.ClientOrderId)!;
        slice.FilledBitcoin += e.LastQty.Value;
        slice.FilledDollars += dollars;
        slice.Fee += e.Commission.Amount;
    }

    protected override void OnStop()
    {
        if (Config.ReceiptsPath is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllLines(path, _receipts.Select(r => r.ToString()).Prepend(Receipt.Header));
        }
    }

    /// <summary>Trades a slice once it has reached its exchange, then asks for everything back.</summary>
    private void TradeSlice(int exchange, Bar bar)
    {
        if (_slices[exchange] is not { } slice || slice.HomeTransfers.Count > 0)
        {
            return;
        }

        Instrument market = _markets[exchange];
        if (slice.Order is null)
        {
            if (!_desk.HasLanded(slice.OutTransfer))
            {
                return;
            }

            Quantity quantity = slice.IsBuy
                ? Affordable(market, bar, Balance(market.Venue, Currencies.USDT))
                : market.MakeQuantity(slice.Sent);
            do
            {
                slice.Order = OrderFactory.Market(market.Id, slice.IsBuy ? OrderSide.Buy : OrderSide.Sell, quantity);
                SubmitOrder(slice.Order);

                // Bytex counts positions per exchange. Bitcoin bought on one and sold on another looks like a short
                // there, and the next sale is trimmed to that size, so the rest is sold straight after.
                quantity = market.MakeQuantity(slice.IsBuy ? 0m : slice.Sent - slice.FilledBitcoin);
            }
            while (slice.Order.Status == OrderStatus.Filled && quantity.Value > 0m);
        }

        if (!slice.Order.IsClosed)
        {
            return;
        }

        if (slice.IsBuy)
        {
            decimal unspent = Cents(slice.Sent - slice.FilledDollars - slice.Fee);
            slice.HomeBitcoin = slice.FilledBitcoin;
            slice.HomeDollars = unspent >= _smallChange ? unspent : 0m;
        }
        else
        {
            slice.HomeBitcoin = market.MakeQuantity(slice.Sent).Value - slice.FilledBitcoin;
            slice.HomeDollars = Cents(slice.FilledDollars - slice.Fee);
        }

        slice.WaitingSince = bar.EventTime;
        UnixNanos due = bar.EventTime.Add(TimeSpan.FromMinutes(Config.TransferMinutes));
        foreach (Money amount in new[] { new Money(slice.HomeBitcoin, Bitcoin), new Money(slice.HomeDollars, Currencies.USDT) })
        {
            if (amount.IsPositive)
            {
                slice.HomeTransfers.Add(_desk.Send(market.Venue, _wallet, amount, slice.Dollars, bar.EventTime, due));
            }
        }
    }

    /// <summary>One decision on the hour: count what came home, stop late exchanges, ask the trend rules, send slices.</summary>
    private void Step(UnixNanos now, decimal price)
    {
        CountReturns(now, price);
        bool dayEnded = _trend.Add(now, price);
        decimal total = _dollars + (_bitcoin * price) + _slices.Sum(s => s is { IsLate: false } ? s.Worth(price) : 0m);
        if (dayEnded && _trend.Votes != _votes)
        {
            _votes = _trend.Votes;
            _targetBitcoin = _votes * total / TrendRules.Count / price;
            _isSwapping = true;
            _receipts.Add(new Receipt(now, price, _votes, total));
            foreach (ExchangeGate gate in _gates)
            {
                gate.StartSwap();
            }
        }

        if (!_isSwapping || now.Value % UnixNanos.NanosPerHour != 0)
        {
            return;
        }

        if (Config.Method == SwapMethod.OneExchange)
        {
            SwapOnOneExchange(total, price);
        }
        else
        {
            SendSlices(now, total, price);
        }
    }

    private void CountReturns(UnixNanos now, decimal price)
    {
        for (int i = 0; i < _slices.Length; i++)
        {
            if (_slices[i] is not { } slice)
            {
                continue;
            }

            if (slice.HomeTransfers.Count > 0 && slice.HomeTransfers.TrueForAll(_desk.HasLanded))
            {
                _bitcoin += slice.HomeBitcoin;
                _dollars += slice.HomeDollars - (slice.HomeTransfers.Count * _desk.TransferFee);
                if (slice.IsLate)
                {
                    slice.Receipt.Lost -= slice.WrittenOff;
                }

                slice.Receipt.Add(slice);
                _gates[i].SliceReturned(slice.Share);
                _slices[i] = null;
            }
            else if (!slice.IsLate && now.Value - slice.WaitingSince.Value >= Config.LateAfterMinutes * UnixNanos.NanosPerMinute)
            {
                slice.IsLate = true;
                slice.WrittenOff = Cents(slice.Worth(price));
                slice.Receipt.Lost += slice.WrittenOff;
                _gates[i].SliceIsLate();
                slice.HomeTransfers.Where(id => !_desk.HasLanded(id)).ToList().ForEach(_desk.WriteOff);
                Log.LogWarning("{Venue} has not paid {Dollars} back. Nothing more goes there.", _markets[i].Venue, slice.WrittenOff);
            }
        }
    }

    private void SendSlices(UnixNanos now, decimal total, decimal price)
    {
        decimal arriving = _slices.Sum(s => s is { IsBuy: true, IsLate: false } ? s.BitcoinAt(price, Config.FeeRate) : 0m);
        decimal needed = _targetBitcoin - _bitcoin - arriving;
        decimal left = Math.Abs(needed) * price;
        decimal small = Config.FinishedWithin * total;
        if (left < small)
        {
            _isSwapping = _slices.Any(s => s is { IsLate: false });
            return;
        }

        bool isBuy = needed > 0m;
        decimal share = left / Math.Max(1, _gates.Count(g => !g.IsStopped));
        for (int i = 0; i < _slices.Length; i++)
        {
            if (_slices[i] is not null || _gates[i].IsStopped)
            {
                continue;
            }

            decimal limit = Config.Method switch
            {
                SwapMethod.TestPayment when !_gates[i].HasPaid => Config.FirstSlice * total,
                SwapMethod.TestPayment or SwapMethod.SplitAtOnce => share,
                _ => _gates[i].Limit * total,
            };
            decimal size = Math.Min(limit, left);
            if (isBuy)
            {
                size = Math.Min(size, _dollars - small);
            }

            if (size < small / 5m)
            {
                continue;
            }

            left -= size;
            _slices[i] = Send(i, isBuy, size, size / total, price, now);
        }
    }

    private Slice Send(int exchange, bool isBuy, decimal size, decimal share, decimal price, UnixNanos now)
    {
        Instrument market = _markets[exchange];
        decimal amount = isBuy ? Cents(size) : market.MakeQuantity(size / price).Value;
        Money money = new(amount, isBuy ? Currencies.USDT : Bitcoin);
        _dollars -= _desk.TransferFee + (isBuy ? amount : 0m);
        _bitcoin -= isBuy ? 0m : amount;
        long transfer = _desk.Send(_wallet, market.Venue, money, size, now, now.Add(TimeSpan.FromMinutes(Config.TransferMinutes)));
        return new Slice(isBuy, amount, size, share, now, transfer, _receipts[^1]);
    }

    private void SwapOnOneExchange(decimal total, decimal price)
    {
        if (_lastOrder is { IsClosed: false })
        {
            return; // A large order can take hours to fill. Sending the rest again would buy it twice.
        }

        decimal needed = _targetBitcoin - _bitcoin;
        if (Math.Abs(needed) * price < Config.FinishedWithin * total)
        {
            _isSwapping = false;
            return;
        }

        Quantity affordable = Affordable(_markets[0], _bars[0]!.Value, _dollars);
        Quantity wanted = _markets[0].MakeQuantity(Math.Abs(needed));
        Quantity quantity = needed > 0m && affordable < wanted ? affordable : wanted;
        _lastOrder = OrderFactory.Market(_markets[0].Id, needed > 0m ? OrderSide.Buy : OrderSide.Sell, quantity);
        SubmitOrder(_lastOrder);
    }

    /// <summary>
    /// The most bitcoin a sum buys. Bytex fills a market buy sent at a candle's close halfway from there to the
    /// candle's high, so that is the price used here.
    /// </summary>
    private Quantity Affordable(Instrument market, Bar bar, decimal dollars)
    {
        decimal fill = market.MakePrice(bar.Close.Value + ((bar.High.Value - bar.Close.Value) / 2m)).Value;
        return market.MakeQuantity(dollars / (fill * (1m + Config.FeeRate)));
    }

    private Currency Bitcoin => _markets[0].BaseCurrency ?? throw new InvalidOperationException("A spot market is needed.");

    private decimal Balance(Venue venue, Currency currency) => Portfolio.Account(venue)?.BalanceFree(currency)?.Amount ?? 0m;

    private int IndexOf(CandleSeries series)
    {
        for (int i = 0; i < Config.Exchanges.Count; i++)
        {
            if (Config.Exchanges[i] == series)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"{series} is not one of the exchanges.");
    }

    private static decimal Cents(decimal value) => Math.Floor(value * 100m) / 100m;

    /// <summary>One trip to one exchange and back.</summary>
    private sealed class Slice(bool isBuy, decimal sent, decimal dollars, decimal share, UnixNanos sentAt, long outTransfer, Receipt receipt)
    {
        public bool IsBuy { get; } = isBuy;

        /// <summary>Dollars for a buy, bitcoin for a sale.</summary>
        public decimal Sent { get; } = sent;

        public decimal Dollars { get; } = dollars;

        public decimal Share { get; } = share;

        /// <summary>When the slice was sent, then when it was asked back.</summary>
        public UnixNanos WaitingSince { get; set; } = sentAt;

        public long OutTransfer { get; } = outTransfer;

        public Receipt Receipt { get; } = receipt;

        public List<long> HomeTransfers { get; } = new();

        public Order? Order { get; set; }

        public decimal FilledBitcoin { get; set; }

        public decimal FilledDollars { get; set; }

        public decimal Fee { get; set; }

        public decimal HomeBitcoin { get; set; }

        public decimal HomeDollars { get; set; }

        public decimal WrittenOff { get; set; }

        public bool IsLate { get; set; }

        public decimal Worth(decimal price) => HomeTransfers.Count > 0
            ? HomeDollars + (HomeBitcoin * price)
            : IsBuy ? Sent : Sent * price;

        public decimal BitcoinAt(decimal price, decimal feeRate) => HomeTransfers.Count > 0 ? HomeBitcoin : Sent * (1m - feeRate) / price;
    }

    /// <summary>What a swap promised and what it delivered.</summary>
    private sealed class Receipt(UnixNanos decidedAt, decimal promisedPrice, int votes, decimal total)
    {
        public const string Header = "decidedAt,rulesSayingBitcoin,moneyThen,promisedPrice,deliveredPrice,bitcoinMoved,slices,fees,lateDollars";

        private decimal _bitcoin, _dollars, _fees;
        private int _slices;

        public decimal Lost { get; set; }

        public void Add(Slice slice)
        {
            _bitcoin += slice.FilledBitcoin;
            _dollars += slice.FilledDollars;
            _fees += slice.Fee;
            _slices++;
        }

        public override string ToString() => string.Join(',', new[]
        {
            decidedAt.ToDateTimeUtc().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            votes.ToString(CultureInfo.InvariantCulture),
            total.ToString("F2", CultureInfo.InvariantCulture),
            promisedPrice.ToString("F2", CultureInfo.InvariantCulture),
            _bitcoin == 0m ? string.Empty : (_dollars / _bitcoin).ToString("F2", CultureInfo.InvariantCulture),
            _bitcoin.ToString("F5", CultureInfo.InvariantCulture),
            _slices.ToString(CultureInfo.InvariantCulture),
            _fees.ToString("F2", CultureInfo.InvariantCulture),
            Lost.ToString("F2", CultureInfo.InvariantCulture),
        });
    }
}
