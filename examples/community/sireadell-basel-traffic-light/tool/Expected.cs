namespace Sireadell.BaselTrafficLight.Tool;

/// <summary>One candle as plain numbers.</summary>
public readonly record struct Day(long At, decimal Open, decimal High, decimal Low, decimal Close);

/// <summary>One fill as plain numbers.</summary>
public readonly record struct Trade(long At, bool Buy, decimal Quantity, decimal Price);

/// <summary>One row of the daily record.</summary>
public sealed record Row(long At, decimal Close, decimal? Forecast, bool Miss, int Graded, int Misses, string Zone, decimal Multiplier, decimal? Weight, decimal Equity);

/// <summary>
/// The submitted rule written a second time, from the README and not from the strategy: plain lists over the whole
/// history in place of rolling queues, and its own small account. It uses no type of the strategy project, so a mistake
/// would have to be made twice to go unseen.
/// </summary>
public static class Expected
{
    private const decimal Fee = 0.001m;
    private const decimal Root10 = 3.16227766m;

    public static (List<Row> Rows, List<Trade> Trades) Work(
        IReadOnlyList<Day> days, decimal startCash, decimal lot, decimal tick, int window = 250, decimal band = 0.05m, int coolOff = 10)
    {
        ArgumentNullException.ThrowIfNull(days);
        List<Row> rows = [];
        List<Trade> trades = [];
        List<decimal> losses = [];
        List<decimal> forecasts = [];
        List<decimal> stressed = [];
        List<bool> misses = [];
        decimal cash = startCash;
        decimal coin = 0m;
        decimal order = 0m;              // for the next open: above 0 buys, below 0 sells
        decimal? stop = null;
        decimal stopLevel = 0m;
        int mayHoldFrom = 0;
        decimal multiplier = 4m;

        for (int i = 0; i < days.Count; i++)
        {
            Day day = days[i];

            void Fill(bool buy, decimal quantity, decimal price)
            {
                trades.Add(new Trade(day.At, buy, quantity, price));
                cash += (buy ? -quantity : quantity) * price;
                cash -= quantity * price * Fee;
                coin += buy ? quantity : -quantity;
            }

            void StopOut(decimal price)
            {
                Fill(false, coin, price);
                stop = null;
                order = 0m;
                mayHoldFrom = i + coolOff;
            }

            // The venue goes first: the open, then the rest of the candle.
            if (stop is { } resting && day.Open <= resting)
            {
                StopOut(day.Open);
            }

            if (order != 0m)
            {
                Fill(order > 0m, Math.Abs(order), day.Open);
                order = 0m;
                stop = coin > 0m && stopLevel < day.Open ? stopLevel : null;
            }

            if (stop is { } level && day.Low <= level)
            {
                StopOut(level);
            }

            // Then the close.
            bool miss = false;
            if (i > 0)
            {
                decimal loss = 1m - (day.Close / days[i - 1].Close);
                if (forecasts.Count > 0)
                {
                    miss = loss > forecasts[^1];
                    misses.Add(miss);
                }

                losses.Add(loss);
                if (losses.Count >= window)
                {
                    int rank = (window + 1) / 100;
                    decimal forecast = losses.Skip(losses.Count - window).OrderByDescending(l => l).ElementAt(rank - 1);
                    forecasts.Add(Math.Max(0.001m, forecast));
                    stressed.Add(forecasts.Max());
                }
            }

            int count = misses.Skip(Math.Max(0, misses.Count - 250)).Count(m => m);
            string zone = misses.Count < 250 ? "none" : count < 5 ? "green" : count < 10 ? "yellow" : "red";
            decimal before = multiplier;
            multiplier = 3m + (zone switch
            {
                "none" or "red" => 1m,
                "green" => 0m,
                _ => count switch { 5 => 0.40m, 6 => 0.50m, 7 => 0.65m, 8 => 0.75m, _ => 0.85m },
            });

            decimal equity = cash + (coin * day.Close);
            decimal? weight = null;
            if (forecasts.Count >= 60)
            {
                decimal average = forecasts.TakeLast(60).Sum() / 60m;
                decimal averageStressed = stressed.TakeLast(60).Sum() / 60m;
                decimal charge = Root10 * (Math.Max(forecasts[^1], multiplier * average) + Math.Max(stressed[^1], multiplier * averageStressed));
                weight = Math.Min(0.95m, 1m / charge);
                bool waiting = i < mayHoldFrom;
                decimal gap = ((waiting ? 0m : weight.Value) * equity) - (coin * day.Close);
                stopLevel = Nearest(day.Close * (1m - Math.Min(0.50m, Root10 * forecasts[^1])), tick);
                bool due = Math.Abs(gap) >= band * equity || (multiplier > before && gap < 0m) || (waiting && coin > 0m);
                decimal size = Math.Min(Math.Abs(gap) / day.Close, gap < 0m ? coin : decimal.MaxValue);
                size -= size % lot;
                order = due ? Math.Sign(gap) * size : 0m;
                stop = coin > 0m && order >= 0m && !waiting ? stopLevel : null;
            }

            rows.Add(new Row(day.At, day.Close, forecasts.Count > 0 ? forecasts[^1] : null, miss, Math.Min(250, misses.Count), count, zone, multiplier, weight, equity));
        }

        return (rows, trades);
    }

    private static decimal Nearest(decimal value, decimal tick) => Math.Round(value / tick, MidpointRounding.ToEven) * tick;
}
