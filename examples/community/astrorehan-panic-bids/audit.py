#!/usr/bin/env python3
"""Rebuild every trade from the candle files without the Engine, compare it with the Engine's report, print the README.

audit.py            check the ten documents, compare fills, fees and final balance, print the tables, check result.json
audit.py --stress   the stress table in evidence.md (needs no Engine run)
audit.py --more     the same rules on the next twenty coins, on December 2026 and on LUNA (downloads about 1,900 small files)
audit.py --before   the same rules before the backtest, July 2018 to May 2020 (downloads about 400 small files)
audit.py --minutes  what each exit would have cost on real one-minute candles (downloads about 1,100 small files)
Standard library only.
"""

import argparse
import csv
import hashlib
import io
import json
import sys
import zipfile
from collections import namedtuple
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from decimal import ROUND_DOWN, ROUND_HALF_EVEN, Decimal, getcontext
from pathlib import Path

from prepare_data import COINS, candles, fetch, months

getcontext().prec = 28
HERE = Path(__file__).resolve().parent
CAPITAL, SLOT = Decimal(10_000), Decimal(800)
MAKER, TAKER = Decimal("0.001"), Decimal("0.0015")
SPLIT = "2025-01-01"  # the rules were fixed on data before this day
# Places 11 to 30 by the same May 2020 volume, stablecoins left out.
NEXT = "XTZ TRX MATIC TFUEL XLM VET THETA OMG NEO ZEC ONT DASH ZRX XMR ZIL BAT IOST QTUM ATOM ALGO".split()
Candle = namedtuple("Candle", "time open high low close")
Trade = namedtuple("Trade", "coin entered left size bought sold fees profit")
UNSEEN = {"TFUEL", "THETA", "OMG", "ZRX", "IOST"}
# The ten largest of the 18 USDT markets by June 2018 volume, stablecoin left out. BCC stopped in November 2018.
EARLY = "BTC EOS ETH BNB BCC XRP ADA ONT TRX LTC".split()


def stamp(text):
    return int(datetime.fromisoformat(text).replace(tzinfo=timezone.utc).timestamp() * 1000)


def day(time):
    return datetime.fromtimestamp((time - 1) / 1000, timezone.utc).strftime("%Y-%m-%d")


def load(folder, coin):
    with open(folder / f"{coin}.csv", newline="") as file:
        rows = csv.reader(file)
        next(rows)
        return [Candle(int(r[0]), *map(Decimal, r[1:5])) for r in rows]


def ranges(candles, length):
    """Wilder's average true range: a plain mean until it is full, then 1/length smoothing."""
    out, value, last = [], Decimal(0), None
    for n, c in enumerate(candles):
        true = c.high - c.low if last is None else max(c.high, last) - min(c.low, last)
        weight = min(n + 1, length)
        value += (true - value) / weight
        last = c.close
        out.append(value if n + 1 >= length else None)
    return out


def replay(coin, candles, distance="3", length=180, hold=1, maker=MAKER, taker=TAKER, through="0", late=0, age=0,
           market_exit=False, at_close=False, slot=SLOT):  # fmt: skip
    """One coin: rest a bid for the next candle whenever flat, sell `hold` candles after the one that filled it."""
    tick, step = (Decimal(1).scaleb(-n) for n in COINS.get(coin, (8, 8)))
    atr, distance, through = ranges(candles, length), Decimal(distance), Decimal(through)
    trades, i = [], age + 1
    while i < len(candles):
        known = i - 1 - age
        if atr[known] is None:
            i += 1
            continue
        bid = (candles[known].close - distance * atr[known]).quantize(tick, ROUND_HALF_EVEN)
        size = (slot / bid).quantize(step, ROUND_DOWN) if bid > 0 else Decimal(0)
        candle = candles[i]
        if size == 0 or candle.low > bid * (1 - through):
            i += 1
            continue
        bought = candle.close if at_close else min(bid, candle.open)
        entry_fee = max(maker, taker) if at_close else maker
        out = min(i + hold + late, len(candles) - 1)
        sold = candles[out].close
        if market_exit:  # the Engine's rule for a market order sent at a candle's close
            sold = (sold - (sold - candles[out].low) / 2).quantize(tick, ROUND_HALF_EVEN)
        fees = size * (bought * entry_fee + sold * taker)
        trades.append(Trade(coin, i, out, size, bought, sold, fees, size * (sold - bought) - fees))
        i = out + 1
    return trades


def curve(book, trades):
    """Equity at every candle close, open positions at the close."""
    times = [c.time for c in book["BTC"]]
    change = dict.fromkeys(times, Decimal(0))
    for t in trades:
        candles, before = book[t.coin], t.bought
        for k in range(t.entered, t.left + 1):
            mark = t.sold if k == t.left else candles[k].close
            change[candles[k].time] += t.size * (mark - before)
            before = mark
        change[candles[t.entered].time] -= t.fees / 2
        change[candles[t.left].time] -= t.fees / 2
    total, out = CAPITAL, []
    for time in times:
        total += change[time]
        out.append((time, total))
    return out


def measure(equity, trades, first=None, last=None):
    """Return on the starting capital, daily Sharpe (365 days) and deepest fall in points of that capital."""
    days, base, peak, fall = {}, None, None, Decimal(0)
    for time, value in equity:
        if last and time > last:
            break
        if first and time <= first:
            base = peak = value
            continue
        if base is None:
            base = peak = CAPITAL
        peak = max(peak, value)
        fall = max(fall, peak - value)
        days[day(time)] = value
    values = [float(v) for v in [base, *days.values()]]
    moves = [b - a for a, b in zip(values, values[1:])]
    mean = sum(moves) / len(moves)
    spread = (sum((m - mean) ** 2 for m in moves) / (len(moves) - 1)) ** 0.5
    scale = 100 / float(CAPITAL)
    won = sum(t.profit > 0 for t in trades)
    basis = sum(float(t.profit / (t.size * t.bought)) for t in trades) / max(len(trades), 1) * 1e4
    return dict(total=(values[-1] - values[0]) * scale, sharpe=mean / spread * 365**0.5 if spread else 0.0,
                fall=float(fall) * scale, trades=len(trades), won=100 * won / max(len(trades), 1), basis=basis)  # fmt: skip


def row(name, m):
    print(f"| {name} | {m['total']:+.1f}% | {m['sharpe']:.2f} | {m['fall']:.1f}% | {m['trades']} | "
          f"{m['won']:.0f}% | {m['basis']:+.0f} bp |")  # fmt: skip


def between(book, trades, first, last):
    return [t for t in trades if (not first or book[t.coin][t.entered].time > first)
            and (not last or book[t.coin][t.entered].time <= last)]  # fmt: skip


def period(name, book, trades, equity, first=None, last=None):
    row(name, measure(equity, between(book, trades, first, last), first, last))


def run(book, coins=None, **rules):
    return [t for coin in coins or COINS for t in replay(coin, book[coin], **rules)]


def head(report):
    """The Engine's result.json without its four long lists. They name every withdrawn bid and take several hundred MB."""
    text = ""
    with open(report / "result.json", encoding="utf-8") as file:
        while '"orders":' not in text:
            text += file.read(1 << 16)
    with open(report / "result.json", "rb") as file:
        file.seek(-(1 << 14), 2)
        tail = file.read().decode("utf-8", "ignore")
    result = json.loads(text[: text.index('"orders":')].rstrip().rstrip(",") + "}")
    result.update(orders=[], fills=[], positions=[], accounts=[])
    return result | json.loads("{" + tail[tail.index('"funding":') :])


def documents():
    """The ten strategy documents may differ in the name of the market only."""
    base = (HERE / "strategy.json").read_text()
    swap = lambda coin: base.replace("BTC", coin).replace("-btc", f"-{coin.lower()}")
    same = all((HERE / f"coins/{coin}.json").read_text() == swap(coin) for coin in COINS if coin != "BTC")
    print("The ten documents " + ("differ in the market's name only" if same else "ARE NOT the same rules"))
    return same


def compare(book, trades, report):
    fee = lambda value: value.quantize(Decimal("1e-8"), ROUND_HALF_EVEN)
    mine = []
    for t in trades:
        mine.append((book[t.coin][t.entered].time, t.coin, "Buy", t.size, t.bought, fee(t.size * t.bought * MAKER)))
        mine.append((book[t.coin][t.left].time, t.coin, "Sell", t.size, t.sold, fee(t.size * t.sold * TAKER)))
    theirs = []
    with open(report / "fills.csv", newline="") as file:
        for r in csv.DictReader(file):
            time = stamp(r["EventTime"][:19])
            theirs.append((time, r["MarketKey"].split("/")[-1][:-4], r["Side"], Decimal(r["LastQty"]),
                           Decimal(r["LastPx"]), Decimal(r["Commission"].split()[0])))
    same = len(set(mine) & set(theirs))
    print(f"Engine fills {len(theirs)}, rebuilt {len(mine)}, identical in time, coin, side, size, price and fee: {same}")
    end = Decimal(str(head(report)["currencies"][0]["endingBalance"]))
    ours = CAPITAL + sum(t.profit for t in trades)
    print(f"Final USDT: Engine {end:.4f}, rebuilt {ours:.4f}")
    return same == len(theirs) == len(mine) and abs(end - ours) < Decimal("0.01")


def compact(report):
    """What is committed as result.json: the Engine's own figures, with the equity curve at month ends."""
    result = head(report)
    points = result["equityCurves"]["USDT"]
    month = lambda p: day(p["timestamp"] // 1_000_000)[:7]
    result["equityCurves"] = {"USDT": [a for a, b in zip(points, points[1:] + [None]) if not b or month(a) != month(b)]}
    result["currencies"] = [c for c in result["currencies"] if c["currency"] == "USDT"]
    return result


def tables(book, trades):
    equity, split = curve(book, trades), stamp(SPLIT)
    print("\n| Period | Return | Sharpe | Deepest fall | Trades | Won | Mean trade |\n|---|---:|---:|---:|---:|---:|---:|")
    period("June 2020 to November 2026", book, trades, equity)
    period("June 2020 to 2024, used to choose the rules", book, trades, equity, None, split)
    period("2025 to November 2026, opened once", book, trades, equity, split)
    for year in range(2020, 2027):
        first, last = stamp(f"{year}-01-01"), stamp(f"{year + 1}-01-01")
        period(str(year), book, trades, equity, first if year > 2020 else None, last)
    print("\n| Coin | Trades | Profit (USDT) | Since 2025 |\n|---|---:|---:|---:|")
    for coin in COINS:
        own = [t for t in trades if t.coin == coin]
        late = sum(t.profit for t in between(book, own, split, None))
        print(f"| {coin} | {len(own)} | {sum(t.profit for t in own):+.0f} | {late:+.0f} |")
    days, before = {}, CAPITAL
    for time, value in equity:
        days[day(time)] = days.get(day(time), 0) + value - before
        before = value
    ranked = sorted(days, key=days.get)
    show = lambda names: ", ".join(f"{n} {float(days[n]) / 100:+.1f}%" for n in names)
    print(f"\nWorst days: {show(ranked[:5])}\nBest days: {show(ranked[:-6:-1])}")
    best = max(trades, key=lambda t: t.profit)
    print(f"Total without the best trade ({best.coin} {day(book[best.coin][best.entered].time)}): "
          f"{float(equity[-1][1] - CAPITAL - best.profit) / 100:+.1f}%, without the ten best days: "
          f"{float(equity[-1][1] - CAPITAL - sum(days[d] for d in ranked[-10:])) / 100:+.1f}%")  # fmt: skip
    recent = [d for d in ranked if d >= SPLIT]
    print(f"Since 2025 without its best day {recent[-1]}: {float(sum(days[d] for d in recent[:-1])) / 100:+.1f}%")
    recent = measure(equity, between(book, trades, split, None), split)
    years = (equity[-1][0] - split) / 86_400_000 / 365
    print(f"t-statistic of the daily results since 2025: {recent['sharpe'] * years**0.5:.1f}")
    held = {}
    for t in trades:
        for k in range(t.entered, t.left + 1):
            held[book[t.coin][k].time] = held.get(book[t.coin][k].time, 0) + 1
    total = sum(1 for c in book["BTC"]) - 180
    print(f"Days with a fill: {len({day(book[t.coin][t.entered].time) for t in trades})}. Candles with any position: "
          f"{100 * len(held) / total:.1f}%. Average share of the slots in use: {sum(held.values()) / total * 10:.1f}%. "
          f"Candles with all ten in use: {sum(n == 10 for n in held.values())}")  # fmt: skip
    drops = sorted(float(1 - t.bought / book[t.coin][t.entered - 1].close) * 100 for t in trades)
    low, middle, high = (drops[len(drops) * n // 10] for n in (1, 5, 9))
    print(f"Filled below the last close by: median {middle:.1f}%, a tenth less than {low:.1f}%, a tenth more than {high:.1f}%")
    hold = lambda first, coins: sum(
        float(book[c][-1].close / next(x.open for x in book[c] if x.time > first)) - 1 for c in coins) / len(coins) * 100
    for name, first in (("June 2020", stamp("2020-06-01")), ("2025", split)):
        print(f"Bought and held from {name}: BTC {hold(first, ['BTC']):+.0f}%, the ten coins equally {hold(first, list(COINS)):+.0f}%")


def stress(book):
    split = stamp(SPLIT)
    print("| Variation | Since June 2020 | Sharpe | Deepest fall | Since 2025 | Sharpe | Deepest fall |\n|---|---:|---:|---:|---:|---:|---:|")
    best = max(COINS, key=lambda c: sum(t.profit for t in replay(c, book[c])))
    late = max(COINS, key=lambda c: sum(t.profit for t in between(book, replay(c, book[c]), split, None)))
    cases = [("As submitted", {})]
    cases += [("Exchange fees three times as high (0.30%)", dict(maker=Decimal("0.003"), taker=Decimal("0.0035")))]
    cases += [("All costs three times as high (0.30% and 0.45%)", dict(maker=Decimal("0.003"), taker=Decimal("0.0045")))]
    cases += [("Exit as an Engine market order (half the candle's range)", dict(market_exit=True))]
    cases += [("Exit one candle later", dict(late=1)), ("Bids set from a candle that is four hours old", dict(age=1))]
    cases += [("Bids fill only if the price goes 0.5% beyond them", dict(through="0.005"))]
    cases += [(f"Without {best}, the best coin", dict(coins=[c for c in COINS if c != best]))]
    if late != best:
        cases += [(f"Without {late}, the best coin since 2025", dict(coins=[c for c in COINS if c != late]))]
    cases += [(f"Distance {d} ATR", dict(distance=d)) for d in ("2.4", "2.7", "3.3", "3.6")]
    cases += [(f"ATR over {n} candles", dict(length=n)) for n in (90, 144, 216, 360)]
    cases += [("Sold at the close of the candle that filled (only here, not in the document)", dict(hold=0))]
    cases += [("Control: buy at that candle's close instead", dict(at_close=True))]
    for name, rules in cases:
        trades = run(book, **rules)
        equity = curve(book, trades)
        a, b = measure(equity, trades), measure(equity, between(book, trades, split, None), split)
        print(f"| {name} | {a['total']:+.1f}% | {a['sharpe']:.2f} | {a['fall']:.1f}% | "
              f"{b['total']:+.1f}% | {b['sharpe']:.2f} | {b['fall']:.1f}% |", flush=True)  # fmt: skip


def download(coins, dates):
    jobs = [(f"{coin}USDT", date) for coin in coins for date in dates]
    with ThreadPoolExecutor(16) as pool:
        parts = list(pool.map(candles, jobs))
    return {coin: [Candle(r[0], *map(Decimal, r[1:5])) for (s, _), part in zip(jobs, parts) if s == f"{coin}USDT"
                   for r in part] for coin in coins}  # fmt: skip


def more(book):
    """Three checks made once, after the rules and the entry were finished."""
    head = "Return | Sharpe | Deepest fall | Trades | Won | Mean trade |\n|---|---:|---:|---:|---:|---:|---:|"
    split = stamp(SPLIT)
    wide = {**book, **download(NEXT, list(months()))}
    trades = run(wide, coins=NEXT, slot=SLOT / 2)
    equity = curve(wide, trades)
    print(f"| The next twenty coins, 400 USDT a bid | {head}")
    period("June 2020 to November 2026", wide, trades, equity)
    period("June 2020 to 2024", wide, trades, equity, None, split)
    period("2025 to November 2026", wide, trades, equity, split)
    new = [t for t in trades if t.coin in UNSEEN]
    period("Only the five never looked at before", wide, new, curve(wide, new))
    period("The same five, 2025 to November 2026", wide, new, curve(wide, new), split)
    profit = {c: sum(t.profit for t in trades if t.coin == c) for c in NEXT}
    print(f"\n{sum(p > 0 for p in profit.values())} of 20 coins made money: "
          + ", ".join(f"{c} {p:+.0f}" for c, p in sorted(profit.items(), key=lambda x: -x[1])))  # fmt: skip

    fresh = download(COINS, [f"2026-12-{n:02d}" for n in range(1, 31)])
    longer = {coin: book[coin] + fresh[coin] for coin in COINS}
    trades, first = run(longer), stamp("2026-12-01")
    print(f"\n| The ten coins after the data of the backtest | {head}")
    period("1 to 30 December 2026", longer, trades, curve(longer, trades), first)

    luna = {**book, **download(["LUNA"], [m for m in months() if m <= "2022-05"])}
    trades = replay("LUNA", luna["LUNA"])
    crash = between(luna, trades, stamp("2022-05-07"), None)
    print(f"\nLUNA, 800 USDT a bid: {sum(t.profit for t in trades):+.0f} USDT in {len(trades)} trades up to May 2022, of which "
          f"{sum(t.profit for t in crash):+.0f} in {len(crash)} trades from 7 May 2022. Worst trade "
          f"{min(t.profit for t in trades):+.0f}")  # fmt: skip


def before():
    """The rules, fixed on later data, on the 23 months before the first candle used to make them."""
    dates = [f"{year}-{n:02d}" for year in (2018, 2019, 2020) for n in range(1, 13) if "2018-06" <= f"{year}-{n:02d}" <= "2020-05"]
    book = download(EARLY, dates)
    print("| July 2018 to May 2020 | Return | Sharpe | Deepest fall | Trades | Won | Mean trade |\n|---|---:|---:|---:|---:|---:|---:|")
    trades = run(book, coins=EARLY)
    equity = curve(book, trades)
    period("The same rules", book, trades, equity)
    for year in (2018, 2019, 2020):
        period(str(year), book, trades, equity, stamp(f"{year}-01-01") if year > 2018 else None, stamp(f"{year + 1}-01-01"))
    best = max(EARLY, key=lambda c: sum(t.profit for t in trades if t.coin == c))
    for name, rules in {
        "Fees and slippage tripled": dict(maker=Decimal("0.003"), taker=Decimal("0.0045")), "Sold one candle later": dict(late=1),
        "Bids set from a candle that is four hours old": dict(age=1), "Filled only if the price goes 0.5% below the bid": dict(through="0.005"),
        f"Without {best}, the best coin": dict(coins=[c for c in EARLY if c != best]),
        **{f"Distance {d} ATR": dict(distance=d) for d in ("2.4", "2.7", "3.3", "3.6")},
        **{f"ATR over {n} candles": dict(length=n) for n in (90, 144, 216, 360)}, "Control: bought at the close": dict(at_close=True),
    }.items():  # fmt: skip
        other = run(book, **{"coins": EARLY, **rules})
        row(name, measure(curve(book, other), other))
    days, last = {}, CAPITAL
    for time, value in equity:
        days[day(time)] = days.get(day(time), 0) + value - last
        last = value
    ranked = sorted(days, key=days.get)
    print("\nWorst days: " + ", ".join(f"{d} {float(days[d]) / 100:+.1f}%" for d in ranked[:5]) + "\nBest days: "
          + ", ".join(f"{d} {float(days[d]) / 100:+.1f}%" for d in ranked[:-6:-1]))  # fmt: skip
    print("Per coin: " + ", ".join(f"{c} {sum(t.profit for t in trades if t.coin == c):+.0f}" for c in EARLY))
    print(f"Bought and held: BTC {float(book['BTC'][-1].close / book['BTC'][180].open - 1) * 100:+.0f}%")


def minute_file(job):
    """Binance's one-minute candles of one coin and day: {opening time: (low, close, volume, quote volume)}."""
    coin, date = job
    name = f"{coin}USDT-1m-{date}.zip"
    url = f"https://data.binance.vision/data/spot/daily/klines/{coin}USDT/1m/{name}"
    body = fetch(url)
    if body is None:
        return {}
    if hashlib.sha256(body).hexdigest() != fetch(url + ".CHECKSUM").decode().split()[0]:
        sys.exit(f"{name} does not match Binance's own checksum")
    with zipfile.ZipFile(io.BytesIO(body)) as archive:
        rows = csv.reader(io.TextIOWrapper(archive.open(archive.namelist()[0])))
        rows = [r for r in rows if r[0].isdigit() and float(r[5]) > 0]
    scale = lambda time: time // 1000 if time > 10**14 else time
    return {scale(int(r[0])): (Decimal(r[3]), Decimal(r[4]), Decimal(r[5]), Decimal(r[7])) for r in rows}


def minutes(book):
    """Sell in the first minute after the exit candle instead of at its close, and pay the plain 0.10% fee."""
    trades, split = run(book), stamp(SPLIT)
    leave = lambda t: book[t.coin][t.left].time
    jobs = sorted({(t.coin, day(leave(t) + 1)) for t in trades})
    with ThreadPoolExecutor(16) as pool:
        files = dict(zip(jobs, pool.map(minute_file, jobs)))
    first = [files[t.coin, day(leave(t) + 1)].get(leave(t)) for t in trades]
    known = [(t, m) for t, m in zip(trades, first) if m]
    print(f"{len(known)} of {len(trades)} exits have a traded minute right after them. "
          f"In {sum(m[1] < t.sold * Decimal('0.99') for t, m in known)} of them that minute ended more than 1% below the close\n")
    print("| Sold at | Mean against the close | Since June 2020 | Sharpe | Since 2025 | Sharpe |\n|---|---:|---:|---:|---:|---:|")
    prices = {
        "The candle's close, 0.15% (as submitted)": None,
        "The average price of the next minute, 0.10%": lambda m: m[3] / m[2],
        "The last price of the next minute, 0.10%": lambda m: m[1],
        "The lowest price of the next minute, 0.10%": lambda m: m[0],
    }
    for name, price in prices.items():
        moved, gap = [], []
        for t, m in zip(trades, first):
            if price and m:
                sold = price(m)
                gap.append(float(sold / t.sold - 1) * 1e4)
                fees = t.size * (t.bought + sold) * MAKER
                t = t._replace(sold=sold, fees=fees, profit=t.size * (sold - t.bought) - fees)
            moved.append(t)
        equity = curve(book, moved)
        a, b = measure(equity, moved), measure(equity, between(book, moved, split, None), split)
        print(f"| {name} | {sum(gap) / max(len(gap), 1):+.1f} bp | {a['total']:+.1f}% | {a['sharpe']:.2f} | "
              f"{b['total']:+.1f}% | {b['sharpe']:.2f} |")  # fmt: skip


def main():
    cli = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    cli.add_argument("--data", type=Path, default=Path("artifacts/panic-bids"))
    cli.add_argument("--report", type=Path, default=Path("artifacts/reports/panic-bids"))
    cli.add_argument("--stress", action="store_true")
    cli.add_argument("--more", action="store_true")
    cli.add_argument("--before", action="store_true")
    cli.add_argument("--minutes", action="store_true")
    cli.add_argument("--write-result", action="store_true", help="replace result.json instead of checking it")
    args = cli.parse_args()
    if args.before:
        return before()
    book = {coin: load(args.data, coin) for coin in COINS}
    if args.stress:
        return stress(book)
    if args.more:
        return more(book)
    if args.minutes:
        return minutes(book)
    trades = run(book)
    good = documents() & compare(book, trades, args.report)
    result, path = compact(args.report), HERE / "result.json"
    if args.write_result:
        path.write_bytes((json.dumps(result, indent=2) + "\n").encode())
    else:
        clock = {"runStarted", "runFinished", "elapsedSeconds"}
        plain = lambda r: {k: v for k, v in r.items() if k not in clock}
        match = plain(json.loads(path.read_text())) == plain(result)
        print("result.json: " + ("matches this run" if match else "DIFFERS from this run"))
        good &= match
    tables(book, trades)
    if not good:
        sys.exit("\nThe rebuild and the Engine disagree.")


if __name__ == "__main__":
    main()
