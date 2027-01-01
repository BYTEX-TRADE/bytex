"""Rebuilds the backtest from the raw files without the Engine or the C# code, and compares.

    python examples/community/astrorehan-dominance-gamma/audit.py            compares your run with the submitted one and
                                                                             with a second calculation of every trade
    python examples/community/astrorehan-dominance-gamma/audit.py --stress   costs, delays, other settings, controls
    python examples/community/astrorehan-dominance-gamma/audit.py --facts    the other figures in README.md and evidence.md
    python examples/community/astrorehan-dominance-gamma/audit.py --write    first replaces the submitted result.json by yours

Python 3.9 or later, no packages. Needs the files Prepare downloaded, and the comparison needs the backtest's report."""
import csv
import datetime as dt
import json
import math
import statistics
import sys
from array import array
from collections import defaultdict
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
RAW = Path("artifacts/dominance-gamma/raw")
REPORT = Path("artifacts/dominance-gamma/reports/dominance-gamma/result.json")
# Left empty in the submitted result.json. The equity curve is cut to one point a day.
LONG_TABLES = ("orders", "fills", "accounts", "funding", "leverages")
TIMING = ("runStarted", "runFinished", "elapsedSeconds")
HOUR = 3_600_000
INDEX, BTC = "BTCDOMUSDT", "BTCUSDT"
NONE = float("nan")
RULE = dict(candidates=20, fit=720, every=7, offset=0, smallest=0.003, band=0.10, floor=0.02, exposure=1.0, side=1, cost=0.0015,
            delay=0, funding=1.0, start=20_000.0, share=0.1, full=0.80, index_cost=None, first="2021-07-15", last="2026-11-30", hedge=True)


def day_of(text):
    return (dt.date.fromisoformat(text) - dt.date(1970, 1, 1)).days


def rows(symbol, kind):
    for path in sorted(RAW.glob(f"{symbol}-{kind}-*.csv")):
        for line in path.read_text().splitlines():
            if line[:1].isdigit():
                yield line.split(",")


class Series:
    """Open, close and volume by the hour in which a candle ends, turnover by day, payments by hour, and the lot size."""

    def __init__(self, symbol, kind="1h"):
        candles = {int(r[0]) // HOUR + 1: r for r in rows(symbol, kind)}
        if kind == "1h":
            candles = {h: r for h, r in candles.items() if float(r[5]) > 0}
        self.start, self.end = min(candles), max(candles)
        self.opens = array("d", [NONE]) * (self.end - self.start + 1)
        self.closes, self.volumes = array("d", self.opens), array("d", self.opens)
        self.turnover, self.decimals = defaultdict(float), 0
        for h, r in candles.items():
            o, high, low, c, volume = map(float, r[1:6])
            self.opens[h - self.start], self.closes[h - self.start], self.volumes[h - self.start] = o, c, volume
            self.turnover[(h - 1) // 24] += (o + high + low + c) / 4 * volume
            if kind == "1h":
                self.decimals = max(self.decimals, len(r[5].rstrip("0").partition(".")[2]))
        self.payments = {round(int(r[0]) / HOUR): float(r[2]) for r in rows(symbol, "fundingRate")} if kind == "1h" else {}

    def close(self, h):
        return self.closes[h - self.start] if self.start <= h <= self.end else NONE

    def open(self, h):
        return self.opens[h - self.start] if self.start <= h <= self.end else NONE

    def average_turnover(self, day):
        known = [self.turnover[d] for d in range(day - 29, day + 1) if d in self.turnover]
        return sum(known) / len(known) if len(known) >= 20 else None


def load(symbol):
    return symbol, Series(symbol)


class Market:
    def __init__(self):
        with open(HERE / "data" / "symbols.csv") as f:
            symbols = [r["symbol"] for r in csv.DictReader(f)]
        with ProcessPoolExecutor(6) as pool:
            self.coins = dict(pool.map(load, symbols, chunksize=8))
        self.index = Series(INDEX, "index-1h")
        self.ranked = {}
        self.fits = {}

    def ranking(self, day):
        if day not in self.ranked:
            t = [(-v, s) for s, c in self.coins.items() if s not in (INDEX, BTC) and (v := c.average_turnover(day)) is not None]
            self.ranked[day] = [s for _, s in sorted(t)]
        return self.ranked[day]

    def weights(self, day, p):
        """Weights of the index at midnight, from the hours before it."""
        key = day, p["fit"], p["candidates"]
        if key not in self.fits:
            btc, midnight = self.coins[BTC], day * 24
            known = [h for h in range(midnight - p["fit"], midnight + 1) if all(x.close(h) == x.close(h) for x in (self.index, btc))]
            hours = [h for g, h in zip(known, known[1:]) if g == h - 1]
            up = [btc.close(h) / btc.close(h - 1) for h in hours]
            y = [self.index.close(h) / self.index.close(h - 1) - 1 for h in hours]
            columns = {}
            for s in self.ranking(day - 1)[:p["candidates"]]:
                c = self.coins[s]
                x = [u * c.close(h - 1) / c.close(h) - 1 for h, u in zip(hours, up)]
                if all(v == v for v in x):
                    columns[s] = x
            self.fits[key] = non_negative(columns, y) if len(hours) > 0.7 * p["fit"] else {}
        return {s: w for s, w in self.fits[key].items() if w >= p["smallest"]}


def solve(a, b):
    """Gaussian elimination with pivoting."""
    n = len(b)
    m = [row[:] + [v] for row, v in zip(a, b)]
    for i in range(n):
        k = max(range(i, n), key=lambda r: abs(m[r][i]))
        m[i], m[k] = m[k], m[i]
        for r in range(i + 1, n):
            f = m[r][i] / m[i][i]
            for c in range(i, n + 1):
                m[r][c] -= f * m[i][c]
    x = [0.0] * n
    for i in reversed(range(n)):
        x[i] = (m[i][n] - sum(m[i][c] * x[c] for c in range(i + 1, n))) / m[i][i]
    return x


def non_negative(columns, y):
    """Least squares with weights of zero or more, by the active-set method of Lawson and Hanson. The strategy uses another method."""
    names = list(columns)
    n = len(names)
    dot = lambda u, v: sum(map(float.__mul__, u, v))
    a = [[0.0] * n for _ in names]
    for i in range(n):
        for j in range(i + 1):
            a[i][j] = a[j][i] = dot(columns[names[i]], columns[names[j]])
    b = [dot(columns[s], y) for s in names]
    x, active = [0.0] * n, []
    while True:
        slope = [b[i] - sum(a[i][j] * x[j] for j in active) for i in range(n)]
        rest = [i for i in range(n) if i not in active and slope[i] > 1e-13]
        if not rest:
            return dict(zip(names, x))
        active.append(max(rest, key=lambda i: slope[i]))
        while True:
            z = dict(zip(active, solve([[a[i][j] for j in active] for i in active], [b[i] for i in active])))
            if min(z.values()) > 0:
                break
            step = min(x[i] / (x[i] - z[i]) for i in active if z[i] <= 0)
            for i in active:
                x[i] += step * (z[i] - x[i])
            active = [i for i in active if x[i] > 1e-15]
        x = [z.get(i, 0.0) for i in range(n)]


def simulate(m, **changes):
    p = {**RULE, **changes}
    first, last = day_of(p["first"]), day_of(p["last"])
    cash, held, price, weights = p["start"], {}, {}, {}
    fills, equity, ledger, profit, paid, cost = [], [], [], defaultdict(float), 0.0, 0.0
    size = goal = 0.0
    working = False

    def trade(h, s, change, closing):
        """Fills at the next open, at most a tenth of that candle's volume."""
        nonlocal cash, cost
        coin = m.coins[s]
        step = 10.0 ** -coin.decimals
        q = round(abs(change) / step) * step if closing else math.floor(abs(change) / step + 1e-7) * step
        if not q:
            return
        candle = next((k for k in range(h + 1, h + 25) if coin.open(k) == coin.open(k)), None)
        at = coin.open(candle) if candle else price[s]
        if candle and p["share"]:
            q = min(q, math.floor(coin.volumes[candle - coin.start] * p["share"] / step + 1e-7) * step)
        q = math.copysign(q, change)
        fee = abs(q) * at * (p["index_cost"] if s == INDEX and p["index_cost"] else p["cost"])
        cash -= q * at + fee
        cost += fee
        profit[s] -= q * at + fee
        price[s] = at
        fills.append((h, s, q, at))
        held[s] = held.get(s, 0.0) + q
        if abs(held[s]) < step / 2:
            del held[s]

    for h in range(first * 24, (last + 1) * 24 + 1):
        for s in held:
            c = m.coins[s].close(h)
            if c == c:
                price[s] = c
        for s, q in held.items():
            rate = m.coins[s].payments.get(h)
            if rate:
                amount = q * price[s] * rate * p["funding"]
                cash -= amount
                paid += amount
                profit[s] -= amount
        worth = cash + sum(q * price[s] for s, q in held.items())
        day, hour = divmod(h, 24)
        if hour == 0 and (not weights or (day - first - p["offset"]) % p["every"] == 0):
            weights = m.weights(day, p) or weights
        decide = hour == 1 + p["delay"] and weights
        if decide:
            size, now = worth * p["exposure"], m.coins[INDEX].close(h)
            have = abs(held.get(INDEX, 0.0))
            step = 10.0 ** -m.coins[INDEX].decimals
            goal = 0.0 if day >= last else math.floor(size / now / step + 1e-7) * step if abs(size - have * now) > p["band"] * size else have
        if decide or working:
            have = abs(held.get(INDEX, 0.0))
            part = have * m.coins[INDEX].close(h) / size
            if goal and part >= p["full"]:
                part = 1.0
            target = {s: size * part * w * p["side"] for s, w in weights.items()} if p["hedge"] else {}
            target[BTC] = -sum(target.values())
            working = abs(have - goal) > 1e-9
            if working:
                trade(h, INDEX, (goal - have) * p["side"], goal == 0)
            for s in sorted((held.keys() | target.keys()) - {INDEX}):
                coin, wanted, own = m.coins[s], target.get(s, 0.0), held.get(s, 0.0)
                if not wanted or all(coin.close(x) != coin.close(x) for x in range(h - 23, h + 1)):
                    trade(h, s, -own, True)
                    continue
                now = coin.close(h) if coin.close(h) == coin.close(h) else price.get(s)
                if now and abs(wanted - own * now) > p["band"] * max(abs(wanted), p["floor"] * size):
                    trade(h, s, (wanted - own * now) / now, False)
        equity.append((h, cash + sum(q * price[s] for s, q in held.items())))
        ledger.append((h, -paid, -cost, {s for s in held}))
    return dict(equity=equity, ledger=ledger, fills=fills, profit=profit, funding=-paid, cost=cost)


def figures(equity, start=None, end=None):
    """Return, yearly return, yearly Sharpe ratio from midnight to midnight, and the largest hourly drawdown."""
    a = day_of(start) * 24 if start else 0
    b = day_of(end) * 24 if end else 10 ** 9
    part = [(h, v) for h, v in equity if a <= h <= b]
    peak = worst = 0.0
    for _, v in part:
        peak = max(peak, v)
        worst = max(worst, 1 - v / peak)
    daily = [v for h, v in part if h % 24 == 0]
    r = [y / x - 1 for x, y in zip(daily, daily[1:])]
    growth = part[-1][1] / part[0][1]
    return (growth - 1) * 100, (growth ** (8760 / (part[-1][0] - part[0][0])) - 1) * 100, statistics.mean(r) / statistics.stdev(r) * math.sqrt(365), worst * 100


def show(name, equity, *span):
    total, year, sharpe, fall = figures(equity, *span)
    print(f"  {name:<44}{total:>8.1f}%{year:>8.1f}%{sharpe:>8.2f}{fall:>8.1f}%", flush=True)


HELD_BACK = ("2025-01-01", None)
STRESS = {
    "As submitted": {},
    "Fee tripled, 0.25% a trade": dict(cost=0.0025),
    "Fee and slippage tripled, 0.45% a trade": dict(cost=0.0045),
    "Index trades at 0.50%, the rest at 0.15%": dict(index_cost=0.005),
    "Orders 6 hours later": dict(delay=6),
    "Orders 22 hours later": dict(delay=22),
    "16 candidates": dict(candidates=16),
    "24 candidates": dict(candidates=24),
    "Weights from 576 hours": dict(fit=576),
    "Weights from 864 hours": dict(fit=864),
    "Band 5%": dict(band=0.05),
    "Band 8%": dict(band=0.08),
    "Band 12%": dict(band=0.12),
    "Band 20%": dict(band=0.20),
    **{f"New weights {i} days later in the week": dict(offset=i) for i in range(1, 7)},
    "Account of 100,000 USDT": dict(start=100_000.0),
    "Account of 500,000 USDT": dict(start=500_000.0),
    "Control: the same trade reversed": dict(side=-1),
    "Control: the index without its hedge": dict(hedge=False),
    "Control: no costs, no funding, rebalanced daily": dict(cost=0.0, funding=0.0, band=0.0),
}
_market = None


def prepare_worker():
    global _market
    _market = Market()


def stress(name):
    return name, simulate(_market, **STRESS[name])


def thin(report):
    curve = report["equityCurves"]["USDT"]
    last = {x["timestamp"] // (24 * HOUR * 10 ** 6): x for x in curve}
    return {**report, **{k: [] for k in LONG_TABLES}, "equityCurves": {"USDT": list(last.values())}}


def write_result(report):
    """One line per position and per day, so that the file can be read and compared."""
    lines = []
    for key, value in thin(report).items():
        if key == "equityCurves":
            text = '{\n    "USDT": [\n' + ",\n".join("      " + json.dumps(x) for x in value["USDT"]) + "\n    ]\n  }"
        elif isinstance(value, list) and value and isinstance(value[0], dict) and len(value) > 1:
            text = "[\n" + ",\n".join("    " + json.dumps(x) for x in value) + "\n  ]"
        else:
            text = json.dumps(value)
        lines.append(f'  "{key}": {text}')
    (HERE / "result.json").write_bytes(("{\n" + ",\n".join(lines) + "\n}\n").encode())


def compare(report, run):
    if (HERE / "result.json").exists():
        submitted = json.loads((HERE / "result.json").read_text())
        different = [k for k, v in thin(report).items() if k not in TIMING and submitted.get(k) != v]
        print("Your run and the submitted result.json:", f"DIFFERENT in {different}" if different else "identical")
    else:
        different = []
    engine = defaultdict(list)
    for x in report["fills"]:
        engine[x["eventTime"] // 10 ** 9 // 3600 - 1, x["marketKey"].rsplit("/")[-1]].append(((1 if x["side"] == "buy" else -1) * float(x["lastQty"]), float(x["lastPx"])))
    mine = {(h, s): (q, at) for h, s, q, at in run["fills"]}
    both = mine.keys() & engine.keys()
    price = sum(all(abs(at - mine[k][1]) < 1e-9 for _, at in engine[k]) for k in both)
    size = sum(abs(sum(q for q, _ in engine[k]) - mine[k][0]) <= 0.01 * abs(mine[k][0]) for k in both)
    print(f"Trades, one per coin and hour: {len(engine)} in the Engine, {len(mine)} here, {len(both)} on the same coin and hour.")
    print(f"  Of those, {price} at the same price and {size} of the same size (within 1%).")
    end = report["currencies"][0]["endingBalance"]
    print(f"Final balance: {end:,.2f} in the Engine, {run['equity'][-1][1]:,.2f} here ({run['equity'][-1][1] / end * 100 - 100:+.2f}%)")
    return bool(different)


def main():
    market = Market()
    run = simulate(market)
    failed = False
    if REPORT.exists():
        report = json.loads(REPORT.read_text(encoding="utf-8-sig"))
        if "--write" in sys.argv:
            write_result(report)
        failed = compare(report, run)
    else:
        print(f"No report at {REPORT}, so there is nothing to compare.")
    print(f"\n  {'Second calculation, hourly':<44}{'return':>9}{'a year':>9}{'Sharpe':>8}{'fall':>9}")
    show("15 July 2021 to 30 November 2026", run["equity"])
    show("To 2024", run["equity"], None, "2025-01-01")
    show("From 2025", run["equity"], *HELD_BACK)
    for y in range(2021, 2027):
        show(str(y), run["equity"], f"{y}-01-01", f"{y + 1}-01-01")
    print(f"\n  Funding {run['funding']:,.0f}, fees and slippage {-run['cost']:,.0f}, prices {sum(run['profit'].values()) - run['funding'] + run['cost']:,.0f}")
    return failed


def compound(returns):
    return (math.prod(1 + x for x in returns) - 1) * 100


def facts():
    m = Market()
    run = simulate(m)
    midnight = [(h, v) for h, v in run["equity"] if h % 24 == 0]
    daily = {h // 24 - 1: y / x - 1 for (_, x), (h, y) in zip(midnight, midnight[1:])}
    name = lambda day: (dt.date(1970, 1, 1) + dt.timedelta(days=day)).isoformat()
    btc, start, turn, end = m.coins[BTC], day_of(RULE["first"]), day_of("2025-01-01"), day_of("2026-12-01")
    event = {day_of("2025-04-13"), day_of("2025-04-14")}
    calm = {d: x for d, x in daily.items() if d not in event}
    late = [x for d, x in calm.items() if d >= turn]
    print(f"Without 13 and 14 April 2025: {compound(calm.values()):+.1f}%, from 2025 {compound(late):+.1f}% (Sharpe {statistics.mean(late) / statistics.stdev(late) * math.sqrt(365):.2f}),"
          f" 2025 alone {compound(x for d, x in calm.items() if name(d)[:4] == '2025'):+.1f}%")
    ranked = sorted(daily, key=daily.get, reverse=True)
    print(f"Best days: {', '.join(f'{name(d)} {daily[d]:+.1%}' for d in ranked[:3])}. Without the best ten: {compound(daily[d] for d in ranked[10:]):+.1f}%")
    months = defaultdict(list)
    for d, x in daily.items():
        months[name(d)[:7]].append(x)
    print(f"Months with a profit: {sum(compound(x) > 0 for x in months.values())} of {len(months)}")
    price = lambda day: btc.close(day * 24)
    print("BTC:", ", ".join(f"{price(b) / price(a) - 1:+.0%}" for a, b in ((start, end), (start, turn), (turn, end))))
    x, y = [price(d + 1) / price(d) - 1 for d in daily], list(daily.values())
    mx, my = statistics.mean(x), statistics.mean(y)
    print(f"Correlation of daily returns with BTC: {sum((a - mx) * (b - my) for a, b in zip(x, y)) / math.sqrt(sum((a - mx) ** 2 for a in x) * sum((b - my) ** 2 for b in y)):.2f}")
    missed = total = 0.0
    sizes, sums = [], []
    for day in range(start, day_of(RULE["last"]), 7):
        weights = m.weights(day, RULE)
        sizes.append(len(weights))
        sums.append(sum(weights.values()))
        for h in range(day * 24 + 1, day * 24 + 169):
            up = btc.close(h) / btc.close(h - 1)
            real = m.index.close(h) / m.index.close(h - 1) - 1
            error = real - sum(w * (up * m.coins[s].close(h - 1) / m.coins[s].close(h) - 1) for s, w in weights.items())
            if error == error:
                missed, total = missed + error ** 2, total + real ** 2
    print(f"Weights: {statistics.median(sizes):.0f} coins and a sum of {statistics.median(sums):.2f} in a typical week. In the week after, they explain {1 - missed / total:.0%} of the index's hourly variance")
    print("Last weights:", ", ".join(f"{s[:-4]} {w:.0%}" for s, w in sorted(weights.items(), key=lambda x: -x[1])[:4]))
    index = m.coins[INDEX]
    print(f"  {'% of equity':<12}{'prices':>10}{'funding':>10}{'costs':>10}{'BTCDOMUSDT rate':>18}{'median hour, USDT':>20}")
    value, book = dict(run["equity"]), {h: x for h, *x in run["ledger"]}
    for year in range(2021, 2027):
        days = [d for d in daily if name(d)[:4] == str(year)]
        funding, costs = (sum((book[d * 24 + 24][i] - book[d * 24][i]) / value[d * 24] for d in days) * 100 for i in (0, 1))
        hours = range(days[0] * 24 + 1, days[-1] * 24 + 25)
        rate = sum(index.payments.get(h, 0.0) for h in hours) * 100
        volume = statistics.median(index.volumes[h - index.start] * index.close(h) for h in hours if index.close(h) == index.close(h))
        print(f"  {year:<12}{sum(daily[d] for d in days) * 100 - funding - costs:>10.1f}{funding:>10.1f}{costs:>10.1f}{rate:>18.1f}{volume:>20,.0f}")
    silent = defaultdict(int)
    for h, _, _, held in run["ledger"]:
        for s in held:
            if not h % 24 and not any(m.coins[s].payments.get(k) is not None for k in range(h - 24, h + 1)):
                silent[s] += 1
    print("Days on which a coin was held without any funding in the archive:", dict(silent))


def stress_tables():
    print(f"  {'':<50}{'2021 to 2026':>34}   {'from 2025':>34}")
    with ProcessPoolExecutor(6, initializer=prepare_worker) as pool:
        for name, run in pool.map(stress, STRESS):
            print(f"  {name:<50}" + "   ".join(f"{x[0]:>8.1f}%{x[1]:>8.1f}%{x[2]:>7.2f}{x[3]:>8.1f}%" for x in (figures(run["equity"]), figures(run["equity"], *HELD_BACK))), flush=True)


if __name__ == "__main__":
    sys.exit(stress_tables() if "--stress" in sys.argv else facts() if "--facts" in sys.argv else main())
