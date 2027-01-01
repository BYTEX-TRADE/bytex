#!/usr/bin/env python3
"""The rules of the entry, unchanged, on candles of other exchanges. Downloads about 3,500 small answers of public interfaces.

venues.py                       Coinbase, OKX and Bitfinex, June 2020 to November 2026, and Bitfinex from September 2017 to June 2018
venues.py coinbase              one of them: coinbase, okx, bitfinex or early
Standard library only. Uses the Binance candles of prepare_data.py to see which trades the entry made too.
"""

import argparse
import hashlib
import json
import sys
import threading
import time
import urllib.error
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

sys.dont_write_bytecode = True  # leave no cache folder in the entry
import audit
from audit import CAPITAL, SPLIT, Candle, between, day, load, measure, period, replay, row, stamp

FOUR_HOURS = 14_400_000
MINE = list(audit.COINS)
# The ten largest markets of each exchange by traded value in May 2020 (early: August 2017, markets with a full month
# of data), stablecoins left out. The lists never change.
VENUES = {
    "coinbase": ("USD", "BTC ETH LINK XRP BCH LTC ZRX OMG XTZ XLM", "2020-05-01", "2020-06-01", "2026-12-01"),
    "okx": ("USDT", "BTC ETH OKB BCH ETC KNC LTC XTZ XRP QTUM", "2020-05-01", "2020-06-01", "2026-12-01"),
    "bitfinex": ("USD", "BTC ETH EOS XRP LTC BAB OMG BSV XTZ IOT", "2020-05-01", "2020-06-01", "2026-12-01"),
    "early": ("USD", "BTC ETH OMG IOT LTC XMR XRP ETC DSH EOS", "2017-08-02", "2017-09-01", "2018-07-01"),
}  # fmt: skip
PACE = {"coinbase": 8, "okx": 8, "bitfinex": 0.4}  # requests a second, below each exchange's limit
SHA256 = {
    "coinbase": "1a2e92c68f09a90fdcbe574337e3c39f427e59d6096150ffc92749567a1e9385",
    "okx": "62ff8831edbd7eeba011c5ef43321008ffd34ff6558210f8bc4e59dca4978f50",
    "bitfinex": "f6f5f5ba673861ac4c2d20c4c2665ff034d4ba338174426b28161baf55ab5fe6",
    "early": "5017771a050748cf373e82f6bd09e581a89206a1614122030e3d0fdacf08c80e",
}


class Source:
    """One exchange's public candle interface, never asked faster than its pace."""

    def __init__(self, name):
        self.name, self.gap, self.lock, self.free = name, 1 / PACE[name], threading.Lock(), 0.0

    def get(self, url):
        for attempt in range(8):
            with self.lock:
                at = self.free = max(time.time(), self.free + self.gap)
            time.sleep(max(0, at - time.time()))
            pause = 2**attempt
            try:
                request = urllib.request.Request(url, headers={"User-Agent": "bytex-example/1"})
                with urllib.request.urlopen(request, timeout=20) as response:
                    return json.load(response, parse_float=str, parse_int=str)
            except urllib.error.HTTPError as error:
                if error.code == 404 or attempt == 7:
                    raise
                if error.code == 429:
                    pause = 60  # asked too often, for instance by another program
            except OSError:
                if attempt == 7:
                    raise
            time.sleep(pause)

    def page(self, coin, first, last):
        """Candles that open in [first, last) as (time, open, high, low, close, volume), four hours or one."""
        if self.name == "coinbase":
            text = lambda ms: datetime.fromtimestamp(ms / 1000, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            url = f"https://api.exchange.coinbase.com/products/{coin}-USD/candles?granularity=3600"
            return [(int(r[0]) * 1000, r[3], r[2], r[1], r[4], r[5])
                    for r in self.get(f"{url}&start={text(first)}&end={text(last - 3_600_000)}")]  # fmt: skip
        if self.name == "okx":
            url = f"https://www.okx.com/api/v5/market/history-candles?instId={coin}-USDT&bar=4H&limit=100"
            return [(int(r[0]), *r[1:6]) for r in self.get(f"{url}&after={last}&before={first - 1}")["data"]]
        url = f"https://api-pub.bitfinex.com/v2/candles/trade:1h:t{coin}USD/hist?limit=10000&sort=1"
        return [(int(r[0]), r[1], r[3], r[4], r[2], r[5]) for r in self.get(f"{url}&start={first}&end={last - 1}")]

    def candles(self, coin, first, last):
        size = {"coinbase": 300 * 3_600_000, "okx": 100 * FOUR_HOURS, "bitfinex": 10_000 * 3_600_000}[self.name]
        with ThreadPoolExecutor(12) as pool:
            pages = pool.map(lambda at: self.page(coin, at, min(at + size, last)), range(first, last, size))
            rows = sorted({r[0]: r for page in pages for r in page if first <= r[0] < last}.values())
        out = {}
        for opened, *values in rows:
            start, high, low, close, volume = map(Decimal, values)
            if volume <= 0:
                continue
            end = opened // FOUR_HOURS * FOUR_HOURS + FOUR_HOURS
            have, traded = out.get(end, (None, Decimal(0)))
            have = Candle(end, have.open, max(have.high, high), min(have.low, low), close) if have else Candle(end, start, high, low, close)
            out[end] = have, traded + volume * close
        return list(out.values())


def venue(name, keep):
    quote, coins, first, begin, last = VENUES[name]
    coins, begin = coins.split(), stamp(begin)
    source = Source("bitfinex" if name == "early" else name)

    def candles(coin):
        """Downloaded once, then read from the folder."""
        path = keep / f"{name}-{coin}.csv"
        if not path.exists():
            rows = source.candles(coin, stamp(first), stamp(last))
            text = "".join(",".join([str(x.time), *(f"{v:f}" for v in (*x[1:], value))]) + "\n" for x, value in rows)
            path.write_text(text)
            print(f"{name} {coin}: {len(rows)} candles", file=sys.stderr, flush=True)
        rows = (line.split(",") for line in path.read_text().split())
        return [(Candle(int(r[0]), *map(Decimal, r[1:5])), Decimal(r[5])) for r in rows]

    with ThreadPoolExecutor(4) as pool:
        both = dict(zip(coins, pool.map(candles, coins)))
    book = {c: [candle for candle, _ in both[c]] for c in coins}
    traded = {(c, candle.time): value for c in coins for candle, value in both[c]}
    digest = hashlib.sha256()
    for c in coins:
        digest.update("".join(f"{c},{x.time},{x.open:f},{x.high:f},{x.low:f},{x.close:f}\n" for x in book[c]).encode())
    return name, book, traded, digest.hexdigest(), begin, quote


def report(name, book, traded, digest, begin, quote, mine):
    coins, split = list(book), stamp(SPLIT)
    times = sorted({x.time for rows in book.values() for x in rows})

    def curve(trades):
        """audit.curve, for lists in which coins can pause or stop."""
        change = dict.fromkeys(times, Decimal(0))
        for t in trades:
            before = t.bought
            for k in range(t.entered, t.left + 1):
                mark = t.sold if k == t.left else book[t.coin][k].close
                change[book[t.coin][k].time] += t.size * (mark - before)
                before = mark
            change[book[t.coin][t.entered].time] -= t.fees / 2
            change[book[t.coin][t.left].time] -= t.fees / 2
        total, out = CAPITAL, []
        for at in times:
            total += change[at]
            out.append((at, total))
        return out

    def run(only=coins, **rules):
        return [t for c in only for t in replay(c, book[c], **rules) if book[c][t.entered].time > begin]

    def line(label, trades, first=begin, last=None):
        row(label, measure(curve(trades), between(book, trades, first, last), first, last))

    found = "same as mine" if digest == SHA256[name] else f"DIFFERENT from mine, {digest}"
    print(f"\n{name}: {', '.join(coins)} against {quote}. {len(times)} candles, checksum {found}")
    print("| | Profit | Sharpe | Deepest fall | Trades | Won | Mean trade |\n|---|---:|---:|---:|---:|---:|---:|")
    trades = run()
    line("The same rules", trades)
    if name != "early":
        line("To 2024", trades, begin, split)
        line("From 2025", trades, split)
    for year in range(2020, 2027) if name != "early" else ():
        line(str(year), trades, max(begin, stamp(f"{year}-01-01")), stamp(f"{year + 1}-01-01"))
    gain = {c: sum(t.profit for t in trades if t.coin == c) for c in coins}
    best = max(gain, key=gain.get)
    line("Fees and slippage tripled", run(maker=Decimal("0.003"), taker=Decimal("0.0045")))
    if name == "coinbase":
        line("Coinbase's fees for a small account (0.40% and 0.60%)", run(maker=Decimal("0.004"), taker=Decimal("0.0065")))
    line("Sold one candle later", run(late=1))
    line("Bids set from a candle that is four hours old", run(age=1))
    line("Filled only if the price goes 0.5% below the bid", run(through="0.005"))
    line(f"Without {best}, the best coin", run([c for c in coins if c != best]))
    line("Control: the same candles, bought at their close", run(at_close=True))
    for distance in ("2.4", "2.7", "3.3", "3.6"):
        line(f"Distance {distance} ATR", run(distance=distance))
    for length in (90, 144, 216, 360):
        line(f"ATR over {length} candles", run(length=length))
    small = [t for t in trades if t.size * t.bought <= traded[t.coin, book[t.coin][t.entered].time] / 100]
    line("Only trades of at most 1% of the value traded in that candle", small)
    if name != "early":
        line("Only the coins that are not in the entry", [t for t in trades if t.coin not in [*MINE, "BAB"]])
        days = {day(at) for _, at in mine}
        alias = lambda t: ("BCH" if t.coin == "BAB" else t.coin, book[t.coin][t.entered].time)
        rest = [t for t in trades if alias(t) not in mine]
        line("Only trades the entry did not make in the same coin and candle", rest)
        line("The same, from 2025", rest, split)
        line("Only days on which the entry bought nothing", [t for t in trades if day(alias(t)[1]) not in days])
    change, before = {}, CAPITAL
    for at, value in curve(trades):
        change[day(at)] = change.get(day(at), 0) + float(value - before) / 100
        before = value
    ranked = sorted(change, key=change.get)
    print("\nWorst days: " + ", ".join(f"{d} {change[d]:+.1f}%" for d in ranked[:3])
          + f". Without the ten best days: {sum(change[d] for d in ranked[:-10]):+.1f}%. {sum(g > 0 for g in gain.values())} of "
          f"{len(coins)} coins made money. Longest time from a purchase candle's close to the sale: "
          f"{max((book[t.coin][t.left].time - book[t.coin][t.entered].time) / 3_600_000 for t in trades):.0f} hours")  # fmt: skip


def main():
    cli = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    cli.add_argument("venue", nargs="*", default=list(VENUES), help=", ".join(VENUES))
    cli.add_argument("--data", type=Path, default=Path("artifacts/panic-bids"))
    args = cli.parse_args()
    if unknown := set(args.venue) - set(VENUES):
        sys.exit(f"Unknown: {', '.join(unknown)}")
    binance = {c: load(args.data, c) for c in MINE}
    mine = {(c, binance[c][t.entered].time) for c in MINE for t in replay(c, binance[c])}  # the entry's own purchases
    audit.COINS.clear()  # from here on no rounding to Binance's ticks
    keep = args.data / "venues"
    keep.mkdir(parents=True, exist_ok=True)
    lanes = [[v for v in args.venue if v in ("bitfinex", "early")], *([v] for v in args.venue if v in ("coinbase", "okx"))]
    with ThreadPoolExecutor(3) as pool:
        for lane in pool.map(lambda names: [venue(n, keep) for n in names], lanes):
            for result in lane:
                report(*result, mine)


if __name__ == "__main__":
    main()
