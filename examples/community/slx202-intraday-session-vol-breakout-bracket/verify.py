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
assert not r["liquidations"] and not r["funding"] and r["participation"]["boundedFills"] == 1
assert all(o["status"] in ("filled", "canceled", "expired") for o in orders.values())
assert all(p["side"] == "flat" and D(p["quantity"]) == 0 for p in r["positions"])
assert r["trades"]["closedPositions"] == len(r["positions"])

files = {
    "AVAXUSDT": "binance-spot-AVAXUSDT-1h-2025.csv",
    "ETHUSDT": "binance-spot-ETHUSDT-1h-2025.csv",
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
    bars[symbol] = {t: {k: D(b[k]) for k in ("open", "high", "low", "close", "volume")}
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

# Recreate the bracket decisions and independently walk the eligible sessions in integer ticks.
from decimal import ROUND_CEILING


def session(t):
    return (t - 1) // (8 * step) * 8 * step


def name(start):
    return ("Asia", "Europe", "US")[(start // (8*step)) % 3]


def walk(candle, tick):
    op, hi, lo, close = [int(candle[k] / tick) for k in ("open", "high", "low", "close")]
    a, b = (hi, lo) if hi-op < op-lo or (hi-op == op-lo and close < op) else (lo, hi)
    yield op
    for x, y in ((op, a), (a, b), (b, close)):
        inc = 1 if y > x else -1
        yield from range(x + inc, y + inc, inc)


def simulate(m, start, tick, parent, initial, limit, distance):
    trigger = D(parent.get("triggerPrice", 0))
    cap = D(parent["price"])
    stop = initial
    entered = fired = False
    qty = D(0)
    raises = 0
    for hour in range(3, 9):
        t = start + hour*step
        candle = bars[m][t]
        for j, n in enumerate(walk(candle, tick)):
            px = n * tick
            if not entered:
                if hour == 8:
                    return [], stop, raises
                aggressive = False
                if trigger and not fired:
                    if px < trigger:
                        continue
                    fired = True
                    aggressive = px <= cap
                if not aggressive and px >= cap:
                    continue
                qty = min(D(parent["quantity"]), lots(m, candle["volume"] / 100))
                entered = (t, px if aggressive else cap, qty)
                if qty < D(parent["quantity"]):
                    # A partial parent releases its children only when the remainder is canceled at this close.
                    break
            if px <= stop:
                return [entered, (t, px if j == 0 else stop, qty)], stop, raises
            if px > limit:
                return [entered, (t, limit, qty)], stop, raises
        if entered and hour < 8 and params["trail"] and candle["close"] >= initial + D("1.5")*distance:
            candidate = candle["close"] - distance
            if candidate > stop:
                stop = candidate
                raises += 1
    return [entered, (t, candle["close"] - tick, qty)], stop, raises


groups, trades = defaultdict(list), defaultdict(list)
stats = defaultdict(Counter)
for o in orders.values():
    start = session(o["createdTime"])
    assert o["tsLast"] <= start + 8*step
    groups[asset(o), start].append(o)
    stats[name(start)][o["status"]] += 1
for f in fills:
    start = session(f["eventTime"])
    trades[asset(f), start].append(f)
    stat = stats[name(start)]
    stat["fills"] += 1
    stat["fees"] += money(f["commission"])
    stat["gross"] += D(f["lastQty"])*D(f["lastPx"])*(1 if f["side"] == "sell" else -1)
for position in r["positions"]:
    start = session(position["tsOpened"])
    assert session(position["tsClosed"]) == start
    stats[name(start)]["positions"] += 1
    stats[name(start)]["net"] += money(position["realizedPnl"])

expected_groups = set()
for m in markets:
    tick = D(instruments[m]["priceIncrement"])
    fee = instruments[m]["takerFee"]

    def up(x):
        return (x / tick).to_integral_value(rounding=ROUND_CEILING) * tick

    for k in range(0, len(grid), 8):
        start = grid[k] - step
        if k < 25:
            continue
        window = [bars[m][t] for t in grid[k-25:k]]
        rv = sum((b["close"]/a["close"] - 1)**2 for a, b in zip(window, window[1:]))
        sigma = (rv / 3).sqrt()
        width = window[-1]["close"] * sigma
        previous = max(x["high"] for x in window[-8:]) - min(x["low"] for x in window[-8:])
        a, b = bars[m][grid[k]], bars[m][grid[k+1]]
        opening = a["high"] - a["low"]
        if not (D("0.004") <= sigma <= D("0.06") and 0 < opening <= width
                and previous <= params["compression"] * width):
            continue
        trigger = a["high"] + up(width * D("0.05"))
        retest = b["close"] >= trigger
        if not retest and (b["high"] >= trigger or b["close"] < (a["high"] + a["low"])/2):
            continue
        pivot = a["high"] if retest else trigger
        risk = up(max(opening, width/2))
        collar = D(0) if retest else up(risk / 10)
        worst = pivot + collar
        limit = pivot + up(params["reward"]*risk)
        size = lots(m, min(params["riskUsdt"] / (risk + collar + tick + 2*worst*fee),
                           params["capUsdt"] / (worst*(1 + fee))))
        key = m, start
        expected_groups.add(key)
        bracket = [o for o in groups[key] if o["type"] != "market"]
        assert len(bracket) == 3
        assert all(o["createdTime"] == start + 2*step and o["timeInForce"] == "gtd" for o in bracket)
        parent, = [o for o in bracket if o["side"] == "buy"]
        stop, = [o for o in bracket if o["type"] == "stopMarket"]
        tp, = [o for o in bracket if o["side"] == "sell" and o["type"] == "limit"]
        assert D(parent["quantity"]) == size and D(parent["price"]) == worst
        assert parent["type"] == ("limit" if retest else "stopLimit")
        assert retest or D(parent["triggerPrice"]) == trigger
        assert D(tp["price"]) == limit
        expected, last_stop, raises = simulate(m, start, tick, parent, pivot-risk, limit, risk)
        actual = sorted(trades[key], key=lambda f: int(f["tradeId"].split("-")[-1]))
        assert expected == [(f["eventTime"], D(f["lastPx"]), D(f["lastQty"])) for f in actual], (key, expected, actual)
        assert D(stop["triggerPrice"]) == last_stop
        stat = stats[name(start)]
        stat["brackets"] += 1
        stat["raises"] += raises
        stat["trailed"] += int(raises > 0)
        if actual:
            stat[parent["type"] + " entries"] += 1
            assert [f["side"] for f in actual] == ["buy", "sell"]
            assert D(stop["quantity"]) == D(tp["quantity"]) == D(parent["filledQuantity"])
            stat["partial"] += int(parent["status"] == "canceled")
            exit_order = orders[actual[1]["clientOrderId"]]
            stat[exit_order["type"] + " exits"] += 1
            assert sum(o["status"] == "filled" for o in groups[key] if o["side"] == "sell") == 1
        else:
            assert parent["tsLast"] == start + 7*step and all(o["status"] == "canceled" for o in bracket)
            stat["unfilled"] += 1
assert set(groups) == expected_groups and set(trades) == expected_groups
for label in ("Asia", "Europe", "US"):
    stat = stats[label]
    print(label, stat)
    assert stat["gross"] - stat["fees"] == stat["net"]
assert sum(x["net"] for x in stats.values()) == usd["totalPnl"]
