"""Rebuilds the backtest from the raw files without the Engine or the C# code, and compares.

    python examples/community/astrorehan-crowded-longs/audit.py            compares your run with the submitted one and
                                                                           with a second calculation of every trade
    python examples/community/astrorehan-crowded-longs/audit.py --stress   costs, delays, other settings, controls
    python examples/community/astrorehan-crowded-longs/audit.py --bybit    the same rule on the account ratios of another exchange
    python examples/community/astrorehan-crowded-longs/audit.py --okx      the same rule on both ratios of a third exchange
    python examples/community/astrorehan-crowded-longs/audit.py --write    first replaces the submitted result.json by yours

Python 3.9 or later, no packages. Needs the files Prepare downloaded, and all but --stress, --bybit and --okx need the backtest's report."""
import copy
import csv
import datetime as dt
import http.client
import json
import math
import random
import re
import statistics
import sys
import threading
import time
import urllib.request
from collections import defaultdict
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
RAW = Path("artifacts/crowded-longs/raw")
REPORT = Path("artifacts/crowded-longs/reports/crowded-longs/result.json")
# Left empty in the submitted result.json, which would be 110 MB with them. The equity curve is cut to one point a day.
LONG_TABLES = ("orders", "fills", "accounts", "funding", "leverages")
TIMING = ("runStarted", "runFinished", "elapsedSeconds")
DAY = 86_400_000
HOUR = 3_600_000
RULE = dict(universe=30, side=6, recent=7, baseline=365, hold=14, exposure=0.35, cost=0.0015, delay=0,
            ratios=(0, 1), first="2022-03-01", last="2026-11-29", drop=(), weights="volatility", every=1, offset=0, rank_by="crowding")


def day_of(text):
    return (dt.date.fromisoformat(text) - dt.date(1970, 1, 1)).days


def date_of(day):
    return dt.date(1970, 1, 1) + dt.timedelta(days=day)


def rows(symbol, kind):
    for path in sorted(RAW.glob(f"{symbol}-{kind}-*.csv")):
        for line in path.read_text().splitlines():
            if line[:1].isdigit():
                yield line.split(",")


def load_coin(symbol):
    """Per day: close, turnover, {hour: (open, close, volume)}. Per payment: day, hour, rate. And the lot size."""
    days, decimals, seen = {}, 0, set()
    for r in rows(symbol, "1h"):
        at = int(r[0])
        volume = float(r[5])
        if volume == 0 or at in seen:
            continue
        seen.add(at)
        decimals = max(decimals, len(r[5].rstrip("0").partition(".")[2]))
        o, h, l, c = map(float, r[1:5])
        d = days.setdefault(at // DAY, [o, h, l, c, 0.0, {}])
        d[1], d[2], d[3], d[4] = max(d[1], h), min(d[2], l), c, d[4] + volume
        d[5][at % DAY // HOUR] = (o, c, volume)
    funding = sorted({(int(r[0]) // DAY, int(r[0]) % DAY // HOUR, float(r[2])) for r in rows(symbol, "fundingRate")})
    return symbol, {d: (v[3], (v[0] + v[1] + v[2] + v[3]) / 4 * v[4], v[5]) for d, v in days.items()}, funding, decimals


def load():
    with open(HERE / "data" / "symbols.csv") as f:
        symbols = [r["symbol"] for r in csv.DictReader(f)]
    with ProcessPoolExecutor(6) as pool:
        coins = {s: (days, funding, decimals) for s, days, funding, decimals in pool.map(load_coin, symbols, chunksize=8)}
    crowd = {s: ({}, {}) for s in symbols}
    for s in symbols:
        for line in (RAW / f"{s}-ratios.csv").read_text().splitlines():
            day, *pair = line.split(",")
            for i, ratio in enumerate(map(float, pair)):
                if ratio:
                    crowd[s][i][day_of(day)] = math.log(ratio)
    return coins, crowd


class Running:
    """Sums over a window of days in constant time."""

    def __init__(self, values, start, end):
        self.start = start
        self.total, self.count = [0.0], [0]
        for d in range(start, end + 1):
            v = values.get(d)
            self.total.append(self.total[-1] + (v or 0.0))
            self.count.append(self.count[-1] + (v is not None))

    def mean(self, day, days, needed):
        a, b = max(day - days + 1 - self.start, 0), day + 1 - self.start
        n = self.count[b] - self.count[a]
        return (self.total[b] - self.total[a]) / n if n >= needed else None


class Market:
    def __init__(self):
        self.coins, self.crowd = load()
        lo, hi = day_of("2020-12-01"), day_of("2026-12-01")
        self.turnover = {s: Running({d: v[1] for d, v in c[0].items()}, lo, hi) for s, c in self.coins.items()}
        self.ratio = {s: [Running(x, lo, hi) for x in pair] for s, pair in self.crowd.items()}
        self.funding = {}
        for s, (_, payments, _) in self.coins.items():
            daily = defaultdict(float)
            for d, h, rate in payments:
                daily[d if h else d - 1] += rate
            self.funding[s] = Running(daily, lo, hi)
        self.deviation = {}

    def volatility(self, s, day):
        if (s, day) not in self.deviation:
            days = self.coins[s][0]
            r = [math.log(days[d][0] / days[d - 1][0]) for d in range(day - 59, day + 1) if d in days and d - 1 in days]
            mean = sum(r) / len(r) if r else 0
            self.deviation[s, day] = math.sqrt(sum((x - mean) ** 2 for x in r) / (len(r) - 1)) if len(r) >= 54 else None
        return self.deviation[s, day]


def pick(m, day, p):
    """Signed weights of one day's slice."""
    ranked = []
    for s in m.coins:
        t = m.turnover[s].mean(day, 90, 90)
        if t is not None:
            ranked.append((-t, s))
    universe = [s for _, s in sorted(ranked)[:p["universe"]] if s not in p["drop"]]
    ranks = defaultdict(list)
    for i in p["ratios"]:
        crowding = {}
        if p["rank_by"] == "funding":
            crowding = {s: rate for s in universe if (rate := m.funding[s].mean(day, p["recent"], 5)) is not None}
        elif p["rank_by"] != "crowding":
            crowding = {s: random.Random(f"{p['rank_by']}{s}{day // 14}").random() for s in universe}
        for s in universe if not crowding else ():
            a = m.ratio[s][i].mean(day, p["recent"], math.ceil(p["recent"] * 0.7))
            b = m.ratio[s][i].mean(day, p["baseline"], 60)
            if a is not None and b is not None:
                crowding[s] = a - b
        if len(crowding) < 20:
            continue
        for s, v in crowding.items():
            below = sum(x < v for x in crowding.values())
            same = sum(x == v for x in crowding.values())
            ranks[s].append((below + (same + 1) / 2) / len(crowding))
    order = sorted(ranks, reverse=True)
    order.sort(key=lambda s: round(sum(ranks[s]) / len(ranks[s]), 12))
    if len(order) < 3 * p["side"]:
        return {}
    out = {}
    for side, sign in ((order[:p["side"]], 1), (order[-p["side"]:], -1)):
        inverse = {s: 1.0 if p["weights"] == "equal" else 1 / m.volatility(s, day) for s in side if m.volatility(s, day)}
        for s, v in inverse.items():
            out[s] = sign * v / sum(inverse.values())
    return out


def simulate(m, **changes):
    p = {**RULE, **changes}
    first, last = day_of(p["first"]), day_of(p["last"])
    fill_hour = 1 + p["delay"]
    cash, held, slices = 100_000.0, defaultdict(float), [{} for _ in range(p["hold"])]
    price, fills, equity, profit, paid = {}, [], [], defaultdict(float), 0.0
    funding = defaultdict(list)
    for s, (_, payments, _) in m.coins.items():
        for d, h, rate in payments:
            funding[d, h].append((s, rate))
    for day in range(first, last + 1):
        now = day + 1  # the decision is made in the first hours of the next day
        for s, (days, _, _) in m.coins.items():
            if day in days:
                price[s] = days[day][0]
        for hour in range(24):
            for s, q in held.items():
                if q and hour >= 1:
                    candle = m.coins[s][0].get(now, (0, 0, {}))[2].get(hour - 1)
                    if candle and hour != fill_hour:
                        price[s] = candle[1]
            if hour == fill_hour:
                # Sized on the prices of midnight, filled at the first price of this hour.
                close = {s: c[0][day][0] if day in c[0] else price.get(s) for s, c in m.coins.items()}
                worth = cash + sum(q * close[s] for s, q in held.items() if q)
                turn = (day - p["offset"]) % p["every"] == 0
                if turn:
                    index = day // p["every"] % p["hold"]
                    slices[index] = {} if day == last else {
                        s: worth * p["exposure"] / p["hold"] * w / close[s] for s, w in pick(m, day, p).items()}
                if day == last:
                    slices = [{} for _ in slices]
                for s, (days, _, decimals) in m.coins.items():
                    gone = day not in days
                    if gone:
                        for x in slices:
                            x.pop(s, None)
                    target = sum(x.get(s, 0.0) for x in slices)
                    change = target - held[s]
                    step = 10.0 ** -decimals
                    q = (math.floor(abs(change) / step + 1e-7) if target else round(abs(change) / step)) * step
                    if not q:
                        continue
                    candle = days.get(now, (0, 0, {}))[2].get(hour)
                    at = candle[0] if candle else price[s] if gone else None
                    if at is None:
                        continue
                    q = math.copysign(q, change)
                    fee = abs(q) * at * p["cost"]
                    cash -= q * at + fee
                    profit[s] -= q * at + fee
                    held[s] = 0.0 if target == 0 else held[s] + q
                    price[s] = at
                    fills.append((now, s, q, at))
            for s, rate in funding.get((now, hour), ()):
                if held[s]:
                    amount = held[s] * price[s] * rate
                    cash -= amount
                    paid += amount
                    profit[s] -= amount
            equity.append((now * 24 + hour, cash + sum(q * price[s] for s, q in held.items() if q)))
        if day == last:
            break
    return dict(equity=equity, fills=fills, profit=profit, funding=-paid)


def figures(equity, start=None, end=None):
    """Return, yearly Sharpe ratio from midnight to midnight, and the largest hourly drawdown."""
    a = day_of(start) * 24 if start else 0
    b = day_of(end) * 24 if end else 10 ** 9
    part = [(h, v) for h, v in equity if a <= h <= b]
    peak = worst = 0.0
    for _, v in part:
        peak = max(peak, v)
        worst = max(worst, 1 - v / peak)
    daily = [v for h, v in part if h % 24 == 0]
    r = [y / x - 1 for x, y in zip(daily, daily[1:])]
    mean = sum(r) / len(r)
    sd = math.sqrt(sum((x - mean) ** 2 for x in r) / (len(r) - 1))
    return (part[-1][1] / part[0][1] - 1) * 100, mean / sd * math.sqrt(365), worst * 100


def show(name, equity, *span):
    ret, sharpe, fall = figures(equity, *span)
    print(f"  {name:<44}{ret:>8.1f}%{sharpe:>8.2f}{fall:>8.1f}%", flush=True)


HELD_BACK = ("2025-01-01", None)
STRESS = {
    "As submitted": {},
    "Fee tripled, 0.25% a trade": dict(cost=0.0025),
    "Three times all costs, 0.45% a trade": dict(cost=0.0045),
    "Orders 1 hour later": dict(delay=1),
    "Orders 6 hours later": dict(delay=6),
    "Orders 22 hours later": dict(delay=22),
    "24 coins ranked": dict(universe=24),
    "36 coins ranked": dict(universe=36),
    "5 coins a side": dict(side=5),
    "7 coins a side": dict(side=7),
    "Recent average 5 days": dict(recent=5),
    "Recent average 9 days": dict(recent=9),
    "Own average 290 days": dict(baseline=290),
    "Own average 440 days": dict(baseline=440),
    "Held 11 days": dict(hold=11),
    "Held 17 days": dict(hold=17),
    "Accounts ratio only": dict(ratios=(0,)),
    "Top trader ratio only": dict(ratios=(1,)),
    "Equal weights": dict(weights="equal"),
    **{f"Two halves, one renewed each {name}": dict(hold=2, every=7, offset=i + 3)
       for i, name in enumerate(("Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"))},
    **{f"One slice, renewed every 14 days from day {i + 1}": dict(hold=1, every=14, offset=i) for i in range(14)},
    "50% long and 50% short": dict(exposure=0.5),
    "BTC and ETH never held": dict(drop=("BTCUSDT", "ETHUSDT")),
    "Control: ranked by 7-day funding instead": dict(rank_by="funding"),
}
BYBIT = {
    "Accounts ratio only, Binance": (False, dict(ratios=(0,))),
    "Accounts ratio only, Bybit": (True, dict(ratios=(0,))),
    "  the same, 0.45% a trade": (True, dict(ratios=(0,), cost=0.0045)),
    "Bybit accounts and Binance top traders": (True, {}),
}
BYBIT_FILE = Path("artifacts/crowded-longs/bybit-ratios.json")
# The same coins under Bybit's names.
BYBIT_NAMES = {"1000SHIBUSDT": "SHIB1000USDT", "1000SATSUSDT": "10000SATSUSDT", "1MBABYDOGEUSDT": "1000000BABYDOGEUSDT",
               "TURBOUSDT": "1000TURBOUSDT", "NEIROUSDT": "1000NEIROCTOUSDT", "PUMPUSDT": "PUMPFUNUSDT"}
# OKX has its accounts ratio from February and its top trader ratio from 22 March 2024, and a coin needs 60 days of its own.
OKX_START = "2024-06-01"
OKX_NEIGHBOURS = ("24 coins ranked", "36 coins ranked", "5 coins a side", "7 coins a side", "Recent average 5 days",
                  "Recent average 9 days", "Own average 290 days", "Own average 440 days", "Held 11 days", "Held 17 days")
# Until this day OKX's daily reading moves with the price of the day before its stamp, so it was taken when that day began.
OKX_CHANGED = "2026-08-17"
OKX = {
    "Both ratios, OKX": ("okx", {}),
    "  the same, 0.45% a trade": ("okx", dict(cost=0.0045)),
    **{f"  {name}": ("okx", STRESS[name]) for name in OKX_NEIGHBOURS},
    "Accounts ratio only, OKX": ("okx", dict(ratios=(0,))),
    "Top trader ratio only, OKX": ("okx", dict(ratios=(1,))),
    "Older readings a day earlier: both ratios": ("earlier", {}),
    "  accounts ratio only": ("earlier", dict(ratios=(0,))),
    "  top trader ratio only": ("earlier", dict(ratios=(1,))),
    "Both ratios, Binance, only coins OKX has": ("binance", {}),
    "Accounts ratio only, Binance, same coins": ("binance", dict(ratios=(0,))),
    "Top trader ratio only, Binance, same coins": ("binance", dict(ratios=(1,))),
}
OKX_FILE = Path("artifacts/crowded-longs/okx-ratios.json")
OKX_API = "https://www.okx.com/api/v5/"
OKX_PLACEBOS = 200
PLACEBOS = 30
_market = _okx = None


def prepare_worker():
    global _market
    _market = Market()


def placebo(seed):
    return simulate(_market, rank_by=f"random {seed} ")["equity"]


def stress(name):
    return name, simulate(_market, **STRESS[name])["equity"]


def bybit_ratio(symbol):
    """Every daily reading Bybit has for one coin. The reading stamped day d is used after d has ended."""
    out, start, end = {}, day_of("2021-01-01"), day_of("2026-11-30")
    for a in range(start, end + 1, 500):
        url = (f"https://api.bybit.com/v5/market/account-ratio?category=linear&symbol={BYBIT_NAMES.get(symbol, symbol)}"
               f"&period=1d&limit=500&startTime={a * DAY}&endTime={min(a + 499, end) * DAY}")
        for attempt in range(8):
            try:
                with urllib.request.urlopen(url, timeout=30) as response:
                    answer = json.load(response)
            except OSError:
                answer = {}
            if answer.get("retCode") in (0, 10001):  # 10001: not listed there
                break
            time.sleep(2 ** attempt / 2)
        else:
            raise SystemExit(f"Bybit did not answer for {symbol}. It refuses requests from some countries and networks.")
        for x in answer["result"].get("list", ()):
            if float(x["buyRatio"]) and float(x["sellRatio"]):
                out[int(x["timestamp"]) // DAY] = float(x["buyRatio"]) / float(x["sellRatio"])
    return out


def bybit(name):
    other, changes = BYBIT[name]
    market = copy.copy(_market)
    if other:
        lo, hi = day_of("2020-12-01"), day_of("2026-12-01")
        market.ratio = {s: [Running({int(d): math.log(x) for d, x in days.items()}, lo, hi), _market.ratio[s][1]]
                        for s, days in json.loads(BYBIT_FILE.read_text()).items()}
    return name, simulate(market, **changes)["equity"]


def bybit_table():
    if not BYBIT_FILE.exists():
        with open(HERE / "data" / "symbols.csv") as f:
            symbols = [r["symbol"] for r in csv.DictReader(f)]
        with ThreadPoolExecutor(8) as pool:
            BYBIT_FILE.write_text(json.dumps(dict(zip(symbols, pool.map(bybit_ratio, symbols)))))
    found = json.loads(BYBIT_FILE.read_text())
    print(f"  Bybit has ratios for {sum(map(bool, found.values()))} of {len(found)} coins, {sum(map(len, found.values())):,} readings")
    print(f"  {'':<44}{'2022 to 2026':>25}   {'from 2025':>25}")
    with ProcessPoolExecutor(4, initializer=prepare_worker) as pool:
        for name, equity in pool.map(bybit, BYBIT):
            print(f"  {name:<44}" + "   ".join(f"{x[0]:>8.1f}%{x[1]:>7.2f}{x[2]:>8.1f}%"
                                              for x in (figures(equity), figures(equity, *HELD_BACK))), flush=True)


_okx_lock, _okx_next = threading.Lock(), [0.0]


def okx_get(path):
    """One answer of OKX's public API, at most nine requests a second. None if the contract does not exist (any more)."""
    for attempt in range(8):
        with _okx_lock:
            at = _okx_next[0] = max(_okx_next[0] + 0.11, time.time())
        time.sleep(max(0.0, at - time.time()))
        try:
            request = urllib.request.Request(OKX_API + path, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(request, timeout=30) as response:
                answer = json.load(response)
        except (OSError, ValueError, http.client.HTTPException):
            answer = {}
        if answer.get("code") in ("0", "51001"):
            return answer["data"] if answer["code"] == "0" else None
        time.sleep(1 + 2 ** attempt / 2)
    raise SystemExit(f"OKX did not answer {path}")


def okx_coin(row):
    """Every daily reading of both ratios, and 300 daily closes up to the coin's last month in this entry, which show whether
    the ticker is the same coin."""
    symbol, (year, month) = row["symbol"], map(int, row["last"].split("-"))
    name = re.sub("^(1000|1M)", "", symbol[:-4]).replace("LUNA2", "LUNA") + "-USDT-SWAP"
    ratios, start, end = [{}, {}], day_of("2024-02-01"), day_of("2026-12-01")
    if symbol == "LUNAUSDT":  # the coin that collapsed in 2022; OKX's LUNA is LUNA2
        return ratios, {}
    for i, kind in enumerate(("long-short-account-ratio-contract", "long-short-position-ratio-contract-top-trader")):
        before = end
        while before > start:
            page = okx_get(f"rubik/stat/contracts/{kind}?instId={name}&period=1Dutc&limit=100&end={before * DAY}")
            if page is None:
                return ratios, {}
            days = {int(at) // DAY: float(ratio) for at, ratio in page}
            ratios[i].update((d, ratio) for d, ratio in days.items() if d < end and ratio > 0)
            if not days or min(days) >= before:
                break
            before = min(days)
    until = min(end, day_of(f"{year + month // 12}-{month % 12 + 1:02}-01"))
    closes = okx_get(f"market/history-candles?instId={name}&bar=1Dutc&limit=300&after={until * DAY}") or ()
    return ratios, {int(x[0]) // DAY: float(x[4]) for x in closes}


def okx_markets():
    """Binance's prices with OKX's ratios as stamped, with its older ones moved to the day before, and with Binance's own ratios
    for the same coins. And the coins OKX does not have."""
    lo, hi, changed = day_of("2020-12-01"), day_of("2026-12-01"), day_of(OKX_CHANGED)
    markets, missing = {name: copy.copy(_market) for name in ("okx", "earlier", "binance")}, []
    for market in markets.values():
        market.ratio = {}
    for s, (ratios, closes) in json.loads(OKX_FILE.read_text()).items():
        unit = 1_000_000 if s.startswith("1M") else 1000 if s.startswith("1000") else 1
        days = _market.coins[s][0]
        gaps = [days[int(d)][0] / close / unit for d, close in closes.items() if int(d) in days]
        same = bool(ratios[0] and gaps) and abs(statistics.median(gaps) - 1) <= 0.05
        if not same:
            missing.append(s)
            for market in markets.values():
                market.ratio[s] = [Running({}, lo, hi)] * 2
            continue
        logs = [{int(d): math.log(x) for d, x in r.items()} for r in ratios]
        markets["okx"].ratio[s] = [Running(r, lo, hi) for r in logs]
        markets["earlier"].ratio[s] = [Running({d - (d < changed): x for d, x in r.items()}, lo, hi) for r in logs]
        markets["binance"].ratio[s] = _market.ratio[s]
    return markets, tuple(missing)


def okx_worker():
    global _okx
    prepare_worker()
    _okx = okx_markets()


def okx_missing():
    return _okx[1]


def okx(name):
    source, changes = OKX[name]
    run = simulate(_okx[0][source], first=OKX_START, **changes)
    return name, run["equity"], run["profit"]


def okx_without(coin):
    return simulate(_okx[0]["okx"], first=OKX_START, drop=(coin,))["equity"]


def okx_placebo(seed):
    return figures(simulate(_okx[0]["okx"], first=OKX_START, drop=_okx[1], rank_by=f"random {seed} ")["equity"])


def okx_table():
    if not OKX_FILE.exists():
        with open(HERE / "data" / "symbols.csv") as f:
            coins = list(csv.DictReader(f))
        with ThreadPoolExecutor(12) as pool:
            text = json.dumps(dict(zip((r["symbol"] for r in coins), pool.map(okx_coin, coins))))
        partial = OKX_FILE.with_suffix(".tmp")
        partial.write_text(text)
        partial.replace(OKX_FILE)
    found = json.loads(OKX_FILE.read_text())
    print(f"  OKX still has ratios for {sum(bool(r[0]) for r, _ in found.values())} of {len(found)} coins,"
          f" {sum(len(x) for r, _ in found.values() for x in r):,} readings")

    def line(name, equity):
        print(f"  {name:<44}" + "   ".join(f"{x[0]:>8.1f}%{x[1]:>7.2f}{x[2]:>8.1f}%"
                                          for x in (figures(equity), figures(equity, *HELD_BACK))), flush=True)
    with ProcessPoolExecutor(6, initializer=okx_worker) as pool:
        left_out = [s for s in pool.submit(okx_missing).result() if found[s][0][0]]
        main_run = None
        for name, equity, profit in pool.map(okx, OKX):
            if main_run is None:
                print(f"  Left out for another or no price at OKX: {', '.join(left_out)}")
                print(f"  {'':<44}{'June 2024 to Nov 2026':>25}   {'from 2025':>25}")
            line(name, equity)
            if main_run is None:
                main_run, best = figures(equity), max(profit, key=profit.get)
        line(f"Both ratios, OKX, without {best}", next(iter(pool.map(okx_without, [best]))))
        luck = list(pool.map(okx_placebo, range(OKX_PLACEBOS), chunksize=5))
    sharpes = sorted(x[1] for x in luck)
    print(f"  {OKX_PLACEBOS} random rankings of the same coins: median return {statistics.median(x[0] for x in luck):.1f}%,"
          f" median Sharpe {statistics.median(sharpes):.2f}, 95th percentile {sharpes[int(OKX_PLACEBOS * 0.95) - 1]:.2f}, best {sharpes[-1]:.2f};"
          f" {sum(x >= main_run[1] for x in sharpes)} reach {main_run[1]:.2f}")


def thin(report):
    curve = report["equityCurves"]["USDT"]
    last = {x["timestamp"] // (DAY * 10 ** 6): x for x in curve}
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
    submitted = json.loads((HERE / "result.json").read_text())
    different = [k for k, v in thin(report).items() if k not in TIMING and submitted.get(k) != v]
    print("Your run and the submitted result.json:", f"DIFFERENT in {different}" if different else "identical")
    if different:
        yours, mine = (float(x["currencies"][0]["endingBalance"]) for x in (report, submitted))
        print(f"  Ending balance {yours:,.2f} in yours, {mine:,.2f} in the submitted one ({(yours / mine - 1) * 100:+.2f}%)")

    engine = defaultdict(list)
    for x in report["fills"]:
        at = x["eventTime"] // 10 ** 9
        engine[at // 86400, x["marketKey"].rsplit("/")[-1]].append(
            ((1 if x["side"] == "buy" else -1) * float(x["lastQty"]), float(x["lastPx"])))
    mine = {(day, s): (q, at) for day, s, q, at in run["fills"]}
    both = mine.keys() & engine.keys()
    price = sum(all(abs(at - mine[k][1]) < 1e-9 for _, at in engine[k]) for k in both)
    size = sum(abs(sum(q for q, _ in engine[k]) - mine[k][0]) * mine[k][1] <= max(0.01 * abs(mine[k][0]) * mine[k][1], 150) for k in both)
    print(f"Trades, one per coin and day: {len(engine)} in the Engine, {len(mine)} here, {len(both)} on the same coin and day.")
    print(f"  Of those, {price} at the same price and {size} of the same size (within 1% or 150 USDT, about one lot of BTC).")
    end = report["currencies"][0]["endingBalance"]
    print(f"Final balance: {end:,.2f} in the Engine, {run['equity'][-1][1]:,.2f} here ({run['equity'][-1][1] / end * 100 - 100:+.2f}%)")


def holdings(market, run):
    """How many coins are held and how large they are, at the end of every day."""
    equity, bought, held, counts, sizes = dict(run["equity"]), defaultdict(list), defaultdict(float), [], []
    for day, s, q, _ in run["fills"]:
        bought[day].append((s, q))
    for day in range(min(bought), max(bought)):
        for s, q in bought[day]:
            held[s] += q
        today = [(abs(q) * market.coins[s][0][day][0] / equity[day * 24 + 23] * 100, s, str(date_of(day)))
                 for s, q in held.items() if abs(q) > 1e-9 and day in market.coins[s][0]]
        counts.append(len(today))
        sizes += today
    usual = sum(0.5 <= x[0] <= 7 for x in sizes) / len(sizes) * 100
    print(f"\n  Coins held {statistics.median(counts):.0f} (median), {usual:.0f}% of positions between 0.5% and 7% of equity,"
          f" largest {max(sizes)[0]:.1f}% ({max(sizes)[1]}, {max(sizes)[2]})")
    print(f"  Trades a day {len(run['fills']) / len(counts):.0f}, median {statistics.median(abs(q * at) for _, _, q, at in run['fills']):,.0f} USDT")
    btc = market.coins["BTCUSDT"][0]
    print("  BTC " + ", ".join(f"{a} to {b}: {(btc[day_of(b)][0] / btc[day_of(a) - 1][0] - 1) * 100:+.0f}%"
                              for a, b in (("2022-03-01", "2026-11-30"), ("2022-03-01", "2024-12-31"), ("2025-01-01", "2026-11-30"))))


def main():
    market = Market()
    run = simulate(market)
    if REPORT.exists():
        report = json.loads(REPORT.read_text(encoding="utf-8-sig"))
        if "--write" in sys.argv:
            write_result(report)
        compare(report, run)
    else:
        print(f"No report at {REPORT}, so there is nothing to compare.")
    print(f"\n  {'Second calculation, hourly':<44}{'return':>9}{'Sharpe':>8}{'fall':>9}")
    show("1 March 2022 to 30 November 2026", run["equity"])
    show("To 2024", run["equity"], None, "2025-01-01")
    show("From 2025", run["equity"], *HELD_BACK)
    for y in range(2022, 2027):
        show(str(y), run["equity"], f"{y}-01-01", f"{y + 1}-01-01")
    holdings(market, run)
    price = sum(run["profit"].values()) - run["funding"]
    print(f"\n  Profit from prices after costs {price:,.0f}, from funding {run['funding']:,.0f}")
    recent = simulate(market, first="2025-01-01")["profit"]
    for name, profit in (("Whole period", run["profit"]), ("From 2025, fresh account", recent)):
        order = sorted(profit.items(), key=lambda x: -x[1])
        print(f"  {name}: {sum(v > 0 for _, v in order)} of {sum(v != 0 for _, v in order)} coins made money, total {sum(profit.values()):,.0f}")
        print("    best ", ", ".join(f"{s} {v:,.0f}" for s, v in order[:4]))
        print("    worst", ", ".join(f"{s} {v:,.0f}" for s, v in order[:-5:-1]))


def stress_tables():
    single = []
    print(f"  {'':<44}{'2022 to 2026':>25}   {'from 2025':>25}")
    with ProcessPoolExecutor(6, initializer=prepare_worker) as pool:
        for name, equity in pool.map(stress, STRESS):
            a, b = figures(equity), figures(equity, *HELD_BACK)
            if name.startswith("One slice"):
                single.append(b)
            print(f"  {name:<44}" + "   ".join(f"{x[0]:>8.1f}%{x[1]:>7.2f}{x[2]:>8.1f}%" for x in (a, b)), flush=True)
        luck = [figures(e)[:2] + figures(e, *HELD_BACK)[:2] for e in pool.map(placebo, range(PLACEBOS))]
    print(f"  One slice from 2025: median return {statistics.median(x[0] for x in single):.1f}%, worst {min(x[0] for x in single):.1f}%,"
          f" best {max(x[0] for x in single):.1f}%, largest drawdown {max(x[2] for x in single):.1f}%")
    for i, span in ((0, "2022 to 2026"), (2, "from 2025")):
        print(f"  {PLACEBOS} random rankings, {span}: median return {statistics.median(x[i] for x in luck):.1f}%, best {max(x[i] for x in luck):.1f}%,"
              f" median Sharpe {statistics.median(x[i + 1] for x in luck):.2f}, best {max(x[i + 1] for x in luck):.2f}")


if __name__ == "__main__":
    stress_tables() if "--stress" in sys.argv else bybit_table() if "--bybit" in sys.argv else okx_table() if "--okx" in sys.argv else main()
