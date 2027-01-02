using System.Globalization;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.ThereAndBack;

/// <summary>
/// Half dollars and half coins on spot. It goes back to those shares only when that banks at least a given harvest.
/// </summary>
/// <remarks>
/// It decides once a day, when the daily candles of all coins are in, and its orders fill at the next open. A coin with
/// no candle pauses the decision. After two whole days without one the coin counts as gone: it is kept at its last price
/// and no longer traded.
/// </remarks>
public sealed class BasketStrategy : Strategy<BasketConfig>
{
    private const long Day = 86_400_000_000_000L;

    private readonly Coin[] _coins;
    private readonly Venue _venue;
    private Basket? _basket;
    private bool _pending;
    private bool _filled;
    private long _days;
    private long _decided = -1;

    public BasketStrategy(BasketConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.Coins is { Count: > 0 } && config.Coins.Distinct(StringComparer.Ordinal).Count() == config.Coins.Count, nameof(config.Coins), "one or more different coins");
        Require(config.MinHarvest > 0m, nameof(config.MinHarvest), "above 0");
        Require(config.EveryDays > 0, nameof(config.EveryDays), "above 0");
        Require(config.Cost is >= 0m and < 0.1m, nameof(config.Cost), "from 0 to below 0.1");
        Require(config.MinOrder >= 0m, nameof(config.MinOrder), "0 or more");
        _venue = new Venue(config.Venue);
        _coins = [.. config.Coins.Select(code => new Coin(new MarketKey(new Symbol(code + "USDT"), _venue)))];
    }

    /// <summary>The account as the strategy keeps it. Null before the first day.</summary>
    public Basket? Basket => _basket;

    /// <summary>How many times it has gone back to its shares, the first purchase not counted.</summary>
    public int Rebalances { get; private set; }

    protected override void OnStart()
    {
        foreach (Coin coin in _coins)
        {
            coin.Instrument = Cache.Instrument(coin.Market);
            if (coin.Instrument is null)
            {
                Log.LogError("{Market} is not in the run. No data will be subscribed.", coin.Market);
                return;
            }
        }

        foreach (Coin coin in _coins)
        {
            SubscribeBars(new CandleSeries(coin.Market, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)));
        }
    }

    protected override void OnBar(Bar bar)
    {
        int index = Array.FindIndex(_coins, c => c.Market == bar.CandleSeries.MarketKey);
        if (index < 0)
        {
            return;
        }

        long at = bar.EventTime.Value;
        _coins[index].Close = bar.Close.Value;
        _coins[index].At = at;

        // The last candle of the day decides, once. A coin seen in the last two days is waited for.
        if (_decided != at && _coins.All(c => c.At == at || (_basket is not null && c.At < at - (2 * Day))))
        {
            _decided = at;
            Decide(at);
        }
    }

    private void Decide(long at)
    {
        _days++;
        if (_basket is null)
        {
            if (Portfolio.Account(_venue)?.BalanceTotal(Currencies.USDT) is not { Amount: > 0m } money)
            {
                return;
            }

            _basket = new Basket(_coins.Length, money.Amount, Config.Split, Config.Cost);
        }

        Basket basket = _basket;
        if (_pending)
        {
            // Yesterday's orders filled at the open. What did not fill is given up, and the new count starts.
            foreach (Coin coin in _coins.Where(c => c.Order is { IsClosed: false }))
            {
                CancelOrder(coin.Order!);
            }

            // With no fill at all, as after a stop on the evening of a decision, the old count goes on.
            if (_filled)
            {
                Rebalances += basket.Started ? 1 : 0;
                basket.Settle([.. _coins.Select(c => c.Traded)]);
            }

            _pending = false;
        }

        for (int i = 0; i < _coins.Length; i++)
        {
            basket.Price[i] = _coins[i].Close;
        }

        bool[] gone = [.. _coins.Select(c => c.At != at)];
        (decimal[] change, decimal cost) = basket.Plan(gone, (i, amount) => _coins[i].Instrument!.MakeQuantity(amount).Value, Config.MinOrder);
        if (basket.Started)
        {
            if (Config.Trigger == Trigger.Never || change.All(c => c == 0m))
            {
                return;
            }

            decimal harvest = basket.Harvest();
            bool due = Config.Trigger == Trigger.Calendar ? _days % Config.EveryDays == 1 % Config.EveryDays : harvest * (1m - cost) >= 1m + Config.MinHarvest;
            if (!due)
            {
                return;
            }

            Log.LogInformation("Rebalance {Number} at {Time}: harvest {Harvest}, cost {Cost}, account {Value}, floor {Floor}", Rebalances + 1, new UnixNanos(at), harvest - 1m, cost, basket.Value, basket.Floor);
        }

        foreach (Coin coin in _coins)
        {
            coin.Order = null;
            coin.Traded = coin.Close;
        }

        // Sales first, so that their money is there for the purchases.
        foreach (int i in Enumerable.Range(0, _coins.Length).Where(i => change[i] != 0m).OrderBy(i => change[i] > 0m))
        {
            _coins[i].Order = OrderFactory.MarketToLimit(_coins[i].Market, change[i] > 0m ? OrderSide.Buy : OrderSide.Sell, _coins[i].Instrument!.MakeQuantity(Math.Abs(change[i])), TimeInForce.AtTheOpen);
            SubmitOrder(_coins[i].Order!);
        }

        _pending = true;
        _filled = false;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        int index = Array.FindIndex(_coins, c => c.Market == e.MarketKey);
        if (index < 0 || _basket is null)
        {
            return;
        }

        _basket.Fill(index, e.IsBuy ? e.LastQty.Value : -e.LastQty.Value, e.LastPx.Value, e.Commission.Amount);
        _coins[index].Traded = e.LastPx.Value;
        _filled = true;
    }

    protected override void OnStop()
    {
        // The coins are kept: selling them is a decision for the owner of the account. Only open orders go.
        foreach (Coin coin in _coins.Where(c => c.Order is { IsClosed: false }))
        {
            CancelOrder(coin.Order!);
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        Dictionary<string, byte[]> state = new(StringComparer.Ordinal);
        if (_basket is not null)
        {
            state["basket"] = Encoding.UTF8.GetBytes(_basket.Save());
            state["coins"] = Encoding.UTF8.GetBytes(string.Join('|', _coins.Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.At};{c.Close};{c.Traded};{c.Order?.ClientOrderId.Value}"))));
            state["days"] = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{_days};{Rebalances};{(_pending ? 1 : 0)};{_decided};{(_filled ? 1 : 0)}"));
        }

        return state;
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue("basket", out byte[]? basket) || !state.TryGetValue("coins", out byte[]? coins) || !state.TryGetValue("days", out byte[]? days))
        {
            return;
        }

        _basket = new Basket(_coins.Length, 1m, Config.Split, Config.Cost);
        _basket.Load(Encoding.UTF8.GetString(basket));
        string[] rows = Encoding.UTF8.GetString(coins).Split('|');
        for (int i = 0; i < _coins.Length; i++)
        {
            string[] f = rows[i].Split(';');
            _coins[i].At = long.Parse(f[0], CultureInfo.InvariantCulture);
            _coins[i].Close = decimal.Parse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture);
            _coins[i].Traded = decimal.Parse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture);
            _coins[i].Order = f[3].Length == 0 ? null : Cache.Order(new ClientOrderId(f[3]));
        }

        string[] counts = Encoding.UTF8.GetString(days).Split(';');
        _days = long.Parse(counts[0], CultureInfo.InvariantCulture);
        Rebalances = int.Parse(counts[1], CultureInfo.InvariantCulture);
        _pending = counts[2] == "1";
        _decided = long.Parse(counts[3], CultureInfo.InvariantCulture);
        _filled = counts[4] == "1";
    }

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }

    private sealed class Coin(MarketKey market)
    {
        public MarketKey Market { get; } = market;

        public Instrument? Instrument { get; set; }

        public Order? Order { get; set; }

        public decimal Close { get; set; }

        /// <summary>The price of the last fill, or the close at which nothing was ordered.</summary>
        public decimal Traded { get; set; }

        public long At { get; set; } = -1;
    }
}
