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
    "BTCUSDT": "binance-spot-BTCUSDT-4h-2024-2025.csv",
    "ETHUSDT": "binance-spot-ETHUSDT-4h-2024-2025.csv",
    "SOLUSDT": "binance-spot-SOLUSDT-4h-2024-2025.csv",
    "LINKUSDT": "binance-spot-LINKUSDT-4h-2024-2025.csv",
}
markets = list(files)
step = 4 * 3_600_000_000_000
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

# Independent raw second-moment calculation. Verify every target and every close-to-close NAV.
ns = range(len(markets))
gain = params["updateRate"]
means = [D(0)] * 4
second = [[D(0)]*4 for _ in ns]
units = [D(0)] * 4
cash = nav = peak_nav = usd["startingBalance"]
at = defaultdict(list)
for f in fills:
    at[f["eventTime"]].append(f)
    assert f["liquiditySide"] == "taker"
ticks = [D(instruments[m]["priceIncrement"]) for m in markets]
prices = [[bars[m][t]["close"] for m in markets] for t in grid]
brakes = []
scaled = skips = 0
for k, t in enumerate(grid):
    now = prices[k]
    last = prices[k-1] if k else now
    changes = [D(0)] * 4
    if t >= params["flattenAt"]:
        changes = [-u for u in units]
    elif k >= 169 and t % (6*step) == 0:
        # P = E[rr'] - E[r]E[r]' is equivalent to the central recursion in the plugin.
        cov = [[second[i][j] - means[i]*means[j] for j in ns] for i in ns]
        inv = [1/max(cov[i][i], D("0.000001")) for i in ns]
        active = [0 if last[i] <= prices[k-169][i] else
                  1 if last[i] > prices[k-43][i] else D("0.5") for i in ns]
        w = [inv[i] * active[i] / sum(inv) for i in ns]
        variance = 2190 * sum(w[i]*cov[i][j]*w[j] for i in ns for j in ns)
        factor = min(D("0.90"), params["annualScale"]**2 / variance) if variance > 0 else 0
        scaled += int(0 < factor < D("0.90"))
        stress = (1 - nav/peak_nav - params["drawdownStart"]) / (params["drawdownEnd"] - params["drawdownStart"])
        brake = D(1) - D("0.75") * min(1, max(0, stress)) if params["throttle"] else D(1)
        brakes.append(brake)
        for i, m in enumerate(markets):
            target = min(D("0.35"), w[i] * factor) * brake
            current = units[i] * last[i] / nav
            band = params["buffer"] * (1 + 2*target) * brake
            lower = max(0, target-band)
            upper = min(D("0.35") * brake, target+band)
            if not target:
                qty = D(0)
            elif lower <= current <= upper:
                qty = units[i]
                skips += 1
            else:
                qty = lots(m, (lower if current < lower else upper) * nav / last[i])
            if qty * last[i] < 25:
                qty = D(0)
            if not qty or abs(qty-units[i]) * last[i] >= 25:
                changes[i] = qty - units[i]

    expected = []
    for side in (-1, 1):
        available = max(D(0), cash - nav * D("0.05"))
        for i, m in enumerate(markets):
            if changes[i] * side <= 0:
                continue
            px = now[i] + side * ticks[i]
            qty = abs(changes[i])
            cost = px * (1 + instruments[m]["takerFee"])
            if side > 0:
                qty = lots(m, min(qty, available / cost))
                if qty * px < 10:
                    continue
                available -= qty * cost
            expected.append((m, "buy" if side == 1 else "sell", qty, px))
            units[i] += side * qty
            cash -= side * qty * px + (qty * px * instruments[m]["takerFee"]).quantize(unit)
            assert units[i] >= 0 and cash >= 0
    actual = sorted(at[t], key=lambda f: int(f["tradeId"].split("-")[-1]))
    assert expected == [(asset(f), f["side"], D(f["lastQty"]), D(f["lastPx"])) for f in actual], t
    nav = cash + sum(q*p for q, p in zip(units, now))
    assert nav == curve[k]["equity"], t
    peak_nav = max(peak_nav, nav)
    if k:
        ret = [now[i] / last[i] - 1 for i in ns]
        for i in ns:
            means[i] = (1-gain)*means[i] + gain*ret[i]
            for j in ns:
                second[i][j] = (1-gain)*second[i][j] + gain*ret[i]*ret[j]

print("Allocation days, scaled days, throttled days, minimum brake, in-band sleeves",
      len(brakes), scaled, sum(b < 1 for b in brakes), min(brakes), skips)
print("Total turnover", sum(turnover.values()), "fees", sum(charges.values()))
print("2024 closing equity", next(x["equity"] for x in curve if x["timestamp"] == 1735689600000000000))
assert sum(money(p["realizedPnl"]) for p in r["positions"]) == usd["totalPnl"]
