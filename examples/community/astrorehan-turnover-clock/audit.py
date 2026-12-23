"""Decimal reference model. Run from the repository root with Python 3.11+."""
from datetime import date, datetime, timedelta, timezone
from decimal import Decimal as D
from functools import cache
import csv
import json

from run import CASES, EX, config

DAY = timedelta(days=1)
UNIT = D("0.00000001")
STEPS = {"BTC": D(".00001"), "ETH": D(".0001"), "LTC": D(".001"), "XRP": D(".1")}


@cache
def daily(asset):
    with (EX / "obj" / (asset + "USDT.csv")).open() as f:
        return {date.fromisoformat(row[0]) + DAY: tuple(map(D, row[1:])) for row in csv.reader(f)}


@cache
def hourly():
    """Check every reconstructed day and keep its final hour as an alternate fill range."""
    last = {}
    with (EX / "obj/hours.csv").open() as f:
        group = []
        for row in csv.reader(f):
            end = datetime.fromtimestamp(int(row[0]) // 1000 + 3600, timezone.utc)
            group.append(tuple(map(D, row[1:])))
            if end.hour == 0:
                assert len(group) == 24
                o, h, l, c, v = zip(*group)
                assert (o[0], max(h), min(l), c[-1], sum(v)) == daily("BTC")[end.date()], end
                last[end.date()] = group[-1]
                group = []
    assert not group and len(last) == 1097
    return last


def long_target(window, rule, shift=0):
    prices = [row[3] for row in window]
    if rule == "hold":
        return True
    if prices[-1] <= prices[0] or rule == "trend":
        return prices[-1] > prices[0]
    returns = [b / a - 1 for a, b in zip(prices, prices[1:])]
    weights = [row[3] * row[4] for row in window[1:]]
    weights = weights[-shift:] + weights[:-shift]

    def impact(sign):
        selected = [(sign * r, w) for r, w in zip(returns, weights) if sign * r > 0]
        if selected:
            return sum(r for r, w in selected) / sum(w for r, w in selected)
        return None

    up, down = impact(1), impact(-1)
    return up is not None and down is not None and ((up > down) != (rule == "opposite"))


def model(name, weekday=0, shift=None, extreme=D(".5")):
    spec = config(name)["strategies"][0]["payload"]
    asset = spec["series"].split("/")[2][:-4]
    rows = daily(asset)
    fills = hourly() if name.startswith("hour") else rows
    fee = D(".003") if name.endswith("stress") else D(".001")
    tick = D(".00001") if asset == "XRP" else D(".01")
    first, end = (date.fromisoformat(spec[k][:10]) for k in ("firstSignal", "liquidateAt"))
    if shift is None:
        shift = int(spec["rule"] == "shift")
    t = first + DAY * ((weekday - first.weekday()) % 7)
    orders = []
    quantity = D(0)
    cash = D(10000)
    while t < end:
        window = [rows[t - i * DAY] for i in range(28, -1, -1)]
        want = long_target(window, spec["rule"], shift)
        execution = t + spec["lag"] * DAY
        if execution >= end:
            break
        if want != bool(quantity):
            orders.append((execution, "buy" if want else "sell"))
            quantity = int(want)
        t += 7 * DAY
    if quantity:
        orders.append((end, "sell"))

    ledger = []
    for t, side in orders:
        _, high, low, close, volume = fills[t]
        buy = side == "buy"
        px = (close + extreme * ((high if buy else low) - close)).quantize(tick)
        if buy:
            quantity = (D(2000) / close // STEPS[asset]) * STEPS[asset]
        assert 0 < quantity <= volume / 100
        value = (quantity * px).quantize(UNIT)
        commission = (value * fee).quantize(UNIT)
        cash += (-value if buy else value) - commission
        ledger.append((t, side, quantity, px, commission))
    return cash, ledger


def read(path):
    doc = json.loads(path.read_text(), parse_float=D)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del doc[key]
    return doc


def check(name):
    result = read(EX / "obj" / name / "turnover-btc/result.json")
    if name in ("base", "repeat"):
        assert result == read(EX / "result.json")
    cash, ledger = model(name)
    assert all(f["eventTime"] % 86_400_000_000_000 == 0 for f in result["fills"])
    actual = [(datetime.fromtimestamp(f["eventTime"] // 10**9, timezone.utc).date(),
               f["side"], D(f["lastQty"]), D(f["lastPx"]), D(f["commission"].split()[0]))
              for f in result["fills"]]
    assert not result["faultedStrategies"] and len(actual) == result["totalOrders"] == len(ledger)
    for a, b in zip(actual, ledger):
        assert a == b, (name, a, b)
    quote = next(c for c in result["currencies"] if c["currency"] == "USDT")
    assert quote["endingBalance"] == cash, (name, quote["endingBalance"], cash)
    assert all(c["endingBalance"] == 0 for c in result["currencies"] if c is not quote)
    assert quote["totalCommissions"] == sum(x[-1] for x in ledger)
    peak, worst = D(10000), D(0)
    for mark in result["equityCurves"]["USDT"]:
        peak = max(peak, mark["equity"])
        worst = max(worst, (peak - mark["equity"]) * 100 / peak)
    assert abs(worst - quote["maxDrawdownPercent"]) < D("0.000001"), (name, worst)
    print(f"{name:13} {len(actual):3} {cash:12.2f} {quote['maxDrawdownPercent']:7.2f}%")
    return [entry[:3] for entry in ledger]


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O to enable verification.")
    schedules = {name: check(name) for name in CASES}
    for name in ("base", "trend", "stress", "hold"):
        assert schedules[name] == schedules["hour" if name == "base" else "hour-" + name]
    print("Mon to Sun, ending USDT")
    for name in ("base", "trend", "hour", "hour-trend"):
        print(name, *(f"{model(name, i)[0]:.2f}" for i in range(7)))
    for name in ("base", "hour"):
        rotations = [model(name, shift=i)[0] for i in range(28)]
        print(name, "rotations strictly ahead", sum(x > rotations[0] for x in rotations[1:]), "of 27")
    print("Daily range fraction and ending USDT")
    for pct in (0, 10, 20, 30, 40, 50):
        print(pct, f"{model('base', extreme=D(pct)/100)[0]:.2f}")

    daily_cash, a = model("base")
    hourly_cash, b = model("hour")
    buy = sum((x[3] - y[3]) * x[2] for x, y in zip(a, b) if x[1] == "buy")
    sell = sum((y[3] - x[3]) * x[2] for x, y in zip(a, b) if x[1] == "sell")
    fees = sum(x[4] - y[4] for x, y in zip(a, b))
    assert buy + sell + fees == hourly_cash - daily_cash
    print("Hourly minus daily in USDT, entry / exit / fee savings", buy, sell, fees)
    for name in ("base", "hour", "trend", "hour-trend"):
        cash, trades = model(name)
        profits = [x[2] * (y[3] - x[3]) - x[4] - y[4] for x, y in zip(trades[::2], trades[1::2])]
        assert sum(profits) == cash - 10000
        print(name, "net excluding best pair", sum(profits) - max(profits))
