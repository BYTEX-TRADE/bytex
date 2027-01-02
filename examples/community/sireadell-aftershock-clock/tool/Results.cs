using System.Globalization;
using System.Text.Json;

namespace Sireadell.AftershockClock.Tool;

/// <summary>One closed trade: its result after fees in R and in percent of the entry value, and when it opened and closed.</summary>
internal readonly record struct Trade(decimal R, decimal Percent, DateTimeOffset Opened, DateTimeOffset Closed);

/// <summary>What the marks need from one saved result.</summary>
internal sealed record Outcome(List<Trade> Trades, decimal Return, decimal Drawdown, decimal Fees, int Buys, int Unfilled);

internal static class Results
{
    public static Outcome Read(string root, string batch, int index)
    {
        string path = Path.Combine(root, string.Create(CultureInfo.InvariantCulture, $"{batch}-{index:000}"), "result.json");
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement json = file.RootElement;
        Dictionary<long, decimal> stops = [];
        int buys = 0;
        int unfilled = 0;
        foreach (JsonElement order in json.GetProperty("orders").EnumerateArray())
        {
            if (order.GetProperty("type").GetString() == "stopMarket")
            {
                stops.TryAdd(order.GetProperty("createdTime").GetInt64(), Number(order.GetProperty("triggerPrice")));
            }

            if (order.GetProperty("side").GetString() == "buy")
            {
                buys++;
                if (order.GetProperty("status").GetString() != "filled")
                {
                    unfilled++;
                }
            }
        }

        List<Trade> trades = [];
        foreach (JsonElement p in json.GetProperty("positions").EnumerateArray())
        {
            // A trade still open at the end of the data is not counted.
            if (p.GetProperty("side").GetString() != "flat")
            {
                continue;
            }

            long opened = p.GetProperty("tsOpened").GetInt64();
            decimal price = p.GetProperty("avgPxOpen").GetDecimal();
            decimal size = Number(p.GetProperty("peakQuantity"));
            decimal net = decimal.Parse(p.GetProperty("realizedPnl").GetString()!.Split(' ')[0], CultureInfo.InvariantCulture);
            decimal risk = stops.TryGetValue(opened, out decimal stop) ? (price - stop) * size : 0m;
            trades.Add(new Trade(risk > 0m ? net / risk : 0m, net / (price * size) * 100m, At(opened), At(p.GetProperty("tsClosed").GetInt64())));
        }

        JsonElement account = json.GetProperty("currencies").EnumerateArray().First(c => c.GetProperty("currency").GetString() == "USDT");
        return new Outcome(trades, account.GetProperty("returnPercent").GetDecimal(), account.GetProperty("maxDrawdownPercent").GetDecimal(),
            account.GetProperty("totalCommissions").GetDecimal(), buys, unfilled);
    }

    private static DateTimeOffset At(long nanos) => DateTimeOffset.FromUnixTimeMilliseconds(nanos / 1_000_000);

    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();
}
