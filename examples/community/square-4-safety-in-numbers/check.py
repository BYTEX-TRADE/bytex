#!/usr/bin/env python3
"""Checks this entry without any Engine code. Standard library only.

  python check.py <data-directory> <result.json>

1. Works out every shared dip from the CSV files and checks that the Engine's buy orders match them: time, coin and price.
2. Checks each fill against its candle, the order size limits, and adds up the profit from the fills.
3. Splits the trades by year and by episode, and shows what the same dips did when a coin fell alone.
"""
import bisect
import collections
import csv
import datetime
import json
import pathlib
import statistics
import sys

QUARTER, DAY = 900_000, 86_400_000
DIP, MIN_OTHERS, SELL_AT, LEAVE_AT, MAX_DAYS, FEE = 0.005, 2, 0.999, 0.97, 30, 0.001


def read(path):
    with open(path, newline="") as f:
        return {int(r["timestamp"]): tuple(float(r[k]) for k in ("open", "high", "low", "close", "volume")) for r in csv.DictReader(f)}


def day(t):
    return datetime.datetime.fromtimestamp(t / 1000, datetime.timezone.utc).strftime("%Y-%m-%d %H:%M")


def coin_of(row):
    return row["marketKey"].rsplit("/", 1)[1].removesuffix("USDT")


def kinds(candles):
    """{(time, coin): "shared" or "alone"} for every candle that closes at least DIP below 1."""
    at = collections.defaultdict(dict)
    for coin, rows in candles.items():
        for t, row in rows.items():
            at[t][coin] = row[3]
    found = {}
    for t, closes in at.items():
        for coin, close in closes.items():
            others = [c for k, c in closes.items() if k != coin]
            if close <= 1 - DIP and len(others) >= MIN_OTHERS:
                found[t, coin] = "shared" if statistics.median(others) <= 1 - DIP / 2 else "alone"
    return found


def blocked(candles, kind, result):
    """{coin: [(from, until)]}: when a coin may not be bought, because it fell alone or was sold before it had recovered."""
    spans = {}
    sold = collections.defaultdict(set)
    for o in result["orders"]:
        if o["type"] == "market":
            sold[coin_of(o)].add(o["createdTime"] // 1_000_000 // QUARTER * QUARTER)
    for coin, rows in candles.items():
        spans[coin], start = [], None
        for t in sorted(rows):
            close, alone = rows[t][3], rows[t][3] <= LEAVE_AT and kind.get((t, coin)) == "alone"
            if t in sold[coin] and alone:  # it was held, so this is for good
                spans[coin].append((start or t, float("inf")))
                start = None
                break
            if start is not None and close >= SELL_AT:
                spans[coin].append((start, t - 1))
                start = None
            if start is None and (alone or t in sold[coin]):
                start = t
        if start is not None:
            spans[coin].append((start, float("inf")))
    return spans


def within(spans, t):
    """Is t in one of the spans? They are sorted and do not overlap."""
    i = bisect.bisect_right(spans, (t, float("inf"))) - 1
    return i >= 0 and spans[i][0] <= t <= spans[i][1]


def check_orders(candles, kind, result):
    out = blocked(candles, kind, result)
    day_volume = {coin: volumes(rows) for coin, rows in candles.items()}
    fills = collections.defaultdict(list)
    for f in result["fills"]:
        fills[f["clientOrderId"]].append(f)
    buys = [o for o in result["orders"] if o["side"] == "buy"]
    busy = collections.defaultdict(list)  # when each coin had a position or a waiting buy order
    for p in result["positions"]:
        busy[coin_of(p)].append((p["tsOpened"] // 1_000_000, p.get("tsClosed", result["backtestEnd"]) // 1_000_000))
    problems = []
    for o in buys:
        coin, t = coin_of(o), o["createdTime"] // 1_000_000 // QUARTER * QUARTER
        busy[coin].append((o["createdTime"] // 1_000_000, o["tsLast"] // 1_000_000))
        if kind.get((t, coin)) != "shared" or abs(candles[coin][t][3] - float(o["price"])) > 1e-9:
            problems.append(f"buy without a shared dip: {day(t)} {coin}")
        if within(out[coin], t):
            problems.append(f"buy before it had recovered: {day(t)} {coin}")
        traded = day_volume[coin][t]
        if float(o["quantity"]) * float(o["price"]) > 0.01 * traded + 1e-6:
            problems.append(f"buy above 1% of the day's volume: {day(t)} {coin}")
    ordered = {(o["createdTime"] // 1_000_000 // QUARTER * QUARTER, coin_of(o)) for o in buys}
    thin, gone, other, jumped = 0, 0, [], 0
    for (t, coin), k in kind.items():
        if k == "shared" and (t, coin) not in ordered:
            if within(out[coin], t):
                gone += 1
            elif 0.01 * day_volume[coin][t] < 11:
                thin += 1
            elif any(a <= t + 6_000 and t <= b for a, b in busy[coin]):
                continue
            else:
                other.append(f"{day(t)} {coin}")
    for rows in fills.values():
        for f in rows:
            coin, now, price = coin_of(f), f["eventTime"] // 1_000_000, float(f["lastPx"])
            t = now if now % QUARTER == 0 else now // QUARTER * QUARTER
            _, high, low, _, _ = candles[coin][t]
            if price < low - 1e-9 if f["side"] == "buy" else price > high + 1e-9:
                problems.append(f"fill better than its candle: {day(now)} {coin} {price}")
            jumped += price > high + 1e-9 or price < low - 1e-9
    print(f"buy orders {len(buys)}, all on a shared dip at the closing price" if not problems else "\n".join(problems[:20]))
    print(f"fills {sum(map(len, fills.values()))}, none better than its candle; {jumped} worse, because the market jumped past a resting order")
    print(f"candles in a shared dip that were not bought: {thin} the coin hardly traded, {gone} it had not recovered yet, {len(other)} unexplained {other[:6]}")
    problems += [f"dip not bought: {o}" for o in other]
    return problems


def volumes(rows):
    """{time: what the coin traded in the 24 hours before, in USDT}"""
    total, first, times, found = 0.0, 0, sorted(rows), {}
    for t in times:
        total += rows[t][3] * rows[t][4]
        while times[first] <= t - DAY:
            total -= rows[times[first]][3] * rows[times[first]][4]
            first += 1
        found[t] = total
    return found


def profits(result):
    """Profit of each position from its fills alone, fees included."""
    trades, open_now = [], {}
    for f in sorted(result["fills"], key=lambda f: f["eventTime"]):
        coin, size, price = coin_of(f), float(f["lastQty"]), float(f["lastPx"])
        trade = open_now.setdefault(coin, {"coin": coin, "start": f["eventTime"] // 1_000_000, "size": 0.0, "cost": 0.0, "back": 0.0})
        if f["side"] == "buy":
            trade["size"] += size
            trade["cost"] += size * price * (1 + FEE)
        else:
            trade["size"] -= size
            trade["back"] += size * price * (1 - FEE)
        trade["end"] = f["eventTime"] // 1_000_000
        if trade["size"] < 0.5:
            trades.append(open_now.pop(coin))
    return trades, list(open_now.values())


def report(trades, still_open, result):
    earned = sum(t["back"] - t["cost"] for t in trades)
    print(f"\nclosed trades {len(trades)}, profit from the fills {earned:.2f} USDT; still open: {[(t['coin'], t['size']) for t in still_open]}")
    engine = next(c for c in result["currencies"] if c["currency"] == "USDT")
    left = sum(t["back"] - t["cost"] + t["size"] * SELL_AT for t in still_open)
    print(f"Engine balance {engine['endingBalance']:.2f}, from the fills {10_000 + earned + left - sum(t['size'] * SELL_AT for t in still_open):.2f} USDT")
    print("\nyear  trades  profit  worst trade")
    years = collections.defaultdict(list)
    for t in trades:
        years[day(t["start"])[:4]].append(t["back"] - t["cost"])
    for year, rows in sorted(years.items()):
        print(f"{year}  {len(rows):6d}  {sum(rows):6.1f}  {min(rows):6.2f}")
    episodes = []
    for t in sorted(trades, key=lambda t: t["start"]):
        if episodes and t["start"] <= episodes[-1][1]:
            episodes[-1][1] = max(episodes[-1][1], t["end"])
            episodes[-1][2] += t["back"] - t["cost"]
        else:
            episodes.append([t["start"], t["end"], t["back"] - t["cost"]])
    held = sum(b - a for a, b, _ in episodes) / DAY
    print(f"separate episodes {len(episodes)}, days with a position {held:.0f}")
    print("best episodes:", ", ".join(f"{day(a)[:10]} {p:+.0f}" for a, _, p in sorted(episodes, key=lambda e: -e[2])[:5]))


def after(candles, kind):
    """Follows the first candle of every dip, before fees: did the coin close at SELL_AT within MAX_DAYS, and how low did it close?"""
    print("\nfirst candle of each dip  dips  back within 30 days  lowest close on the way")
    for wanted in ("shared", "alone"):
        for start, end in (("2018", "2023"), ("2023", "2027")):
            back, lows, count = 0, [], 0
            for coin, rows in candles.items():
                times = sorted(rows)
                free = 0
                for t in sorted(t for t, c in kind if c == coin and kind[t, c] == wanted and start <= day(t) < end):
                    if t < free:
                        continue
                    count += 1
                    low = rows[t][3]
                    free = t + MAX_DAYS * DAY
                    for s in times[bisect.bisect_right(times, t):]:
                        if s > t + MAX_DAYS * DAY:
                            break
                        low = min(low, rows[s][3])
                        if rows[s][3] >= SELL_AT:
                            back += 1
                            free = s
                            break
                    lows.append((low, coin, day(t)[:10]))
            worst = min(lows, default=(1, "-", "-"))
            print(f"{wanted:7} {start} to {int(end) - 1}      {count:5d}  {back:19d}  {worst[0]:.4f} ({worst[1]}, {worst[2]})")


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    data = pathlib.Path(sys.argv[1])
    candles = {path.stem: read(path) for path in sorted(data.glob("*.csv"))}
    result = json.loads(pathlib.Path(sys.argv[2]).read_text(encoding="utf-8-sig"))
    kind = kinds(candles)
    problems = check_orders(candles, kind, result)
    report(*profits(result), result)
    after(candles, kind)
    if problems:
        sys.exit(f"\n{len(problems)} problems")


if __name__ == "__main__":
    main()
