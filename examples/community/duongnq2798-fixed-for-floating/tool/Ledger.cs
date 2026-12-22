using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace FixedForFloating.Tool;

internal sealed record Fill(UnixNanos Sent, UnixNanos Time, string Symbol, decimal Quantity, decimal Price, decimal Commission);

internal sealed record Payment(UnixNanos Time, string Symbol, decimal Rate, decimal Quantity, decimal Price, decimal Amount);

/// <summary>One stay in the market on one coin, from flat to flat, with its result split by source.</summary>
internal sealed record Trade(string Coin, UnixNanos Opened)
{
    public UnixNanos? Closed { get; set; }

    public SortedSet<string> Contracts { get; } = new(StringComparer.Ordinal);

    public decimal Legs { get; set; }

    public decimal Funding { get; set; }

    public decimal Costs { get; set; }

    public decimal Net => Legs + Funding - Costs;
}

/// <summary>
/// Rebuilds positions, funding, trades and hourly equity from the fill rows of a result and the prices and funding
/// rates in the catalog. Nothing the engine says about positions, funding or equity is used.
/// </summary>
internal sealed class Ledger
{
    private readonly Dictionary<string, decimal> _positions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, decimal> _closes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Trade> _open = new(StringComparer.Ordinal);
    private readonly List<(UnixNanos Time, decimal Equity)> _equity = [];
    private decimal _cash;

    private Ledger(decimal cash) => _cash = cash;

    /// <summary>Equity at the close of every hour in the catalog.</summary>
    public IReadOnlyList<(UnixNanos Time, decimal Equity)> Equity => _equity;

    public List<Payment> Payments { get; } = [];

    public List<Trade> Trades { get; } = [];

    /// <summary>Fills that are not at the opening price of the hour that followed the order.</summary>
    public int WrongFills { get; private set; }

    /// <summary>Largest value one leg had without the other at the end of an hour, as a share of equity.</summary>
    public decimal LargestGap { get; private set; }

    /// <summary>Largest value of all legs together, as a multiple of equity.</summary>
    public decimal LargestExposure { get; private set; }

    /// <summary>Shortest time to delivery at which a dated future was still held.</summary>
    public TimeSpan ClosestToDelivery { get; private set; } = TimeSpan.MaxValue;

    public static async Task<Ledger> ReplayAsync(decimal cash, IEnumerable<Fill> fills, string catalogPath, UnixNanos until)
    {
        MarketArchive catalog = new(catalogPath);
        List<(string Symbol, Bar Bar)> bars = [];
        Dictionary<(string Symbol, UnixNanos Time), decimal> rates = [];
        foreach (Instrument instrument in catalog.Instruments())
        {
            string symbol = instrument.Id.Symbol.Value;
            bars.AddRange((await catalog.BarsAsync(FixedForFloatingStrategy.HourlyBars(instrument.Id), end: until)).Select(bar => (symbol, bar)));
            foreach (FundingRateUpdate rate in await catalog.FundingRatesAsync(instrument.Id, end: until))
            {
                rates[(symbol, rate.EventTime)] = rate.Rate;
            }
        }

        if (bars.Count == 0)
        {
            throw new InvalidDataException($"There are no bars in {catalogPath}. Run prepare first.");
        }

        Ledger ledger = new(cash);
        Queue<Fill> due = new(fills);
        foreach (IGrouping<UnixNanos, (string Symbol, Bar Bar)> hour in bars.GroupBy(b => b.Bar.EventTime).OrderBy(group => group.Key))
        {
            Dictionary<string, Bar> now = hour.ToDictionary(b => b.Symbol, b => b.Bar, StringComparer.Ordinal);
            while (due.TryPeek(out Fill? fill) && fill.Time <= hour.Key)
            {
                ledger.Apply(due.Dequeue(), now);
            }

            foreach ((string symbol, Bar bar) in now)
            {
                ledger._closes[symbol] = bar.Close.Value;
            }

            // A fill is stamped at the end of the hour it opened, so one stamped at a settlement comes before the payment.
            foreach (string symbol in ledger._positions.Keys)
            {
                if (rates.TryGetValue((symbol, hour.Key), out decimal rate))
                {
                    ledger.Settle(symbol, rate, hour.Key);
                }
            }

            ledger.CloseHour(hour.Key);
        }

        ledger.MarkOpenTrades();
        return ledger;
    }

    private void Apply(Fill fill, Dictionary<string, Bar> hour)
    {
        if (!hour.TryGetValue(fill.Symbol, out Bar bar) || bar.EventTime != fill.Time || bar.Open.Value != fill.Price || fill.Time - fill.Sent != TimeSpan.FromHours(1))
        {
            WrongFills++;
        }

        Trade trade = TradeOn(fill.Symbol, fill.Time);
        decimal before = _positions.GetValueOrDefault(fill.Symbol);
        if (fill.Symbol.Split('_') is [_, string delivery])
        {
            trade.Contracts.Add(delivery);
            if (before != 0m)
            {
                TimeSpan left = DateTimeOffset.ParseExact(delivery + "08", "yyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) - fill.Time.ToDateTimeOffset();
                ClosestToDelivery = left < ClosestToDelivery ? left : ClosestToDelivery;
            }
        }

        _positions[fill.Symbol] = before + fill.Quantity;
        decimal value = fill.Quantity * fill.Price;
        _cash -= value + fill.Commission;
        trade.Legs -= value;
        trade.Costs += fill.Commission;
    }

    private void Settle(string symbol, decimal rate, UnixNanos time)
    {
        decimal held = _positions[symbol];
        if (held != 0m)
        {
            Payment payment = new(time, symbol, rate, held, _closes[symbol], -held * _closes[symbol] * rate);
            Payments.Add(payment);
            _cash += payment.Amount;
            TradeOn(symbol, time).Funding += payment.Amount;
        }
    }

    private void CloseHour(UnixNanos time)
    {
        decimal equity = _cash + _positions.Sum(Value);
        _equity.Add((time, equity));
        LargestExposure = Math.Max(LargestExposure, _positions.Sum(leg => Math.Abs(Value(leg))) / equity);
        foreach ((string coin, Trade trade) in _open)
        {
            List<KeyValuePair<string, decimal>> legs = [.. _positions.Where(leg => leg.Value != 0m && Coin(leg.Key) == coin)];
            if (legs.Count == 0)
            {
                trade.Closed = time;
                _open.Remove(coin);
                continue;
            }

            LargestGap = Math.Max(LargestGap, Math.Abs(legs.Sum(leg => leg.Value)) * _closes[legs[0].Key] / equity);
        }

        decimal Value(KeyValuePair<string, decimal> leg) => leg.Value == 0m ? 0m : leg.Value * _closes[leg.Key];
    }

    /// <summary>Values the legs that are still open at the last close, so that every trade has a result.</summary>
    private void MarkOpenTrades()
    {
        foreach ((string symbol, decimal held) in _positions.Where(leg => leg.Value != 0m))
        {
            _open[Coin(symbol)].Legs += held * _closes[symbol];
        }
    }

    private Trade TradeOn(string symbol, UnixNanos time)
    {
        string coin = Coin(symbol);
        if (!_open.TryGetValue(coin, out Trade? trade))
        {
            trade = new Trade(coin, time);
            _open[coin] = trade;
            Trades.Add(trade);
        }

        return trade;
    }

    private static string Coin(string symbol) => symbol[..3];

    public static List<Fill> ReadFills(JsonElement result)
    {
        Dictionary<string, UnixNanos> sent = result.GetProperty("orders").EnumerateArray().ToDictionary(row => row.GetProperty("clientOrderId").GetString()!, row => Time(row, "createdTime"));
        return [.. result.GetProperty("fills").EnumerateArray().Select(row => new Fill(
            sent[row.GetProperty("clientOrderId").GetString()!], Time(row, "eventTime"), Symbol(row), Number(row, "lastQty") * (row.GetProperty("side").GetString() == "buy" ? 1m : -1m), Number(row, "lastPx"), Number(row, "commission")))];
    }

    public static List<Payment> ReadPayments(JsonElement result) =>
        [.. result.GetProperty("funding").EnumerateArray().Select(row => new Payment(
            Time(row, "timestamp"), Symbol(row), Number(row, "rate"), Number(row, "quantity"), Number(row, "price"), Number(row, "amount")))];

    public static List<(UnixNanos Time, decimal Equity)> ReadEquity(JsonElement result) =>
        [.. result.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray().Select(point => (Time(point, "timestamp"), Number(point, "equity")))];

    public static UnixNanos Time(JsonElement row, string field) => new(row.GetProperty(field).GetInt64());

    /// <summary>A result holds totals as numbers and prices, quantities and money as text such as "12.5 USDT".</summary>
    public static decimal Number(JsonElement row, string field) => Amount(row.GetProperty(field));

    public static decimal Amount(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : decimal.Parse(value.GetString()!.Split(' ')[0], CultureInfo.InvariantCulture);

    public static string Symbol(JsonElement row) => row.GetProperty("marketKey").GetString()!.Split('/')[^1];
}
