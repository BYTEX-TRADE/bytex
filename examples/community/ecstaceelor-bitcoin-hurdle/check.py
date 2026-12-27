"""Checks a finished run against RULES.md and prints its score in BTC.

It shares no code with the strategy or the Engine. From the downloaded CSV prices and the run's own fills it rebuilds the
account hour by hour, works out which orders the rules call for, and compares them with the orders that were sent. It also
recomputes the price, size limit and fee of every fill.

    python check.py <work-directory> <config.json> [<run-id> ...]

Only the Python standard library is used.
"""
import collections
import csv
import datetime
import json
import pathlib
import sys
from decimal import ROUND_DOWN, Decimal

HOUR, DAY = 3600, 86400
STEP, SATOSHI = Decimal("0.001"), Decimal("0.00000001")
ZERO = Decimal(0)


def utc(seconds):
    return datetime.datetime.fromtimestamp(seconds, datetime.timezone.utc)


def load_prices(work, pairs):
    prices = {}
    for pair in pairs:
        with (work / "csv" / f"{pair}.csv").open() as file:
            rows = csv.reader(file)
            next(rows)
            prices[pair] = {int(r[0]) // 1000: tuple(map(Decimal, r[1:6])) for r in rows}
    return prices


class Replay:
    def __init__(self, config, result, prices):
        settings = config["strategies"][0]["payload"]
        self.lists = {int(y): [c + "BTC" for c in coins] for y, coins in settings["coins"].items()}
        self.days, self.slots, self.hold = settings["averageDays"], settings["slots"], settings["alwaysHold"]
        self.hurdle, self.crash = Decimal(str(settings["hurdlePercent"])) / 100, Decimal(str(settings["crashPercent"])) / 100
        self.fee = Decimal(str(config["venues"][0].get("feeModel", {}).get("rate", "0.001")))
        self.prices, self.result = prices, result
        self.cash, self.held = Decimal(1), collections.defaultdict(Decimal)
        self.last, self.closes = {}, collections.defaultdict(list)  # pair -> (time, candle); pair -> [(day, close)]
        self.exiting, self.left = set(), {}  # left: what is still unfilled of each open order
        self.problems, self.curve, self.fees, self.used = [], [], ZERO, collections.defaultdict(Decimal)
        self.crashes = 0
        name = lambda row: row["marketKey"].rsplit("/", 1)[1]
        self.fills, self.orders = collections.defaultdict(list), collections.defaultdict(list)
        for f in result["fills"]:
            self.fills[f["eventTime"] // 10**9].append((f["clientOrderId"], name(f), f["side"], Decimal(f["lastQty"]), Decimal(f["lastPx"]), Decimal(f["commission"].split()[0])))
        for o in result["orders"]:
            self.orders[o["createdTime"] // 10**9].append((o["clientOrderId"], name(o), o["side"], Decimal(o["quantity"]), o["status"]))
        self.owner = {o["clientOrderId"]: (name(o), o["side"]) for o in result["orders"]}
        self.cancelled = {o["clientOrderId"]: o["tsLast"] // 10**9 for o in result["orders"] if o["status"] == "canceled"}

    def problem(self, t, text):
        self.problems.append(f"{utc(t):%Y-%m-%d %H:%M:%S} {text}")

    def worth(self, t, dead_is_zero=True):
        return self.cash + sum(q * self.last[p][1][3] for p, q in self.held.items() if q and (not dead_is_zero or t - self.last[p][0] < 2 * DAY))

    def side(self, pair, day):
        closes = self.closes[pair][-self.days:]
        if len(closes) < self.days or closes[-1][0] != day or day - closes[0][0] >= self.days + 5:
            return 0
        average = sum(c for _, c in closes) / self.days
        return 1 if closes[-1][1] > average * (1 + self.hurdle) else -1 if closes[-1][1] < average * (1 - self.hurdle) else 0

    def expect(self, t, wanted, only=None):
        """Compares the orders sent at one moment with what the rules call for: {(pair, side): quantity}."""
        now = [o for o in self.orders.pop(t, []) if only is None or o[1] == only or self.orders[t].append(o)]
        sent = {(pair, side): quantity for _, pair, side, quantity, _ in now}
        for key in wanted.keys() | sent.keys():
            # The Engine rounds money to a satoshi at every fill, which can move a later size by a hair.
            if key not in wanted or key not in sent or abs(wanted[key] - sent[key]) > max(STEP, wanted[key] / 1_000_000):
                self.problem(t, f"{key[1]} {key[0]}: the rules call for {wanted.get(key)}, the run sent {sent.get(key)}")
        for order, _, _, quantity, status in now:
            if status == "denied":
                self.problem(t, f"order {order} was refused")
            else:
                self.left[order] = quantity

    def apply(self, t, immediate, only=None):
        if immediate:
            now = [f for f in self.fills.pop(t, []) if only is None or f[1] == only or self.fills[t].append(f)]
        else:
            now = self.earlier(t)
        for order, pair, side, quantity, price, fee in now:
            stamp, (opened, high, low, close, volume) = self.last[pair]
            if immediate:
                fair = close + ((high if side == "buy" else low) - close) / 2
                right = abs(price - fair) <= SATOSHI / 2
            else:
                right = price == opened
            if not right:
                self.problem(t, f"{side} {pair} filled at {price}, candle {opened} {high} {low} {close}")
            self.used[pair, stamp] += quantity
            if self.used[pair, stamp] > volume / 10:
                self.problem(t, f"{pair}: more than a tenth of the hour's volume")
            if abs(fee - quantity * price * self.fee) > SATOSHI:
                self.problem(t, f"{pair}: fee {fee} on {quantity * price}")
            sign = 1 if side == "buy" else -1
            self.held[pair] += sign * quantity
            self.cash -= sign * quantity * price + fee
            self.fees += fee
            self.left[order] -= quantity
            if not self.left[order]:
                del self.left[order]
            if self.held[pair] < 0 or self.cash < -SATOSHI * 100:
                self.problem(t, f"overdrawn: {pair} {self.held[pair]}, BTC {self.cash}")
            if not self.held[pair]:
                self.exiting.discard(pair)

    def earlier(self, t):
        """Fills at a candle's close time that belong to orders already waiting, rather than to one sent now."""
        waiting = [f for f in self.fills.get(t, []) if f[0] in self.left]
        self.fills[t] = [f for f in self.fills.get(t, []) if f[0] not in self.left]
        return waiting

    def open_orders(self, t):
        for order in [o for o in self.left if self.cancelled.get(o, t + 1) <= t]:
            del self.left[order]
        return {pair for pair, _, _ in self.waiting()}

    def waiting(self):
        return [(*self.owner[order], quantity) for order, quantity in self.left.items()]

    def exits(self, t):
        busy = self.open_orders(t)
        return {(p, "sell"): self.held[p] for p in self.exiting if self.held[p] and p not in busy and t - self.last[p][0] < 3 * HOUR}

    def run(self, start, end):
        for t in range(start + HOUR, end + 1, HOUR):
            fresh = [p for p in self.prices if t in self.prices[p]]
            for pair in fresh:
                self.last[pair] = (t, self.prices[pair][t])
            self.apply(t, immediate=False)
            if not self.hold:
                for pair in fresh:
                    if self.held[pair] and pair not in self.exiting and self.closes[pair] and self.last[pair][1][3] < self.closes[pair][-1][1] * (1 - self.crash):
                        self.exiting.add(pair)
                        self.crashes += 1
            if self.exiting or self.orders.get(t):
                self.expect(t, {k: q for k, q in self.exits(t).items() if k[0] in fresh})
                self.apply(t, immediate=True)
            if t % DAY == 0:
                self.curve.append((t, self.worth(t), self.worth(t, dead_is_zero=False)))
                if t < end:
                    self.midnight(t)
        for t in [t for t in self.orders if self.orders[t]] + [t for t in self.fills if self.fills[t]]:
            self.problem(t, "an order or fill at a time when the rules allow none")

    def midnight(self, t):
        day, listed = t // DAY - 1, self.lists.get(utc(t).year, [])
        for pair, (stamp, candle) in self.last.items():
            if stamp > t - DAY:
                self.closes[pair].append((day, candle[3]))
            if self.held[pair] and (pair not in listed or (not self.hold and self.side(pair, day) < 0)):
                self.exiting.add(pair)
        self.expect(t + 1, self.exits(t + 1))
        self.apply(t + 1, immediate=True)

        busy = self.open_orders(t + 2)
        wanted = [p for p in listed if p in self.last and p not in self.exiting and not self.held[p] and p not in busy
                  and t + 2 - self.last[p][0] < 3 * HOUR and (self.hold or self.side(p, day) > 0)]
        slot = self.worth(t + 2) / self.slots
        for i, pair in enumerate(wanted):
            # Bitcoin set aside for a purchase that is still being filled cannot be spent twice.
            reserved = sum(q * self.last[p][1][3] * (1 + self.fee) for p, side, q in self.waiting() if side == "buy")
            spend = min(slot, (self.cash - reserved) * Decimal("0.98") / (len(wanted) - i))
            if spend < slot / 10:
                break
            self.expect(t + 2, {(pair, "buy"): (spend / self.last[pair][1][3]).quantize(STEP, ROUND_DOWN)}, only=pair)
            self.apply(t + 2, immediate=True, only=pair)
        self.expect(t + 2, {})


def score(run):
    """BTC at the start of each year and at the end, and the deepest fall from an earlier high."""
    marks = [(utc(t).year - 1 if utc(t).month == 1 else utc(t).year, v) for t, v, _ in run.curve if (utc(t).month, utc(t).day) == (1, 1) or t == run.curve[-1][0]]
    years, before = {}, Decimal(1)
    for year, value in marks:
        if year >= 2019:
            years[year], before = (value, value / before - 1), value
    peak, fall = Decimal(1), ZERO
    for _, value, _ in run.curve:
        peak = max(peak, value)
        fall = max(fall, 1 - value / peak)
    return years, fall


def main(work, config_path, wanted):
    configs = json.loads(pathlib.Path(config_path).read_text())
    configs = configs if isinstance(configs, list) else [configs]
    prices = load_prices(work, sorted({d["candleSeries"].split("/")[2] for d in configs[0]["data"]}))
    failed = False
    for config in configs:
        name = config["engine"]["runId"]
        if wanted and name not in wanted:
            continue
        result = json.loads((work / "reports" / name / "result.json").read_text(), parse_float=Decimal)
        run = Replay(config, result, prices)
        run.run(result["backtestStart"] // 10**9, result["backtestEnd"] // 10**9)
        engine = next(c["endingBalance"] for c in result["currencies"] if c["currency"] == "BTC")
        if abs(run.cash - Decimal(engine)) > SATOSHI * len(result["fills"]):
            run.problems.append(f"BTC at the end: rebuilt {run.cash}, Engine {engine}")
        years, fall = score(run)
        print(f"\n{name}: {len(result['orders'])} orders, {len(result['fills'])} fills, {len(run.problems)} differences from the rules")
        for problem in run.problems[:20]:
            print("   ", problem)
        for year, (value, change) in years.items():
            print(f"    {year}  {value:.4f} BTC  {change:+.1%}")
        print(f"    end {run.curve[-1][1]:.4f} BTC ({run.curve[-1][2]:.4f} with stopped pairs at their last price), deepest fall {fall:.1%}, fees {run.fees:.4f} BTC, crash exits {run.crashes}")
        failed |= bool(run.problems)
    return 1 if failed else 0


if __name__ == "__main__":
    if len(sys.argv) < 3:
        raise SystemExit(__doc__)
    sys.exit(main(pathlib.Path(sys.argv[1]), sys.argv[2], sys.argv[3:]))
