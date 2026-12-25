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
    "SOLUSDT": "binance-spot-SOLUSDT-4h-2024-2025.csv",
    "ETHUSDT": "binance-spot-ETHUSDT-4h-2024-2025.csv",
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

# Independent recurrence using Decimal.ln and P - (P H') (P H')' / S.
# Recreate the entire order stream from the lagged forecasts, including every rounded quantity.
sol, eth = markets
a, b, aa, ab, bb = D(0), D(1), params["measurementNoise"], D(0), D("0.04")
s0, e0 = (bars[m][grid[0]]["close"] for m in markets)
energy, forecasts, betas = D(1), {}, []
for i, t in enumerate(grid[1:], 1):
    if t >= params["flattenAt"]:
        break
    s, e = (bars[m][t]["close"] for m in markets)
    x, y = (e / e0).ln(), (s / s0).ln()
    aa += params["alphaNoise"]
    bb += params["betaNoise"]
    u, v = aa + ab * x, ab + bb * x
    variance = params["measurementNoise"] + u + x * v
    residual = y - a - b * x
    z = residual / variance.sqrt()
    if i >= params["warmup"] and t + step < params["flattenAt"]:
        forecasts[t + step] = (s, e, b, bb.sqrt(), z, energy)
        betas.append(b)
    a, b = a + u * residual / variance, b + v * residual / variance
    aa, ab, bb = aa - u*u/variance, ab - u*v/variance, bb - v*v/variance
    assert aa > 0 and bb > 0 and aa*bb > ab*ab
    energy += D("0.06") * (z*z - energy)

def mean(values):
    return sum(values) / len(values)


changes = [y-x for x, y in zip(betas, betas[1:])]
print("Forecasts, beta mean/min/max, signed and absolute mean change",
      len(betas), mean(betas), min(betas), max(betas), mean(changes), mean(list(map(abs, changes))))
expected, held, ages, entries, exits = [], {}, 0, Counter(), Counter()
for t, (s, e, beta, error, z, power) in forecasts.items():
    risk = ("variance" if power >= params["varianceLimit"] else
            "shock" if abs(z) >= params["stopZ"] else
            "beta" if beta <= 2*error or beta > 3 else None)
    if held:
        ages += 1
        reason = risk or ("reversion" if direction * z >= -params["exitZ"] else
                          "age" if ages >= params["maxBars"] else None)
        if reason:
            exits[reason] += 1
            expected.extend((t, symbol, "sell", qty) for symbol, qty in held.items())
            held.clear()
    elif not risk and abs(z) >= params["entryZ"]:
        direction = 1 if z < 0 else -1
        entries[sol if direction > 0 else eth] += 1
        shift = direction * D("0.30") / max(1, beta)
        weights = [D("0.35") + shift, D("0.35") - beta * shift]
        held = {m: lots(m, params["capital"] * w / price)
                for m, w, price in zip(markets, weights, (s, e))}
        ages = 0
        expected.extend((t, symbol, "buy", qty) for symbol, qty in held.items())

if held:
    expected.extend((params["flattenAt"], m, "sell", q) for m, q in held.items())
    exits["cutoff"] += 1
assert expected == [(f["eventTime"], asset(f), f["side"], D(f["lastQty"])) for f in fills]
for f in fills:
    assert f["liquiditySide"] == "taker"
    sign = 1 if f["side"] == "buy" else -1
    assert D(f["lastPx"]) == bars[asset(f)][f["eventTime"]]["close"] + sign * D("0.01")
pairs = Counter()
for p in r["positions"]:
    pairs[p["tsOpened"]] += money(p["realizedPnl"])
assert sum(pairs.values()) == usd["totalPnl"]
print("Overweight", entries, "exits", exits, "profitable pairs", sum(x > 0 for x in pairs.values()))
print("Pair extremes", min(pairs.values()), max(pairs.values()))
