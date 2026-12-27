namespace Sireadell.ThereAndBack.Tool;

/// <summary>What a replay does: the settings of the run file, or days given one by one.</summary>
public sealed record Plan
{
    /// <summary>squareRoot, equal or drift.</summary>
    public string Split { get; init; } = "squareRoot";

    /// <summary>harvest, calendar, never or days.</summary>
    public string Trigger { get; init; } = "harvest";

    public decimal MinHarvest { get; init; } = 0.01m;

    public int EveryDays { get; init; } = 30;

    /// <summary>For the trigger "days": the decision days on which to trade.</summary>
    public IReadOnlySet<int> Days { get; init; } = new HashSet<int>();

    public decimal Cost { get; init; } = 0.0015m;

    public decimal MinOrder { get; init; } = 10m;

    public decimal Balance { get; init; } = 100_000m;
}

public readonly record struct Fill(int Day, int Coin, decimal Change, decimal Price, decimal Fee);

/// <summary>
/// One rebalance: the day of its fills, what the account had grown more than the floor since the last one, and the part of
/// the account that its cost left over. The first purchase has a harvest of 1.
/// </summary>
public readonly record struct Bank(int Day, decimal Harvest, decimal Kept);

/// <summary>
/// The strategy worked out a second time from the README, without its code or the Engine's: day by day over a table, for
/// checking saved runs and for running hundreds of small variants.
/// </summary>
public sealed class Replica
{
    private const long Day = 86_400_000_000_000L;

    public required decimal[] Equity { get; init; }

    /// <summary>Average over the coins of the root of price against first price, at each close. 1 before the purchase.</summary>
    public required decimal[] Floor { get; init; }

    /// <summary>The harvest at each close since the last rebalance. The proof says that it is never below 1.</summary>
    public required decimal[] Growing { get; init; }

    /// <summary>The part of the account in coins at each close.</summary>
    public required decimal[] InCoins { get; init; }

    public required IReadOnlyList<Fill> Fills { get; init; }

    public required IReadOnlyList<Bank> Banked { get; init; }

    /// <summary>The prices every coin is measured against.</summary>
    public required decimal[] First { get; init; }

    public required int DecisionDays { get; init; }

    /// <summary>Orders that were cut because they asked for more than a tenth of the day's volume.</summary>
    public required int Cut { get; init; }

    public required decimal LargestCoin { get; init; }

    public Performance Performance(decimal balance) => Tool.Performance.Of(balance, Equity);

    public static Replica Run(Market market, Plan plan)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(plan);
        int n = market.Coins.Length;
        int days = market.Days.Length;
        decimal cash = plan.Balance;
        decimal[] units = new decimal[n], last = new decimal[n], done = new decimal[n], first = new decimal[n], from = new decimal[n];
        long[] seen = new long[n];
        decimal[] orders = new decimal[n];
        decimal[] equity = new decimal[days], floor = new decimal[days], growing = new decimal[days], inCoins = new decimal[days];
        List<Fill> fills = [];
        List<Bank> banked = [];
        bool waiting = false, filled = false, started = false;
        decimal fromValue = 0m, paid = 0m, largest = 0m;
        int decisions = 0, cut = 0, filledOn = -1;
        for (int t = 0; t < days; t++)
        {
            long now = market.Days[t];

            // The open: yesterday's orders.
            for (int c = 0; c < n; c++)
            {
                if (orders[c] == 0m || market.Open[t][c] == 0m)
                {
                    continue;
                }

                decimal most = decimal.Floor(market.Volume[t][c] * 0.1m / market.Lot[c]) * market.Lot[c];
                decimal change = Math.Clamp(orders[c], -most, most);
                cut += change == orders[c] ? 0 : 1;
                orders[c] = 0m;
                if (change == 0m)
                {
                    continue;
                }

                decimal price = market.Open[t][c];
                decimal fee = Cents(Cents(Math.Abs(change) * price) * plan.Cost);
                units[c] += change;
                cash -= (change * price) + fee;
                paid += fee;
                done[c] = price;
                fills.Add(new Fill(t, c, change, price, fee));
                filledOn = t;
                filled = true;
            }

            // The close: today's prices, and the account at them.
            bool pause = false;
            for (int c = 0; c < n; c++)
            {
                if (market.Close[t][c] > 0m)
                {
                    last[c] = market.Close[t][c];
                    seen[c] = now;
                }
                else
                {
                    pause |= now - seen[c] <= 2 * Day;
                }
            }

            decimal coins = units.Zip(last, (u, p) => u * p).Sum();
            equity[t] = cash + coins;
            inCoins[t] = coins / equity[t];
            largest = Math.Max(largest, units.Zip(last, (u, p) => u * p).Max() / equity[t]);
            if (!pause && waiting)
            {
                waiting = false;
                Array.Clear(orders);
            }

            if (!pause && filled)
            {
                filled = false;
                decimal after = cash + units.Zip(done, (u, p) => u * p).Sum();
                decimal before = after + paid;
                decimal harvest = started ? before / fromValue / Grown(plan.Split, first, from, done, units, fills, filledOn) : 1m;
                if (!started)
                {
                    done.CopyTo(first, 0);
                    started = true;
                }

                banked.Add(new Bank(Math.Max(filledOn, 0), harvest, after / before));
                done.CopyTo(from, 0);
                fromValue = after;
                paid = 0m;
            }

            floor[t] = started ? Mean(first, last) : 1m;
            growing[t] = started ? equity[t] / fromValue / Grown(plan.Split, first, from, last, units, fills, int.MaxValue) : 1m;
            if (pause)
            {
                continue;
            }

            // The decision.
            decisions++;
            if (started && plan.Trigger == "never")
            {
                continue;
            }

            decimal[] weight = [.. Enumerable.Range(0, n).Select(c => !started || plan.Split == "equal" ? 1m : plan.Split == "drift" ? units[c] * last[c] : Root(last[c] / first[c], 2))];
            decimal total = weight.Sum();
            decimal cost = 0m;
            decimal[] wish = new decimal[n];
            for (int round = 0; round < 2; round++)
            {
                decimal each = 0.5m * (equity[t] - cost) / total;
                cost = 0m;
                for (int c = 0; c < n; c++)
                {
                    decimal move = market.Close[t][c] == 0m ? 0m : (each * weight[c] / last[c]) - units[c];
                    move = decimal.Truncate(move / market.Lot[c]) * market.Lot[c];
                    wish[c] = Math.Abs(move) * last[c] < plan.MinOrder ? 0m : move;
                    cost += Math.Abs(wish[c]) * last[c] * plan.Cost;
                }
            }

            bool go = !started || plan.Trigger switch
            {
                "harvest" => growing[t] * (1m - (cost / equity[t])) >= 1m + plan.MinHarvest,
                "calendar" => (decisions - 1) % plan.EveryDays == 0,
                "days" => plan.Days.Contains(decisions),
                _ => throw new ArgumentException($"There is no trigger {plan.Trigger}."),
            };
            if (go && wish.Any(w => w != 0m))
            {
                wish.CopyTo(orders, 0);
                last.CopyTo(done, 0);
                waiting = true;
            }
        }

        return new Replica
        {
            Equity = equity,
            Floor = floor,
            Growing = growing,
            InCoins = inCoins,
            Fills = fills,
            Banked = banked,
            First = first,
            DecisionDays = decisions,
            Cut = cut,
            LargestCoin = largest,
        };
    }

    /// <summary>How much the floor of a split has grown between two sets of prices.</summary>
    private static decimal Grown(string split, decimal[] first, decimal[] from, decimal[] to, decimal[] units, List<Fill> fills, int filledOn)
    {
        switch (split)
        {
            case "squareRoot":
                return Mean(first, to) / Mean(first, from);
            case "equal":
                decimal product = 1m;
                for (int c = 0; c < from.Length; c++)
                {
                    product *= Root(to[c] / from[c], 2 * from.Length);
                }

                return product;
            case "drift":
                // The coins held between the two: those of now, less what was just filled.
                decimal[] held = (decimal[])units.Clone();
                foreach (Fill fill in fills.Where(f => f.Day == filledOn))
                {
                    held[fill.Coin] -= fill.Change;
                }

                return Root(held.Zip(to, (u, p) => u * p).Sum() / held.Zip(from, (u, p) => u * p).Sum(), 2);
            default:
                throw new ArgumentException($"There is no split {split}.");
        }
    }

    private static decimal Mean(decimal[] first, decimal[] prices)
    {
        decimal sum = 0m;
        for (int c = 0; c < first.Length; c++)
        {
            sum += Root(prices[c] / first[c], 2);
        }

        return sum / first.Length;
    }

    /// <summary>
    /// A root in decimal. The first guess comes from the machine's own floating point and is thrown away by the steps that
    /// follow: each doubles the number of right digits, and the last one is computed in decimal alone.
    /// </summary>
    public static decimal Root(decimal value, int degree)
    {
        decimal root = (decimal)Math.Pow((double)value, 1.0 / degree);
        for (int step = 0; step < 3; step++)
        {
            decimal rest = value;
            for (int i = 1; i < degree; i++)
            {
                rest /= root;
            }

            root = (((degree - 1) * root) + rest) / degree;
        }

        return root;
    }

    /// <summary>The Engine keeps money in steps of 0.00000001 USDT.</summary>
    private static decimal Cents(decimal amount) => decimal.Round(amount, 8, MidpointRounding.ToEven);
}
