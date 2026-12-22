#:property PublishAot=false

// Check the archived account directly with only the .NET SDK. Verify.cs separately checks
// the strategy and market data. Rows with equal times put fills before funding, as in this run.
using System.Globalization;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const long Hour = 3_600_000_000_000L;
const decimal Unit = 0.00000001m;
const string Path = "examples/community/ajarne-above-water/result.json";
using FileStream file = File.OpenRead(Path);
using JsonDocument doc = JsonDocument.Parse(file);
JsonElement root = doc.RootElement;
JsonElement stats = root.GetProperty("currencies").EnumerateArray().Single();
Check(Text(stats, "currency") == "USDT" && Number(stats, "startingBalance") == 100_000m, "Unexpected account.");
Check(Rows("faultedStrategies").Count() == 0 && Rows("liquidations").Count() == 0 &&
    Rows("moduleCharges").Count() == 0, "Unexpected exception, liquidation or charge.");

var orders = Rows("orders").ToDictionary(o => Text(o, "clientOrderId"));
var filled = new Dictionary<string, decimal>();
var held = new Dictionary<string, decimal>();
var trades = Rows("fills").OrderBy(f => f.GetProperty("eventTime").GetInt64()).ToArray();
var tradeIds = new HashSet<string>();
decimal cash = 100_000m, fees = 0m, funding = 0m;
int next = 0, payments = 0;
foreach (JsonElement row in Rows("funding").OrderBy(r => r.GetProperty("timestamp").GetInt64()))
{
    ApplyFills(row.GetProperty("timestamp").GetInt64());
    string key = Text(row, "marketKey");
    decimal size = held.GetValueOrDefault(key);
    Check(size != 0m && size == Number(row, "quantity"), $"Incorrect funding inventory on {key}.");
    decimal amount = Number(row, "amount");
    Check(Text(row, "currency") == "USDT" &&
        Math.Abs(amount + size * Number(row, "price") * Number(row, "rate")) <= Unit, $"Incorrect funding on {key}.");
    funding += amount;
    payments++;
}

ApplyFills(long.MaxValue);
// A chain begins at 01:00 UTC. Every subsequent quote replaces the remainder
// immediately after cancellation. An adjustment ends at 03:00. A full exit, or a cut back to the volume cap, can continue
// until 23:00. The report does not name the cuts, so any chain that starts by reducing the position it finds may do so.
const long Day = 24 * Hour;
int initial = 0, replaced = 0, changed = 0, residuals = 0;
var inventory = new Dictionary<string, decimal>();
foreach (var chain in orders.Values.GroupBy(o => (Market: Text(o, "marketKey"), Day: Time(o) / Day))
    .OrderBy(g => g.Key.Day))
{
    string market = chain.Key.Market;
    string? direction = null;
    long expected = chain.Key.Day * Day + Hour;
    long deadline = expected + 2 * Hour;
    decimal left = 0m, priorPrice = 0m;
    foreach (JsonElement order in chain.OrderBy(Time))
    {
        string id = Text(order, "clientOrderId"), side = Text(order, "side"), status = Text(order, "status");
        long time = Time(order);
        decimal quantity = decimal.Parse(Text(order, "quantity"));
        decimal price = decimal.Parse(Text(order, "price"));
        decimal matched = filled.GetValueOrDefault(id);
        Check(Text(order, "type") == "limit" && Text(order, "timeInForce") == "gtc" &&
            status is "filled" or "canceled", $"Unexpected limit on {id}.");
        Check(time == expected && order.GetProperty("tsLast").GetInt64() == time + Hour,
            $"Unexpected order duration on {id}.");
        Check(quantity > 0m && price > 0m && side is "buy" or "sell", $"Invalid quote on {id}.");
        Check(matched == decimal.Parse(Text(order, "filledQuantity")), $"Fill total differs on {id}.");
        int sign = side == "buy" ? 1 : -1;
        if (direction is null)
        {
            initial++;
            direction = side;
            if (inventory.GetValueOrDefault(market) * sign < 0m)
            {
                deadline = expected + 22 * Hour;
            }
        }
        else
        {
            Check(left > 0m && direction == side && quantity == left, $"Invalid replacement on {id}.");
            replaced++;
            if (price != priorPrice)
            {
                changed++;
            }
        }

        expected += Hour;
        Check(expected <= deadline, $"Trading window exceeded on {id}.");
        priorPrice = price;
        left = quantity - matched;
        Check(left >= 0m && (left == 0m) == (status == "filled"), $"Inconsistent order state on {id}.");
        inventory[market] = inventory.GetValueOrDefault(market) + sign * matched;
    }

    if (left > 0m)
    {
        residuals++;
    }
}

Check(initial == 3911 && replaced == 423, "Unexpected initial or replacement order count.");
Check(held.Values.All(v => v == 0m) && root.GetProperty("trades").GetProperty("openPositions").GetInt32() == 0,
    "Inventory left open.");
cash += funding - fees;
Check(fees == Number(stats, "totalCommissions"), "Fee total differs.");
Check(Math.Abs(cash - Number(stats, "endingBalance")) <= Unit, "Cash does not match the report.");

decimal peak = 100_000m, drawdown = 0m, equity = 0m, split = 0m;
long previous = -1;
long january = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() * 1_000_000_000L;
foreach (JsonElement mark in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
{
    long timestamp = mark.GetProperty("timestamp").GetInt64();
    Check(timestamp > previous, "Out-of-order equity points.");
    previous = timestamp;
    equity = Number(mark, "equity");
    peak = Math.Max(peak, equity);
    drawdown = Math.Max(drawdown, (peak - equity) / peak);
    if (timestamp == january)
    {
        split = equity;
    }
}

Check(Math.Abs(equity - cash) <= Unit && split > 0m, "Missing or inconsistent equity marks.");
Check(Math.Abs(100m * drawdown - Number(stats, "maxDrawdownPercent")) <= Unit, "Drawdown differs.");
Check(orders.Count == 4334 && trades.Length == 4657 && payments == 108860 && Math.Abs(cash - 5525387.31196792m) <= Unit,
    "Unexpected reference totals.");
Console.WriteLine($"All fills were maker trades in the following hour. {initial:N0} initial orders and {replaced} replacements matched.");
Console.WriteLine($"{changed} replacements changed price. {residuals} chains ended with a canceled remainder.");
Console.WriteLine($"{orders.Count:N0} orders, {trades.Length:N0} fills and {payments:N0} funding payments reconciled.");
Console.WriteLine($"Fees {fees:N2} USDT, net funding {funding:N2} USDT. Final cash {cash:N2} USDT, drawdown {drawdown:P2}.");
Console.WriteLine($"January 2025 opening equity {split:N2} USDT. Return through November 2026 {cash / split - 1m:P2}.");

void ApplyFills(long through)
{
    while (next < trades.Length && trades[next].GetProperty("eventTime").GetInt64() <= through)
    {
        JsonElement fill = trades[next++];
        string id = Text(fill, "clientOrderId"), key = Text(fill, "marketKey"), side = Text(fill, "side");
        JsonElement order = orders[id];
        Check(tradeIds.Add(Text(fill, "tradeId")), "Duplicate fill.");
        Check(key == Text(order, "marketKey") && side == Text(order, "side") &&
            fill.GetProperty("eventTime").GetInt64() == order.GetProperty("createdTime").GetInt64() + Hour, $"Invalid fill on {id}.");
        decimal qty = decimal.Parse(Text(fill, "lastQty")), price = decimal.Parse(Text(fill, "lastPx"));
        Check(Text(fill, "liquiditySide") == "maker" && price == decimal.Parse(Text(order, "price")),
            $"Unexpected liquidity or execution price on {id}.");
        decimal signed = side switch { "buy" => qty, "sell" => -qty, _ => throw new InvalidDataException(side) };
        string[] cost = Text(fill, "commission").Split(' ');
        decimal fee = decimal.Parse(cost[0]);
        Check(cost is [_, "USDT"] && qty > 0m && price > 0m && Math.Abs(qty * price * 0.001m - fee) <= Unit,
            $"Invalid price, size or fee on {id}.");
        filled[id] = filled.GetValueOrDefault(id) + qty;
        held[key] = held.GetValueOrDefault(key) + signed;
        cash -= signed * price;
        fees += fee;
    }
}

static long Time(JsonElement order) => order.GetProperty("createdTime").GetInt64();
JsonElement.ArrayEnumerator Rows(string name) => root.GetProperty(name).EnumerateArray();
static string Text(JsonElement row, string key) => row.GetProperty(key).GetString() ?? throw new InvalidDataException(key);
static decimal Number(JsonElement row, string key) => row.GetProperty(key).GetDecimal();
static void Check(bool success, string message)
{
    if (!success)
    {
        throw new InvalidDataException(message);
    }
}
