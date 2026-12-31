using System.Text.Json;
using Bytex.Core.Model.Primitives;

namespace FixedForFloating.Tool;

/// <summary>
/// Adds up a result from its own rows, with the starting balance and the fee of its configuration. It needs no market
/// data, so it shows that the figures agree with each other, not that the prices and funding rates are real. The split into windows comes from the
/// reported equity curve, of which only the last point and the drawdown are checked here.
/// </summary>
internal static class Accounts
{
    private const decimal Cent = 0.01m;

    /// <summary>The engine rounds commissions and payments to eight decimals.</summary>
    private const decimal Rounding = 0.00001m;

    public static async Task<int> VerifyAsync(string resultPath, string configPath, TextWriter output)
    {
        using JsonDocument resultFile = JsonDocument.Parse(await File.ReadAllBytesAsync(resultPath));
        using JsonDocument configFile = JsonDocument.Parse(await File.ReadAllBytesAsync(configPath));
        JsonElement result = resultFile.RootElement;
        JsonElement venue = configFile.RootElement.GetProperty("venues").EnumerateArray().Single();
        decimal start = Ledger.Amount(venue.GetProperty("startingBalances").EnumerateArray().Single());
        decimal charge = Ledger.Number(venue.GetProperty("fees"), "taker");
        JsonElement usdt = result.GetProperty("currencies").EnumerateArray().Single();
        List<Fill> fills = Ledger.ReadFills(result);
        List<Payment> payments = Ledger.ReadPayments(result);
        Curve curve = new(start, Ledger.ReadEquity(result));
        Checks checks = new(output);

        checks.Add(EveryOrderFilled(result), $"{fills.Count} fills, one for each order and of the quantity the order reports");
        decimal costs = fills.Sum(f => f.Commission);
        checks.Add(fills.TrueForAll(f => Math.Abs(f.Commission - (Math.Abs(f.Quantity) * f.Price * charge)) < Rounding), $"Every fill was charged {charge * 10_000m:0} bp of its value, {costs:0.00} USDT in total");

        Dictionary<string, decimal> held = new(StringComparer.Ordinal);
        decimal funding = payments.Sum(p => p.Amount);
        checks.Add(PaymentsFollowFills(payments, fills, held), $"Each of the {payments.Count} funding payments is the position the fills give x price x rate, {funding:0.00} USDT in total");

        decimal legs = -fills.Sum(f => f.Quantity * f.Price);
        bool sameLegs = true;
        foreach (JsonElement open in result.GetProperty("positions").EnumerateArray().Where(row => row.GetProperty("side").GetString() != "flat"))
        {
            // The only figure taken from the engine: what a leg that is still open had gained at the last price.
            decimal quantity = Ledger.Number(open, "quantity") * (open.GetProperty("side").GetString() == "long" ? 1m : -1m);
            legs += (quantity * Ledger.Number(open, "avgPxOpen")) + Ledger.Number(open, "unrealizedPnl");
            sameLegs &= held.Remove(Ledger.Symbol(open), out decimal left) && left == quantity;
        }

        checks.Add(sameLegs && held.Values.All(quantity => quantity == 0m) && Math.Abs(start + legs + funding - costs - curve.End) < Cent,
            $"{start:0.00} at the start {legs:+ 0.00;- 0.00} price legs {funding:+ 0.00;- 0.00} funding - {costs:0.00} costs = {curve.End:0.00} USDT, the final equity");

        (decimal money, decimal share) = curve.Drawdown();
        checks.Add(Math.Abs(money - Ledger.Number(usdt, "maxDrawdown")) < Cent && Math.Abs((share * 100m) - Ledger.Number(usdt, "maxDrawdownPercent")) < Rounding,
            $"Maximum drawdown on the {result.GetProperty("equityCurves").GetProperty("USDT").GetArrayLength()} points of the equity curve: {money:0.00} USDT, {share * 100m:0.00}%");

        Audit.PrintWindows(curve, fills, payments, checks);
        return checks.Finish();
    }

    private static bool EveryOrderFilled(JsonElement result)
    {
        Dictionary<string, decimal> filled = result.GetProperty("fills").EnumerateArray().GroupBy(Order).ToDictionary(rows => rows.Key, rows => rows.Sum(row => Ledger.Number(row, "lastQty")), StringComparer.Ordinal);
        List<JsonElement> orders = [.. result.GetProperty("orders").EnumerateArray()];
        return orders.Count == result.GetProperty("totalOrders").GetInt32() && filled.Count == orders.Count && result.GetProperty("fills").GetArrayLength() == orders.Count
            && orders.TrueForAll(order => filled.GetValueOrDefault(Order(order)) == Ledger.Number(order, "filledQuantity"));

        static string Order(JsonElement row) => row.GetProperty("clientOrderId").GetString()!;
    }

    /// <summary>Checks every payment and leaves the final position of each contract in <paramref name="held"/>.</summary>
    private static bool PaymentsFollowFills(List<Payment> payments, List<Fill> fills, Dictionary<string, decimal> held)
    {
        bool ok = true;
        Queue<Fill> due = new(fills);
        foreach (Payment payment in payments)
        {
            // A fill stamped at a settlement comes before the payment.
            Take(payment.Time);
            ok &= payment.Quantity == held.GetValueOrDefault(payment.Symbol) && Math.Abs(payment.Amount + (payment.Quantity * payment.Price * payment.Rate)) < Rounding;
        }

        Take(UnixNanos.MaxValue);
        return ok;

        void Take(UnixNanos until)
        {
            while (due.TryPeek(out Fill? fill) && fill.Time <= until)
            {
                held[fill.Symbol] = held.GetValueOrDefault(fill.Symbol) + due.Dequeue().Quantity;
            }
        }
    }
}
