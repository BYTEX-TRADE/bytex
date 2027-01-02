using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.PaidToWait.Tool;

/// <summary>One coin's account at one full hour. Dollars are the coins at the spot price, plus USDT.</summary>
/// <param name="At">The end of the hour.</param>
/// <param name="Coins">Coins, open profit of the futures included.</param>
/// <param name="Cash">USDT.</param>
/// <param name="Spot">Spot price of the coin.</param>
/// <param name="Sold">Dollars of futures sold.</param>
/// <param name="Future">Price of the future that is sold. 0 when none is.</param>
/// <param name="Whole">False while a part of the last order in a future is not filled yet.</param>
/// <param name="Waiting">True while an order is waiting for a candle or for volume.</param>
public sealed record Point(long At, decimal Coins, decimal Cash, decimal Spot, decimal Sold, decimal Future, bool Whole, bool Waiting)
{
    public decimal Dollars => (Coins * Spot) + Cash;

    public bool Out => Sold > 0m || Cash > Coins * Spot;

    /// <summary>How far the account, at the future's own price, is from the dollars on the ticket.</summary>
    public decimal Drift => (Coins * Future / Sold) - 1m;
}

/// <summary>One future, from its first sale to the end of its last buy-back.</summary>
public sealed class Ticket
{
    public required string Coin { get; init; }

    public required MarketKey Market { get; init; }

    public required long Delivery { get; init; }

    public required long SoldAt { get; init; }

    /// <summary>The account before the sale, and the spot price at the hour of the sale.</summary>
    public required decimal CoinsBefore { get; init; }

    public required decimal SpotBefore { get; init; }

    /// <summary>Dollars written on the contracts, and what they were worth in coins when sold.</summary>
    public decimal Dollars { get; set; }

    public decimal SoldFor { get; set; }

    /// <summary>What the same contracts cost in coins when bought back.</summary>
    public decimal BoughtFor { get; set; }

    public decimal DollarsBack { get; set; }

    public decimal Fees { get; set; }

    public decimal Funding { get; set; }

    public long ClosedAt { get; set; } = -1;

    public decimal SpotAfter { get; set; }

    /// <summary>A part was still open at delivery.</summary>
    public bool Settled { get; set; }

    public bool Closed => ClosedAt >= 0;

    /// <summary>Bought back on the day of delivery, not because the trend turned.</summary>
    public bool Rolled => Closed && Delivery - ClosedAt < 9L * Markets.Hour;

    public decimal Days => (ClosedAt - SoldAt) / (decimal)Markets.Day;

    /// <summary>Premium of the future over spot at the sale, for a year.</summary>
    public decimal YearlyPremium => Delivery == long.MaxValue ? 0m : ((Dollars / SoldFor / SpotBefore) - 1m) * 365m * Markets.Day / (Delivery - SoldAt);

    /// <summary>What the account was worth at spot once the future was gone.</summary>
    public decimal Delivered => (CoinsBefore - SoldFor + BoughtFor - Fees + Funding) * SpotAfter;

    // The three reasons why that is not the number on the ticket. Together with funding they add up to the gap exactly.
    public decimal FeePart => -Fees * SpotAfter;

    public decimal RestPart => (CoinsBefore - SoldFor) * SpotAfter;

    public decimal PremiumPart => (BoughtFor * SpotAfter) - Dollars;

    public decimal FundingPart => Funding * SpotAfter;
}

/// <summary>
/// A saved result worked out again from its fills and the candles, without the Engine's accounting and without the
/// strategy's code.
/// </summary>
public sealed class Replay
{
    public const decimal SpotRate = 0.0012m;
    public const decimal FutureRate = 0.0007m;

    public required string RunId { get; init; }

    public required string[] Codes { get; init; }

    public required IReadOnlyDictionary<string, List<Point>> Points { get; init; }

    public required IReadOnlyList<Ticket> Tickets { get; init; }

    /// <summary>Coins at the first moment, and the spot price then.</summary>
    public required IReadOnlyDictionary<string, decimal> StartCoins { get; init; }

    public required IReadOnlyDictionary<string, decimal> StartSpot { get; init; }

    public decimal StartDollars => Codes.Sum(c => StartCoins[c] * StartSpot[c]);

    /// <summary>Largest difference from the Engine's own curves, in each currency, over all compared points.</summary>
    public required IReadOnlyDictionary<string, (int Compared, int Points, decimal Largest)> Against { get; init; }

    public required int Fills { get; init; }

    public required int AtOpen { get; init; }

    public required int WrongFees { get; init; }

    public required int Payments { get; init; }

    public required int WrongFunding { get; init; }

    public required int Liquidations { get; init; }

    public required int Orders { get; init; }

    public required int PartOrders { get; init; }

    /// <summary>The fee of every fill as a share of the account at that moment.</summary>
    public required IReadOnlyDictionary<string, List<(long At, decimal Share)>> FeeShares { get; init; }

    public decimal FeeShare(string coin, long until) => FeeShares[coin].Where(f => f.At <= until).Sum(f => f.Share);

    /// <summary>The whole account in dollars at every hour at which all coins have a spot candle.</summary>
    public List<(long At, decimal Dollars)> Total()
    {
        Dictionary<long, (int Count, decimal Sum)> sums = [];
        foreach (Point p in Points.Values.SelectMany(p => p))
        {
            (int count, decimal sum) = sums.GetValueOrDefault(p.At);
            sums[p.At] = (count + 1, sum + p.Dollars);
        }

        return [.. sums.Where(s => s.Value.Count == Codes.Length).OrderBy(s => s.Key).Select(s => (s.Key, s.Value.Sum))];
    }

    public static Replay Load(string path, string catalogPath, long from, decimal extra)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        MarketArchive catalog = new(catalogPath);
        Dictionary<string, decimal> start = root.GetProperty("currencies").EnumerateArray()
            .ToDictionary(c => c.GetProperty("currency").GetString()!, c => Number(c.GetProperty("startingBalance")), StringComparer.Ordinal);
        start.TryGetValue("USDT", out decimal money);
        Dictionary<string, Dictionary<long, decimal>> curves = root.GetProperty("equityCurves").EnumerateObject().ToDictionary(
            c => c.Name, c => c.Value.EnumerateArray().ToDictionary(p => p.GetProperty("timestamp").GetInt64(), p => Number(p.GetProperty("equity"))), StringComparer.Ordinal);
        Fill[] fills = [.. root.GetProperty("fills").EnumerateArray().Select(f => new Fill(
            f.GetProperty("eventTime").GetInt64(), MarketKey.Parse(f.GetProperty("marketKey").GetString()!), f.GetProperty("clientOrderId").GetString()!,
            f.GetProperty("side").GetString() == "buy", Number(f.GetProperty("lastQty")), Number(f.GetProperty("lastPx")), Number(f.GetProperty("commission"))))];
        Payment[] payments = [.. root.GetProperty("funding").EnumerateArray().Select(f => new Payment(
            f.GetProperty("timestamp").GetInt64(), MarketKey.Parse(f.GetProperty("marketKey").GetString()!), Number(f.GetProperty("rate")), Number(f.GetProperty("amount"))))];
        Dictionary<string, Asked> asked = root.GetProperty("orders").EnumerateArray().ToDictionary(o => o.GetProperty("clientOrderId").GetString()!, o => new Asked(
            MarketKey.Parse(o.GetProperty("marketKey").GetString()!), Number(o.GetProperty("quantity")), o.GetProperty("createdTime").GetInt64(), o.GetProperty("tsLast").GetInt64(), o.GetProperty("status").GetString() == "filled"), StringComparer.Ordinal);

        // The control that waits in USDT begins with money and buys its coins just before the start; the others begin with coins.
        string[] codes = [.. Markets.Main.Concat(Markets.Thin).Where(c => money > 0m ? fills.Any(f => f.Market == Markets.SpotKey(c)) : start.ContainsKey(c))];
        Walker walker = new(catalog, from, extra, fills, payments, asked);
        Dictionary<string, List<Point>> points = codes.ToDictionary(c => c, c => walker.Walk(c, money > 0m ? 0m : start[c], curves.Values.First().Keys.Max()), StringComparer.Ordinal);
        return new Replay
        {
            RunId = root.GetProperty("runId").GetString()!,
            Codes = codes,
            Points = points,
            Tickets = [.. walker.Tickets.OrderBy(t => t.SoldAt).ThenBy(t => Array.IndexOf(codes, t.Coin))],
            StartCoins = walker.StartCoins,
            StartSpot = walker.StartSpot,
            Against = Compare(codes, points, money - walker.Spent, curves),
            Fills = fills.Length,
            AtOpen = walker.AtOpen,
            WrongFees = walker.WrongFees,
            Payments = payments.Length,
            WrongFunding = walker.WrongFunding + payments.Length - walker.Booked,
            Liquidations = root.GetProperty("liquidations").GetArrayLength(),
            Orders = asked.Count,
            PartOrders = asked.Values.Count(o => !o.Filled),
            FeeShares = walker.FeeShares,
        };
    }

    /// <summary>
    /// The Engine keeps one curve per currency. A coin's curve is the coin account. The USDT curve of the spot control is all
    /// its coins at spot and its money, <paramref name="rest"/> included: what buying the first coins left over.
    /// </summary>
    private static Dictionary<string, (int, int, decimal)> Compare(string[] codes, Dictionary<string, List<Point>> points, decimal rest, Dictionary<string, Dictionary<long, decimal>> curves)
    {
        Dictionary<string, (int, int, decimal)> found = new(StringComparer.Ordinal);
        if (curves.TryGetValue("USDT", out Dictionary<long, decimal>? money))
        {
            found["USDT"] = Largest(points.Values.SelectMany(p => p).GroupBy(p => p.At).Where(g => g.Count() == codes.Length).Select(g => (g.Key, g.Sum(p => p.Dollars) + rest)), money);
            return found;
        }

        foreach (string code in codes)
        {
            found[code] = Largest(points[code].Select(p => (p.At, p.Coins)), curves[code]);
        }

        return found;
    }

    private static (int, int, decimal) Largest(IEnumerable<(long At, decimal Value)> mine, Dictionary<long, decimal> engine)
    {
        int compared = 0, count = 0;
        decimal largest = 0m;
        foreach ((long at, decimal value) in mine)
        {
            count++;
            if (engine.TryGetValue(at, out decimal other))
            {
                compared++;
                largest = Math.Max(largest, Math.Abs(other - value));
            }
        }

        return (compared, count, largest);
    }

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => decimal.Parse(
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Split(' ')[0] : value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private sealed record Fill(long At, MarketKey Market, string Order, bool Buy, decimal Amount, decimal Price, decimal Fee);

    private sealed record Asked(MarketKey Market, decimal Amount, long Sent, long Last, bool Filled);

    private sealed record Payment(long At, MarketKey Market, decimal Rate, decimal Amount);

    /// <summary>Walks one coin at a time through its spot hours, its fills and its funding.</summary>
    private sealed class Walker(MarketArchive catalog, long from, decimal extra, Fill[] fills, Payment[] payments, Dictionary<string, Asked> asked)
    {
        public List<Ticket> Tickets { get; } = [];

        public Dictionary<string, List<(long At, decimal Share)>> FeeShares { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, decimal> StartCoins { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, decimal> StartSpot { get; } = new(StringComparer.Ordinal);

        /// <summary>USDT paid for the first coins of the spot control.</summary>
        public decimal Spent { get; private set; }

        public int AtOpen { get; private set; }

        public int WrongFees { get; private set; }

        public int WrongFunding { get; private set; }

        public int Booked { get; private set; }

        public List<Point> Walk(string code, decimal coins, long until)
        {
            MarketKey spotKey = Markets.SpotKey(code);
            Dictionary<long, Bar> spot = Markets.Candles(catalog, spotKey);
            Instrument[] futures = [.. catalog.Instruments().Where(i => i.IsInverse && i.BaseCurrency!.Code == code)];
            HashSet<MarketKey> mine = [spotKey, .. futures.Select(f => f.Id)];
            Queue<Fill> next = new(fills.Where(f => mine.Contains(f.Market)));
            Queue<Payment> due = new(payments.Where(p => mine.Contains(p.Market)));
            Dictionary<MarketKey, Dictionary<long, Bar>> candles = futures.Where(f => fills.Any(x => x.Market == f.Id)).ToDictionary(f => f.Id, f => Markets.Candles(catalog, f.Id));
            Dictionary<MarketKey, (decimal Contracts, decimal SoldFor)> shorts = [];
            Dictionary<MarketKey, decimal> last = [];
            Dictionary<MarketKey, Ticket> open = [];
            Dictionary<string, decimal> left = asked.ToDictionary(o => o.Key, o => o.Value.Amount, StringComparer.Ordinal);
            Dictionary<MarketKey, string> latest = [];
            Asked[] waits = [.. asked.Values.Where(o => mine.Contains(o.Market) && (o.Last - o.Sent > Markets.Hour || !o.Filled))];
            decimal cash = 0m, face = Markets.Face(code);
            List<(long At, decimal Share)> fees = FeeShares[code] = [];
            List<Point> points = [];

            void Pay(long upTo)
            {
                while (due.Count > 0 && due.Peek().At <= upTo)
                {
                    Payment p = due.Dequeue();
                    Booked++;
                    decimal amount = shorts.GetValueOrDefault(p.Market).Contracts * face * p.Rate / last[p.Market];
                    WrongFunding += Math.Abs(amount - p.Amount) <= 0.00000001m ? 0 : 1;
                    coins += amount;
                    if (open.TryGetValue(p.Market, out Ticket? paid))
                    {
                        paid.Funding += amount;
                    }
                }
            }

            foreach (long at in spot.Keys.Where(t => t >= from && t <= until).Order())
            {
                decimal price = spot[at].Close.Value;

                // Funding falls due moments after a full hour and is worth its rate at the last price before it.
                Pay(at - 1);
                while (next.Count > 0 && next.Peek().At <= at)
                {
                    Fill f = next.Dequeue();
                    left[f.Order] -= f.Amount;
                    Dictionary<long, Bar> market = f.Market == spotKey ? spot : candles[f.Market];
                    AtOpen += market.TryGetValue(f.At, out Bar bar) && bar.Open.Value == f.Price ? 1 : 0;
                    decimal value = f.Market == spotKey ? f.Amount * f.Price : f.Amount * face / f.Price;
                    decimal fee = value * ((f.Market == spotKey ? SpotRate : FutureRate) + extra);
                    WrongFees += Math.Abs(fee - f.Fee) <= 0.00000001m ? 0 : 1;
                    if (f.Market == spotKey)
                    {
                        fees.Add((f.At, at == from ? 0m : fee / ((coins * f.Price) + cash)));
                        coins += f.Buy ? f.Amount : -f.Amount;
                        cash += (f.Buy ? -value : value) - fee;
                        continue;
                    }

                    fees.Add((f.At, fee / (coins + shorts.Sum(s => (s.Value.Contracts * face / last[s.Key]) - s.Value.SoldFor))));
                    last[f.Market] = f.Price;
                    (decimal contracts, decimal soldFor) = shorts.GetValueOrDefault(f.Market);
                    latest[f.Market] = f.Order;
                    if (!f.Buy)
                    {
                        if (open.TryGetValue(f.Market, out Ticket? ticket) && ticket.DollarsBack > ticket.Dollars / 10m)
                        {
                            // Most of it was bought back and then the trend turned again. A new ticket takes over the rest at this price.
                            ticket.BoughtFor += contracts * face / f.Price;
                            (ticket.ClosedAt, ticket.SpotAfter) = (f.At - Markets.Hour, spot[at].Open.Value);
                            open.Remove(f.Market);
                            ticket = null;
                        }

                        if (ticket is null)
                        {
                            // At a switch the old future goes in the same hour. Its result is in the account before.
                            decimal before = coins + shorts.Sum(s => (s.Value.Contracts * face / last[s.Key]) - s.Value.SoldFor);
                            open[f.Market] = ticket = new Ticket
                            {
                                Coin = code,
                                Market = f.Market,
                                Delivery = futures.Single(i => i.Id == f.Market) is CryptoFuture dated ? dated.Expiration.Value : long.MaxValue,
                                SoldAt = f.At - Markets.Hour,
                                CoinsBefore = before,
                                SpotBefore = spot[at].Open.Value,
                                Dollars = contracts * face,
                                SoldFor = contracts * face / f.Price,
                            };
                            Tickets.Add(ticket);
                        }

                        shorts[f.Market] = (contracts + f.Amount, soldFor + value);
                        ticket.Dollars += f.Amount * face;
                        ticket.SoldFor += value;
                        ticket.Fees += fee;
                    }
                    else
                    {
                        decimal share = soldFor * f.Amount / contracts;
                        coins += value - share;
                        Ticket ticket = open[f.Market];
                        ticket.BoughtFor += value;
                        ticket.DollarsBack += f.Amount * face;
                        ticket.Fees += fee;
                        shorts[f.Market] = (contracts - f.Amount, soldFor - share);
                        if (contracts == f.Amount)
                        {
                            shorts.Remove(f.Market);
                            open.Remove(f.Market);
                            (ticket.ClosedAt, ticket.SpotAfter) = (f.At - Markets.Hour, spot[at].Open.Value);
                        }
                    }

                    coins -= fee;
                }

                if (at == from)
                {
                    // Everything before this moment was only to get here.
                    (StartCoins[code], StartSpot[code]) = (coins, price);
                    (Spent, cash) = (Spent - cash, 0m);
                    continue;
                }

                foreach (MarketKey key in shorts.Keys)
                {
                    if (candles[key].TryGetValue(at, out Bar bar))
                    {
                        last[key] = bar.Close.Value;
                    }
                }

                Pay(at);

                // The Engine has no delivery and leaves a future open that nobody bought back in time, at its last price for ever.
                // The exchange settles it at that price, and so does this. The coins are the same.
                foreach (MarketKey key in shorts.Keys.Where(k => open[k].Delivery <= at).ToArray())
                {
                    Ticket ticket = open[key];
                    decimal back = shorts[key].Contracts * face / last[key];
                    coins += back - shorts[key].SoldFor;
                    ticket.BoughtFor += back;
                    (ticket.ClosedAt, ticket.SpotAfter, ticket.Settled) = (at, price, true);
                    shorts.Remove(key);
                    open.Remove(key);
                }

                decimal sold = shorts.Values.Sum(s => s.Contracts) * face;
                decimal worth = coins + shorts.Sum(s => (s.Value.Contracts * face / last[s.Key]) - s.Value.SoldFor);
                points.Add(new Point(at, worth, cash, price, sold, shorts.Count == 0 ? 0m : last[shorts.MaxBy(s => s.Value.Contracts).Key], shorts.Count <= 1 && latest.Values.All(o => left[o] == 0m), waits.Any(w => w.Sent < at && (w.Last > at || (w.Last == at && !w.Filled)))));
            }

            foreach (Ticket ticket in open.Values)
            {
                // Still sold at the end: valued as if bought back at the last price, without the fee.
                ticket.SpotAfter = points[^1].Spot;
                ticket.BoughtFor += shorts[ticket.Market].Contracts * face / last[ticket.Market];
            }

            return points;
        }
    }
}
