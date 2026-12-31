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
    "BTC-USDT": "okx-spot-BTC-USDT-4h-2024-2025.csv",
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

# Reconstruct the spread bands and quote widths with only the earlier returns and spreads.
from decimal import ROUND_CEILING, ROUND_FLOOR

observations = {}
center, variance, tilt, age = D(0), D(0), 0, 0
moves = [D(0), D(0)]
rate, clip, base = params["rate"], params["clipBtc"], params["centerBtc"]
fee_gap = 10000 * abs(instruments[markets[0]]["makerFee"] - instruments[markets[1]]["makerFee"])
for index, t in enumerate(grid):
    prices = [bars[m][t]["close"] for m in markets]
    spread = 20000 * (prices[0] - prices[1]) / sum(prices)
    if index >= 72 and params["useSpread"]:
        gap = spread - center
        z = gap / max(D("0.5"), variance.sqrt())
        if abs(z) >= params["entryZ"] and abs(gap) > fee_gap:
            tilt = (1 if z > 0 else -1) * (2 if abs(z) >= 2*params["entryZ"] else 1)
            age = 0
        else:
            age += 1
            if age >= 3 or (1 if tilt > 0 else -1 if tilt < 0 else 0) * z <= params["releaseZ"]:
                tilt = 0
    observations[t] = (tilt, tuple(moves), index < 72 or t >= params["reduceFrom"])
    if index:
        variance = (1-rate) * (variance + rate * (spread-center)**2)
        center += rate * (spread-center)
        for i in (0, 1):
            moves[i] += rate * (abs(prices[i] / previous[i] - 1) - moves[i])
    else:
        center = spread
    previous = prices

for i, m in enumerate(markets):
    sent = [o for o in orders.values() if asset(o) == m]
    at = {o["createdTime"]: o for o in sent}
    assert len(at) == len(sent)
    maker = instruments[m]["makerFee"]
    tick = D(instruments[m]["priceIncrement"])
    held = high = D(0)
    active = None
    changes, amounts = Counter(), Counter()
    for t in grid:
        if active:
            price = D(active["price"])
            through = (bars[m][t]["low"] < price if active["side"] == "buy"
                       else bars[m][t]["high"] > price)
            if through:
                assert active["status"] == "filled" and active["tsLast"] == t
                f, = executions[active["clientOrderId"]]
                assert f["eventTime"] == t and f["liquiditySide"] == "maker"
                sign = 1 if f["side"] == "buy" else -1
                assert sign * (D(f["lastPx"])-price) <= 0
                held += sign * D(f["lastQty"])
                assert 0 <= held <= base + 2*clip
                high = max(high, held)
                amounts[f["side"] + " fee"] += money(f["commission"])
                active = None

        tilt, moves, drain = observations[t]
        goal = D(0) if drain else base + (-tilt if i == 0 else tilt) * clip
        distance = goal - held
        need = distance != 0 and (drain or abs(distance) > clip / 4)
        if need:
            side = "buy" if distance > 0 else "sell"
            mult = 1 if distance > 0 else -1
            qty = abs(distance) if drain else min(clip, abs(distance))
            skew = max(-1, min(1, (held - base) / (2*clip)))
            width = max(2*maker + D("0.0002"), maker + D("0.4") * moves[i])
            mark = bars[m][t]["close"]
            offset = tick if drain else mark * max(maker, width * (1 + mult*skew/D(2)))
            level = (mark - mult * offset) / tick
            px = tick * level.to_integral_value(rounding=ROUND_FLOOR if mult > 0 else ROUND_CEILING)
            assert mult * (mark - px) > 0
        if active:
            if not need:
                reason = "withdraw"
            elif side != active["side"] or qty != D(active["quantity"]):
                reason = "target"
            elif t - active["createdTime"] >= params["maxQuoteBars"]*step:
                reason = "age"
            elif abs(px - D(active["price"])) >= max(2*tick, offset/4):
                reason = "drift"
            else:
                assert t not in at
                continue
            assert active["status"] == "canceled" and active["tsLast"] == t
            changes[reason] += 1
            amounts["canceled"] += D(active["price"]) * D(active["quantity"])
            if need:
                amounts["replaced"] += px * qty
            active = None
        assert need == (t in at)
        if need:
            active = at[t]
            assert active["type"] == "limit" and active["side"] == side
            assert D(active["price"]) == px and D(active["quantity"]) == qty
            assert active["tsLast"] > t
    assert active is None and held == 0
    print(m, "orders", len(sent), "max BTC", high, "cancels", changes, "USDT", amounts)
    print(Counter((o["side"], o["status"]) for o in sent))
