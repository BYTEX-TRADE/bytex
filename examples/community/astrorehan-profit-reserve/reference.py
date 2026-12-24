"""Independent, full-fill decimal model for the frozen channel rules."""
from bisect import bisect_right
import csv
from datetime import datetime, timezone
from decimal import Decimal as D
from functools import cache
from scenarios import EX

ATOM = D("0.00000001")
CENT = D("0.01")
HOUR = 3600000
DAY = 24 * HOUR
START = D(100000)
ZERO = D(0)


def stamp(day):
    return int(datetime.fromisoformat(day).replace(tzinfo=timezone.utc).timestamp()) * 1000


@cache
def load(symbol):
    with (EX / "obj" / (symbol + "USDT.csv")).open() as f:
        rows = {int(t): (D(h), D(l), D(c), D(v)) for t, o, h, l, c, v in csv.reader(f)}
    assert len(rows) == 78024 and list(rows) == sorted(rows)
    return list(rows), rows


def interval(symbol, start, end):
    dates, rows = load(symbol)
    times = dates[bisect_right(dates, start):bisect_right(dates, end)]
    assert times[-1] == end
    return times, rows


def votes(times, rows):
    # Encode each channel as the latest crossing of either boundary.
    closes = []
    active = [False] * 3
    output = {}
    for t in times:
        if t % DAY:
            continue
        close = rows[t][2]
        for i, size in enumerate((28, 63, 112)):
            if len(closes) >= size:
                window = closes[-size:]
                floor, ceiling = min(window), max(window)
                if 100 * close <= 65 * floor + 35 * ceiling:
                    active[i] = False
                elif 100 * close >= 20 * floor + 80 * ceiling:
                    active[i] = True
        output[t] = sum(active)
        closes.append(close)
    return output


def simulate(times, rows, signals, pct, lag, step=D("0.00001"), rate=D(".001"),
             rule="reserve", detail=False):
    cash = peak = daily_top = START
    qty = dd = fees = ZERO
    due = None
    fills, curve = [], []
    count = 0
    fraction = D(pct) / 100
    for t in times:
        high, low, price, volume = rows[t]
        if t == times[-1]:
            due, target, locked = t, ZERO, ZERO
        if t == due and volume > 0:
            difference = target / price - qty
            buy = difference > 0
            if buy:
                difference = min(difference, max(ZERO, cash - locked) / (price * D("1.03")))
            size = abs(difference) // step * step
            if size and (not buy or size * price >= 5):
                if size * 10 > volume:
                    raise ValueError(f"Participation would bind at {t}, check the full-fill assumption")
                px = ((price + (high if buy else low)) / 2).quantize(CENT)
                cost = (size * px).quantize(ATOM)
                fee = (cost * rate).quantize(ATOM)
                cash += (-cost if buy else cost) - fee
                qty += size if buy else -size
                if cash < 0 or qty < 0:
                    raise ValueError(f"Negative cash or coin at {t}")
                fees += fee
                count += 1
                if detail:
                    fills.append((t, "buy" if buy else "sell", size, px, fee))
        value = qty * price
        equity = cash + value
        if detail:
            curve.append(equity)
        if equity > peak:
            peak = equity
        else:
            dd = max(dd, (peak - equity) / peak)
        if t not in signals or t == times[-1] or (rule.startswith("hold") and count):
            continue
        daily_top = max(daily_top, equity)
        locked = (daily_top - START) * fraction if rule == "reserve" else ZERO
        if rule == "reserve":
            target = max(ZERO, equity - locked) * (3 * signals[t]) / 10
        else:
            target = equity * (95 if rule == "hold95" else 40) / 100
        if (not target and qty) or cash < locked or abs(target - value) * 20 >= equity:
            due = t + lag * HOUR
    assert qty == 0 and cash > 0
    return cash, dd * 100, fees, fills, curve
