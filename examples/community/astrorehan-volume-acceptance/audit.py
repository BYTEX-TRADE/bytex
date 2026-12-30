"""Independent spot ledger. Trading decisions use the input tape and configuration only."""
import csv
import json
from bisect import bisect_left, bisect_right
from dataclasses import dataclass
from datetime import UTC, datetime
from decimal import Decimal as D
from functools import lru_cache
from itertools import pairwise
from pathlib import Path

HOUR = 3_600_000
DAY = 24 * HOUR
ATOM = D("1e-8")
EXTRA = 1
FRESH = True
LOTS = {"BTC": D("1e-5"), "ETH": D("1e-4"), "PAXG": D("1e-4"), "TRX": D(".1"),
        "BNB": D(".001"), "XRP": D(".1"), "ADA": D(".1"), "SOL": D(".001"),
        "LTC": D(".001"), "LINK": D(".001")}
TICKS = {k: D("1e-5" if k in ("TRX", "XRP", "ADA") else ".001" if k == "LINK" else ".01") for k in LOTS}


def stamp(text):
    return int(datetime.fromisoformat(text).timestamp()) * 1000


def utc(t):
    return datetime.fromtimestamp(t // 1000, UTC).strftime("%Y-%m-%dT%H:%MZ")


def decisions(prices, turnover, n, mode):
    q = n // 4
    for p, v in zip(prices, turnover):
        older = p[1:-q]
        high, low = max(older), min(older)
        motion = sum(abs(b / a - 1) for a, b in pairwise(p)) / n
        weights = [D(1)] * q if mode == "equalDays" else v[-q:]
        share = sum(w for w, px in zip(weights, p[-q:]) if px > high) / sum(weights) if sum(weights) else D(0)
        distance = p[-1] / high - 1
        ok = distance > 0 and (mode == "uncapped" or distance < max(D(".02"), motion * 3))
        score = distance if mode == "priceOnly" else share if share > D(".5") else D(0)
        yield score if ok else D(0), p[-1] <= (low + high) / 2, D(".005") / max(D(".01"), motion)


@lru_cache(6)
def quotes(folder, asset):
    with (Path(folder) / (asset + "USDT.csv")).open() as f:
        return {int(t): tuple(map(D, row)) for t, *row in csv.reader(f)}


class Market:
    def __init__(self, folder, symbols):
        self.symbols = symbols
        self.bars = [quotes(folder, symbol) for symbol in symbols]
        self.times = sorted(set.union(*(set(b) for b in self.bars)))
        self.common = set.intersection(*(set(b) for b in self.bars))
        self.days = [t for t in self.times if t in self.common and t % DAY == 0]
        self.daily = [[b[t][3] for t in self.days] for b in self.bars]
        self.volume = [
            [sum((b[k][3] * b[k][4] for k in range(t - DAY + HOUR, t + 1, HOUR) if k in b), D(0))
             for t in self.days] for b in self.bars
        ]
        self.cache = {}

    def signals(self, n, mode):
        key = n, mode
        if key not in self.cache:
            signals = {}
            for stop in range(n + EXTRA, len(self.days) + 1):
                start = stop - n - EXTRA
                t = self.days[stop - 1]
                if t - self.days[start] == (stop - start - 1) * DAY:
                    prices = [p[start:stop] for p in self.daily]
                    vol = [v[start:stop] for v in self.volume]
                    signals[t] = list(decisions(prices, vol, n, mode))
            self.cache[key] = signals
        return self.cache[key]


@dataclass
class Trade:
    symbol: str
    signal: int
    buy: int
    before: D
    fraction: D
    score: D
    exit_signal: int = 0
    sell: int = 0
    after: D = D(0)
    fees: D = D(0)
    reason: str = ""

    @property
    def net(self):
        return self.after - self.before


@dataclass
class Order:
    t: int
    symbol: str
    side: str
    size: D
    left: D


class Ledger:
    def __init__(self, tape, config, fee_bp, *, allowed=None, keep_curve=True):
        self.tape = tape
        p = config["strategies"][0]["payload"]
        v = config["venues"][0]
        self.seed = self.cash = D(v["startingBalances"][0].split()[0])
        self.rate = D(fee_bp) / 10_000
        self.share = D(str(v["barVolumeShare"]))
        if v.get("probSlippage", 0) != 0:
            raise ValueError("This reference models deterministic OHLC fills only")
        self.quantity = self.fees = self.dd = D(0)
        self.active = self.asset = None
        self.trades, self.fills, self.orders, self.curve = [], [], [], []
        self.start, self.end = stamp(p["start"]), stamp(p["end"])
        self.cap_hits = self.exposure = 0
        window, lag = p["window"], p["lagHours"] * HOUR
        trailing = 1 - D(str(p["trail"]))
        signals = tape.signals(window, p["variant"])
        first, last = stamp(config["start"]), stamp(config["end"])
        earliest = ((first + DAY - 1) // DAY + window + EXTRA - 1) * DAY
        peak = self.cash
        pending = previous = None
        high = mark = D(0)
        prior_time = self.start
        for t in tape.times[bisect_left(tape.times, first):bisect_right(tape.times, last)]:
            if self.quantity:
                self.exposure += t - prior_time
            prior_time = t
            if self.active is not None:
                self.fill(t, at_close=False)
            if t >= self.end:
                self.cancel_entry()
                if self.quantity and not self.active and self.liquid(t, self.asset):
                    self.close(t, t, "end")
            elif t in tape.common:
                if pending and t >= pending[0]:
                    due, i, reason, origin, fraction, score = pending
                    if reason:
                        if self.active is None and self.liquid(t, i):
                            self.close(t, origin, reason)
                            pending = None
                    else:
                        pending = None
                        if t == due and self.liquid(t, i):
                            high = tape.bars[i][origin][3]
                            self.enter(t, i, origin, fraction, score)
                if t % DAY == 0:
                    votes = signals.get(t) if t >= earliest else None
                    eligible = [i for i, vote in enumerate(votes or []) if vote[0] > 0]
                    pick = max(eligible, key=lambda j: votes[j][0], default=None)
                    fresh = not FRESH or previous != pick
                    previous = pick
                    if self.start <= t and t + lag < self.end and pending is None:
                        if self.quantity:
                            i = self.asset
                            close = tape.bars[i][t][3]
                            high = max(high, close)
                            reason = ("signal" if votes and votes[i][1] else
                                      "trail" if close <= high * trailing else "")
                            if reason and (self.active is None or self.active.side == "buy"):
                                self.cancel_entry()
                                pending = t + lag, i, reason, t, None, None
                        elif pick is not None and fresh and not self.active and (allowed is None or t in allowed):
                            fraction = D(str(p["fraction"]))
                            if not p.get("fixedSize", False):
                                fraction = min(fraction, votes[pick][2])
                            pending = t + lag, pick, "", t, fraction, votes[pick][0]
            if self.quantity and t in tape.bars[self.asset]:
                mark = tape.bars[self.asset][t][3]
            self.value = self.cash + self.quantity * mark
            if keep_curve:
                self.curve.append((t, self.value))
            if t == self.end:
                self.at_end = self.value
            peak = max(peak, self.value)
            if peak - self.value > self.dd * peak:
                self.dd = (peak - self.value) / peak
        self.flat = not self.quantity and self.active is None
        self.pct = (self.value / self.seed - 1) * 100
        self.dd *= 100

    def liquid(self, t, asset):
        return t in self.tape.bars[asset] and self.tape.bars[asset][t][4] > 0

    def cancel_entry(self):
        if self.active and self.active.side == "buy":
            self.active = None

    def enter(self, t, i, signal, fraction, score):
        symbol = self.tape.symbols[i]
        price = self.tape.bars[i][t][3]
        size = (self.cash * fraction / price // LOTS[symbol]) * LOTS[symbol]
        if (size * price).quantize(ATOM) < 5:
            return
        self.asset = i
        self.trades.append(Trade(symbol, signal, t, self.cash, fraction, score))
        self.submit(t, "buy", size)

    def close(self, t, signal, reason):
        trade = self.trades[-1]
        trade.exit_signal, trade.reason = signal, reason
        self.submit(t, "sell", self.quantity)

    def submit(self, t, side, size):
        self.active = Order(t, self.tape.symbols[self.asset], side, size, size)
        self.orders.append(self.active)
        self.fill(t, at_close=True)

    def fill(self, t, at_close):
        order = self.active
        if not self.liquid(t, self.asset):
            return
        op, hi, lo, last, vol = self.tape.bars[self.asset][t]
        lot = LOTS[order.symbol]
        qty = min(order.left, vol * self.share // lot * lot)
        if not qty:
            return
        buy = order.side == "buy"
        raw = (last + (hi if buy else lo)) / 2 if at_close else op
        price = raw.quantize(TICKS[order.symbol])
        amount = (qty * price).quantize(ATOM)
        fee = (amount * self.rate).quantize(ATOM)
        self.cash += (-amount if buy else amount) - fee
        self.quantity += qty if buy else -qty
        self.fees += fee
        self.trades[-1].fees += fee
        order.left -= qty
        if order.left:
            self.cap_hits += 1
        else:
            self.active = None
        if self.cash < 0 or self.quantity < 0:
            raise ArithmeticError("Short inventory or borrowed cash")
        self.fills.append((t, order.symbol, order.side, qty, price, fee))
        if not self.quantity:
            self.trades[-1].sell = t
            self.trades[-1].after = self.cash
            self.asset = None


def read_report(path):
    report = json.loads(path.read_text(), parse_float=D)
    for field in ("elapsedSeconds", "runStarted", "runFinished"):
        del report[field]
    return report


def verify(run, report, *, require_flat=True):
    if not __debug__:
        raise RuntimeError("Run Python with assertions enabled")
    assert not report["faultedStrategies"] and not report["liquidations"]
    assert len(report["orders"]) == len(run.orders) == report["totalOrders"]
    for actual, expected in zip(report["orders"], run.orders):
        assert (actual["status"] in ("filled", "canceled") or
                (not require_flat and actual["status"] == "partiallyFilled" and expected is run.active)), actual
        assert actual["createdTime"] == expected.t * 10**6
        assert actual["marketKey"].split("/")[-1] == expected.symbol + "USDT"
        assert actual["side"] == expected.side
        assert D(actual["quantity"]) == expected.size
        assert D(actual["filledQuantity"]) == expected.size - expected.left
    assert len(run.fills) == len(report["fills"]), (len(run.fills), len(report["fills"]))
    for f, expected in zip(report["fills"], run.fills):
        value = (f["eventTime"] // 10**6, f["marketKey"].split("/")[-1][:-4], f["side"],
                 D(f["lastQty"]), D(f["lastPx"]), D(f["commission"].split()[0]))
        assert value == expected and f["eventTime"] == expected[0] * 10**6, (value, expected)
    assert run.cap_hits == report["participation"]["boundedFills"]
    curve = report["equityCurves"]["USDT"]
    assert len(curve) == len(run.curve)
    for (t, value), observation in zip(run.curve, curve):
        assert observation["timestamp"] == t * 10**6 and abs(observation["equity"] - value) <= ATOM, (t, value, observation)
    account = next(c for c in report["currencies"] if c["currency"] == "USDT")
    assert run.fees == account["totalCommissions"]
    assert run.cash == account["endingBalance"] and abs(run.pct - account["returnPercent"]) < D("1e-7")
    assert abs(run.dd - account["maxDrawdownPercent"]) < D("1e-7")
    assert run.flat or not require_flat
    assert report["trades"]["openPositions"] == int(not run.flat)
    closed = [t for t in run.trades if t.sell]
    assert len(closed) == report["trades"]["closedPositions"]
    assert sum(t.net for t in closed) == (run.cash if run.flat else run.trades[-1].before) - run.seed
    assert all(t.buy > t.signal and (t.sell > t.exit_signal or t.sell == run.end) for t in closed)
    for balance in report["currencies"]:
        if balance["currency"] != "USDT":
            held = not run.flat and balance["currency"] == run.trades[-1].symbol
            assert balance["endingBalance"] == (run.quantity if held else 0)
