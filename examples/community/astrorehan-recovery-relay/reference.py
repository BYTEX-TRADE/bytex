"""Independent decimal reference for the hourly two-feed experiment."""
import csv
from bisect import bisect_left, bisect_right
from datetime import datetime, timezone
from decimal import Decimal as D
from functools import lru_cache
from scenarios import EX

HOUR = 3600000
DAY = 24 * HOUR
ATOM, CENT = D("1e-8"), D(".01")
STEPS = {"BTC": D(".00001"), "ETH": D(".0001"), "BNB": D(".001"), "LTC": D(".001")}


def stamp(day):
    return int(datetime.fromisoformat(day).replace(tzinfo=timezone.utc).timestamp()) * 1000


@lru_cache(4)
def bars(asset):
    with (EX / "obj" / (asset + "USDT.csv")).open() as f:
        return {int(t): (D(h), D(l), D(c), D(v)) for t, o, h, l, c, v in csv.reader(f)}


class Period:
    def __init__(self, assets, start, end):
        self.assets = assets
        self.data = [bars(asset) for asset in assets]
        a, b = self.data
        self.common = sorted(t for t in a if start < t <= end and t in b)
        self.times = sorted(t for t in a.keys() | b.keys() if start < t <= end)
        self.days = [t for t in self.common if t % DAY == 0 and t < end]
        self.end = end
        assert self.common[-1] == end
        self.candidates = {}

    def scores(self, window):
        if window not in self.candidates:
            events = {day: {} for day in self.days}
            for i, series in enumerate(self.data):
                closes = [series[t][2] for t in self.days]
                deficit = D(0)
                for n in range(1, len(closes)):
                    level = max(closes[max(0, n-window):n])
                    if n >= window and closes[n] > level:
                        events[self.days[n]][i] = deficit
                    deficit = deficit + (level - closes[n]) / level if level > closes[n] else D(0)
            self.candidates[window] = events
        return self.candidates[window]

    def schedule(self, window, budget, lag, rule):
        events = self.scores(window)
        asset = None
        area = D(0)
        for day in self.days:
            due = day + lag * HOUR
            if due >= self.end:
                break
            if asset is None:
                choices = events[day]
                if rule in ("first", "second"):
                    choices = {i: x for i, x in choices.items() if i == int(rule == "second")}
                if not choices or not all(due in series for series in self.data):
                    continue
                pick = min if rule == "reverseTie" else max
                i = pick(choices, key=lambda k: (choices[k], -k))
                if self.data[i][due][3] == 0:
                    continue
                asset, entry, peak, area = i, due, self.data[i][day][2], D(0)
            else:
                price = self.data[asset][day][2]
                peak = max(peak, price)
                area = area + (peak - price) / peak if price < peak else D(0)
                if 5 * price <= 4 * peak or (rule != "depth" and area >= budget):
                    pos = bisect_left(self.common, due)
                    while self.common[pos] < self.end and self.data[asset][self.common[pos]][3] == 0:
                        pos += 1
                    sale = self.common[pos]
                    yield asset, entry, sale
                    asset = None
        if asset is not None:
            yield asset, entry, self.end

    def ledger(self, window=112, budget=D(1), lag=1, rule="relay", fraction=D(".60"),
               rate=D(".001"), start_cash=D(100000), detailed=False):
        cash = high = start_cash
        draw = fees = D(0)
        curve, fills = [], []
        bounded = 0
        cursor = 0
        for index, entry, sale in self.schedule(window, budget, lag, rule):
            asset = self.assets[index]
            series = self.data[index]
            for t in (entry, sale):
                h, l, c, vol = series[t]
                buy = t == entry
                if buy:
                    qty = (cash * fraction / c // STEPS[asset]) * STEPS[asset]
                    assert qty * c >= 5
                bounded += int(10 * qty > vol)
                px = ((c + (h if buy else l)) / 2).quantize(CENT)
                cost = (px * qty).quantize(ATOM)
                fee = (cost * rate).quantize(ATOM)
                fees += fee
                if detailed:
                    fills.append((t, asset, "buy" if buy else "sell", qty, px, fee))
                if buy:
                    lo = bisect_left(self.times, entry)
                    hi = bisect_left(self.times, sale)
                    if detailed:
                        curve.extend([cash] * (lo - cursor))
                    cash -= cost + fee
                    assert cash >= 0
                    for tick in self.times[lo:hi]:
                        if tick in series:
                            mark = cash + qty * series[tick][2]
                        if detailed:
                            curve.append(mark)
                        if mark > high:
                            high = mark
                        elif (high - mark) > draw * high:
                            draw = (high - mark) / high
                    cursor = hi
                else:
                    cash += cost - fee
                    high = max(high, cash)
                    draw = max(draw, (high - cash) / high)
        if detailed:
            curve.extend([cash] * (len(self.times) - cursor))
        return cash, draw * 100, fees, bounded, fills, curve
