"""Independent checks for this specific replay. Use python 3.11+ without -O, as in README.md."""

import csv
import hashlib
import json
import re
import sys
from collections import Counter, defaultdict
from decimal import Decimal as D, getcontext
from pathlib import Path

if not __debug__:
    raise RuntimeError("Assertions must be enabled")

getcontext().prec = 40
example = Path(__file__).resolve().parent
tmp, first, repeat = map(Path, sys.argv[1:])
config = json.loads((example / "backtest.json").read_bytes(), parse_float=D)
params = config["strategies"][0]["payload"]
leaf = Path(config["engine"]["runId"]) / "result.json"


def cleaned(path):
    raw, count = re.subn(rb'^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]*\r?\n',
                         b"", path.read_bytes(), flags=re.M)
    assert count == 3
    return raw


raw = cleaned(first / leaf)
assert raw == cleaned(repeat / leaf)
assert raw.replace(b"\r\n", b"\n") == cleaned(example / "result.json").replace(b"\r\n", b"\n")
print("Run digest excluding three timing lines", hashlib.sha256(raw).hexdigest())
r = json.loads(raw, parse_float=D)
usd = next(c for c in r["currencies"] if c["currency"] == "USDT")
fees = {v["venue"]: v["fees"] for v in config["venues"]}
orders = {o["clientOrderId"]: o for o in r["orders"]}
fills = r["fills"]
assert len(fills) >= 25 and len(orders) == r["totalOrders"]
assert not r["faultedStrategies"] and not r["trades"]["openPositions"]
assert not r["liquidations"] and not r["funding"] and not r["participation"]["boundedFills"]
assert all(o["status"] in ("filled", "canceled", "expired") for o in orders.values())
assert all(p["side"] == "flat" and D(p["quantity"]) == 0 for p in r["positions"])
assert r["trades"]["closedPositions"] == len(r["positions"])

files = {
    "ETHUSDT": "binance-spot-ETHUSDT-1h-2025.csv",
    "ETHUSDT-PERP": "binance-usdm-ETHUSDT-1h-2025.csv",
}
markets = list(files)
step = 1 * 3_600_000_000_000
grid = list(range(config["start"], config["end"] + 1, step))
assert r["iterations"] == len(grid) * len(files)
bars, instruments = {}, {}
for symbol, filename in files.items():
    with (tmp / filename).open(newline="", encoding="ascii") as stream:
        rows = list(csv.DictReader(stream))
    assert [int(b["timestamp"]) * 10**6 for b in rows] == grid
    bars[symbol] = {t: {k: D(b[k]) for k in ("open", "high", "low", "close")}
                    for t, b in zip(grid, rows)}
    instruments[symbol] = json.loads((tmp / (symbol + ".json")).read_bytes(), parse_float=D)


def money(amount):
    value, currency = amount.split()
    assert currency == "USDT"
    return D(value)


def asset(row):
    return row["marketKey"].split("/")[-1]


def lots(symbol, units):
    lot = D(instruments[symbol]["sizeIncrement"])
    return units - units % lot


gross, charges, counts, inventory, turnover = (Counter() for _ in range(5))
executions = defaultdict(list)
unit = D("0.00000001")
for f in fills:
    sym = asset(f)
    o = orders[f["clientOrderId"]]
    executions[f["clientOrderId"]].append(f)
    assert f["marketKey"] == o["marketKey"] and f["side"] == o["side"]
    assert o["createdTime"] <= f["eventTime"] <= o["tsLast"]
    side = 1 if f["side"] == "buy" else -1
    qty, price = D(f["lastQty"]), D(f["lastPx"])
    assert qty == lots(sym, qty) and qty > 0 and price > 0
    assert price % D(instruments[sym]["priceIncrement"]) == 0
    inventory[sym] += side * qty
    assert (inventory[sym] <= 0 if sym.endswith("-PERP") else inventory[sym] >= 0)
    notional = (price * qty).quantize(unit)
    rate = fees[f["marketKey"].split("/")[1]][f["liquiditySide"]]
    commission = money(f["commission"])
    assert commission == (rate * notional).quantize(unit)
    gross[sym] -= side * notional
    turnover[sym] += notional
    charges[sym] += commission
    counts[sym] += 1

for key, o in orders.items():
    assert sum(D(f["lastQty"]) for f in executions[key]) == D(o["filledQuantity"])
    assert (o["status"] == "filled") == (D(o["filledQuantity"]) == D(o["quantity"]))

for sym in markets:
    assert inventory[sym] == 0
    print(sym, "fills", counts[sym], "turnover", turnover[sym], "gross", gross[sym],
          "fees", charges[sym], "net", gross[sym] - charges[sym])
assert sum(charges.values()) == usd["totalCommissions"]
assert abs(sum(gross.values()) - sum(charges.values()) - usd["totalPnl"]) <= unit * len(fills)
assert usd["startingBalance"] + usd["totalPnl"] == usd["endingBalance"]
peak = usd["startingBalance"]
dd = pct = D(0)
curve = r["equityCurves"]["USDT"]
assert [x["timestamp"] for x in curve] == grid and curve[-1]["equity"] == usd["endingBalance"]
for point in curve:
    peak = max(peak, point["equity"])
    dd = max(dd, peak - point["equity"])
    pct = max(pct, 100 * (peak - point["equity"]) / peak)
assert dd == usd["maxDrawdown"] and abs(pct - usd["maxDrawdownPercent"]) < D("1e-18")
print("Orders, fills, closed positions", len(orders), len(fills), len(r["positions"]))
print("Ending USDT, net, fees, drawdown USDT and %", usd["endingBalance"], usd["totalPnl"],
      usd["totalCommissions"], dd, pct)

# Simulate the prior-only decisions independently. The audited sample has full paired entries.
spot, perp = markets
s, p = [[bars[m][t]["close"] for t in grid] for m in markets]
basis = [10000 * (b/a-1) for a, b in zip(s, p)]
squared = [D(0)] + [(b/a-1)**2 for a, b in zip(s, s[1:])]
hurdle = 20000 * sum(instruments[m]["makerFee"] for m in markets)
entry_orders = defaultdict(list)
for o in orders.values():
    if (asset(o) == spot) == (o["side"] == "buy"):
        entry_orders[o["createdTime"]].append(o)
    if o["type"] == "limit":
        m = asset(o)
        sign = 1 if o["side"] == "buy" else -1
        offset = params["spotTicks" if m == spot else "perpTicks"] * D(instruments[m]["priceIncrement"])
        price = bars[m][o["createdTime"]]["close"] - sign * offset
        assert D(o["price"]) == price and o["tsLast"] == o["createdTime"] + step
        path = bars[m][o["tsLast"]]
        through = path["low"] < price if sign == 1 else path["high"] > price
        assert through == (o["status"] == "filled")

opens, closes = {}, {}
start = None
blocked = -1
gaps = []
for i in range(72, len(grid)):
    t = grid[i]
    if i <= blocked or t >= params["flattenAt"]:
        continue
    history = basis[i-72:i]
    fair = sum(history) / 72
    sd = (sum((b - fair)**2 for b in history) / 72).sqrt()
    rms = (sum(squared[i-24:i]) / 24).sqrt()
    gap = basis[i] - fair
    if start is None:
        if rms < params["entryRms"] and basis[i] > 0 and gap > hurdle and gap >= params["entryZ"]*sd:
            budget = params["legBudget"] * params["volBudget"] / max(params["volBudget"], rms)
            qty = lots(perp, budget / max(s[i], p[i] + params["perpTicks"]*D(instruments[perp]["priceIncrement"])))
            assert len(entry_orders[t]) == 2
            assert all(o["status"] == "filled" and D(o["quantity"]) == qty for o in entry_orders[t])
            start = i
            opens[t] = qty
            gaps.append(gap)
    else:
        reason = ("vol" if rms >= params["panicRms"] else
                  "age" if i-start-1 >= params["maxHours"] else
                  "compression" if gap <= 0 else None)
        if reason:
            closes[grid[start]] = (t, reason)
            if reason == "compression":
                blocked = i + 1
            start = None
assert set(opens) == set(entry_orders) == set(closes)

# Long S, short F. Split gross cash flow into the paired change in the dollar spread
# at decision times and the difference caused by actual execution, including legging.
by_key = {(o["createdTime"], asset(o), o["side"]): o for o in orders.values()}
assert len(by_key) == len(orders)
totals, reasons, fee_split = Counter(), Counter(), Counter()
for t, qty in opens.items():
    u, reason = closes[t]
    reasons[reason] += 1
    marked = qty * ((bars[perp][t]["close"] - bars[spot][t]["close"]) -
                    (bars[perp][u]["close"] - bars[spot][u]["close"]))
    actual = cost = D(0)
    rescued = False
    for m, first_side, last_side in [(spot, "buy", "sell"), (perp, "sell", "buy")]:
        for ts, side in ((t, first_side), (u, last_side)):
            o = by_key[ts, m, side]
            if o["status"] == "canceled":
                assert ts == u and reason == "compression"
                o = by_key[u + step, m, side]
                assert o["type"] == "market"
                rescued = True
            f, = executions[o["clientOrderId"]]
            assert D(f["lastQty"]) == qty
            actual += qty * D(f["lastPx"]) * (1 if side == "sell" else -1)
            cost += money(f["commission"])
            fee_split[m, f["liquiditySide"]] += money(f["commission"])
    totals["decision spread"] += marked
    totals["execution difference"] += actual - marked
    totals["gross"] += actual
    totals["net"] += actual - cost
    totals["profitable"] += int(actual > cost)
    totals["entry spot"] += qty * bars[spot][t]["close"]
    print(t, reason, "rescue" if rescued else "paired", marked, actual, cost, actual-cost)
assert totals["gross"] == sum(gross.values()) and totals["net"] == usd["totalPnl"]
assert sum(money(p["realizedPnl"]) for p in r["positions"]) == usd["totalPnl"]
print("Basis hurdle and qualifying gaps in bp", hurdle, min(gaps), max(gaps))
print("Exit decisions", reasons, "fee split", fee_split)
print(totals, "fees in bp on entry spot", 10000 * sum(charges.values()) / totals["entry spot"])
