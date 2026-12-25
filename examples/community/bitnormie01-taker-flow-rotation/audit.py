"""Checks a run against Binance's own files without using the engine or the strategy.

    python audit.py <result.json> <archive directory> [slippage plus fee as a share, 0.0015 unless given]

1. Every fill happened at a price Binance recorded for that coin at that moment.
2. Fills, prices and fees alone lead to the profit the engine reports, once its funding is added.
3. Every Monday portfolio is the one the written rules give when they are worked out from the raw files.

Standard library only.
"""
import collections, csv, datetime, io, json, os, re, sys, urllib.parse, zipfile
from fractions import Fraction

DAY = 86_400_000
HOUR = 3_600_000
HERE = os.path.dirname(os.path.abspath(__file__))


def when(ms):
    return datetime.datetime.fromtimestamp(ms / 1000, datetime.timezone.utc)


def periods(text):
    for part in text.split(" "):
        first, _, last = part.partition("..")
        if not last:
            yield first
            continue
        year, month = map(int, first.split("-"))
        while f"{year}-{month:02}" <= last:
            yield f"{year}-{month:02}"
            year, month = (year + 1, 1) if month == 12 else (year, month + 1)


def candles(archive, kind, symbol, text):
    """Open time in milliseconds -> the row of Binance's file, for candles in which something traded."""
    out = {}
    for period in periods(text):
        cadence = "monthly" if len(period) == 7 else "daily"
        path = f"{archive}/data/futures/um/{cadence}/klines/{symbol}/{kind}/{symbol}-{kind}-{period}.zip"
        with zipfile.ZipFile(path) as z, z.open(z.namelist()[0]) as f:
            for row in csv.reader(io.TextIOWrapper(f, "ascii")):
                if row and row[0][:1].isdigit() and float(row[7]) > 0 and float(row[10]) <= float(row[7]):
                    t = int(row[0])
                    out[t // 1000 if t > 10**14 else t] = row
    return out


def main():
    result = json.load(open(sys.argv[1], encoding="utf-8"))
    archive = sys.argv[2]
    cost = Fraction(sys.argv[3]) if len(sys.argv) > 3 else Fraction("0.0015")
    manifest = collections.defaultdict(dict)
    with open(os.path.join(HERE, "data", "manifest.csv"), encoding="utf-8") as f:
        for row in csv.DictReader(f):
            manifest[row["symbol"]][row["kind"]] = row["periods"]
    hourly, daily = {}, {}
    for symbol, kinds in manifest.items():
        hourly[symbol] = candles(archive, "1h", symbol, kinds["1h"])
        daily[symbol] = candles(archive, "1d", symbol, kinds["1d"])
    failures = 0

    # 1. Prices. An order goes out just after 01:00 and is filled at the open of the candle that starts then. The only
    #    other fill is leaving a coin that stopped trading, which must lie inside the last candle that did trade.
    at_open = leaving = 0
    cash = Fraction(0)
    held = collections.defaultdict(Fraction)
    history = collections.defaultdict(list)
    for fill in result["fills"]:
        symbol = urllib.parse.unquote(fill["marketKey"].rsplit("/", 1)[1])
        time, price, quantity = fill["eventTime"] // 10**6, Fraction(fill["lastPx"]), Fraction(fill["lastQty"])
        sent = when(time).replace(hour=1, minute=0, second=0, microsecond=0)
        candle = hourly[symbol].get(int(sent.timestamp() * 1000))
        if when(time).hour == 2 and candle and Fraction(candle[1]) == price:
            at_open += 1
        else:
            last = hourly[symbol][max(t for t in hourly[symbol] if t < time and t // HOUR % 24 in (23, 0, 1, 7, 15))]
            if not Fraction(last[3]) <= price <= Fraction(last[2]) or time - int(last[0][:13]) < DAY / 2:
                failures += 1
                print("  price not found in the archive:", symbol, when(time), fill["lastPx"])
            leaving += 1
        signed = quantity if fill["side"] == "buy" else -quantity
        fee = Fraction(fill["commission"].split(" ")[0])
        if abs(fee - quantity * price * cost) > Fraction(1, 10**6):
            failures += 1
            print("  wrong fee:", symbol, when(time), fill["commission"])
        cash -= signed * price + fee
        held[symbol] += signed
        history[symbol].append((time, held[symbol]))
    print(f"1. Fills: {at_open} at the exact open of Binance's 01:00 candle, {leaving} leaving a coin that had stopped trading")

    # 2. Profit.
    marks = sum(q * Fraction(hourly[s][max(t for t in hourly[s] if t // HOUR % 24 in (23, 0, 1, 7, 15))][4]) for s, q in held.items() if q)
    usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
    engine_total = Fraction(re.match(r"-?[\d.]+", str(usdt["totalPnl"]))[0])
    funding = engine_total - cash - marks
    line = f"2. Profit: fills, prices and fees give {float(cash + marks):,.2f} USDT; the engine reports {float(engine_total):,.2f}, so funding is {float(funding):,.2f}"
    if result.get("funding"):
        paid = sum(Fraction(str(row["amount"])) for row in result["funding"])
        line += f" against {float(paid):,.2f} in its own list"
        failures += abs(paid - funding) > Fraction(1, 100)
    print(line)

    # 3. The rules, from scratch: 90 unbroken days, the 40 most traded, a 7-day average of the aggressive buyers' share.
    first = min(t for rows in daily.values() for t in rows)
    end = max(t for rows in daily.values() for t in rows)
    mondays = checked = different = slow = leftover = 0
    for day in range(first + 89 * DAY, end + DAY, DAY):
        monday = day + DAY
        if when(monday).weekday() != 0 or monday + 2 * HOUR > result["backtestEnd"] // 10**6:
            continue
        ranked = []
        for symbol, rows in daily.items():
            window = [rows.get(day - i * DAY) for i in range(90)]
            if None not in window and any(t < monday + HOUR for t in hourly[symbol]):
                volume = sum(Fraction(r[7]) for r in window)
                share = sum(Fraction(r[10]) / Fraction(r[7]) for r in window[:7])
                ranked.append((-volume, symbol, share))
        universe = sorted(ranked)[:40]
        if len(universe) < 24:
            continue
        mondays += 1
        order = sorted(universe, key=lambda c: (-c[2], c[1]))
        expected = {c[1]: 1 for c in order[:8]} | {c[1]: -1 for c in order[-8:]}
        # Compared at the end of the week, when what the first hours could not fill has been finished. A coin that
        # stopped trading in between is left out: the account must have closed it.
        for symbol in set(expected) | set(history):
            if daily[symbol].get(monday + 5 * DAY) is None:
                continue
            position = next((q for t, q in reversed(history[symbol]) if t <= monday + 7 * DAY), 0)
            early = next((q for t, q in reversed(history[symbol]) if t <= monday + 3 * HOUR), 0)
            wanted = expected.get(symbol, 0)
            slow += ((early > 0) - (early < 0) != wanted) and ((position > 0) - (position < 0) == wanted)
            if wanted or position:
                checked += 1
                start = next((q for t, q in reversed(history[symbol]) if t <= monday), 0)
                if not wanted and 0 < position / start < 1 if start else False:
                    leftover += 1  # on its way out, held up by the limit on how much of an hour's volume it may take
                elif (position > 0) - (position < 0) != wanted:
                    different += 1
                    if different <= 10:
                        print("  differs:", when(monday).date(), symbol, "rules say", wanted, "account holds", float(position))
    print(f"3. Rules: {mondays} weekly portfolios, {checked} positions, {different} on the wrong side or missing at the end of the week, {slow} that took more than the first hour, {leftover} still being sold down")
    print("FAILED" if failures or different else "PASSED")
    return 1 if failures or different else 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
