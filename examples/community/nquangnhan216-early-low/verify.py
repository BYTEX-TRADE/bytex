"""Work the trades out again from the CSV alone and compare them with the engine's result.json.

    python verify.py btcusdt-1h.csv reports/early-low-btcusdt/result.json

Python 3.9+, standard library only. Nothing here is shared with the strategy: weeks are cut with calendar dates, prices
and sizes are decimals, and the fill prices are the ones docs/concepts/backtesting.md describes for candle data.
"""
import csv
import json
import sys
from collections import defaultdict
from datetime import datetime, timedelta, timezone
from decimal import ROUND_DOWN, ROUND_HALF_EVEN, Decimal as D

TICK, FEE, RISK, CAP = D("0.01"), D("0.001"), D("0.01"), D("0.98")


def halfway(close, extreme):
    return ((close + extreme) / 2).quantize(TICK, ROUND_HALF_EVEN)


def read_weeks(path):
    weeks = defaultdict(dict)
    for row in csv.DictReader(open(path, encoding="ascii")):
        closed = datetime.fromtimestamp(int(row["timestamp"]) // 1000, timezone.utc)
        opened = closed - timedelta(hours=1)
        monday = opened.date() - timedelta(days=opened.weekday())
        bar = {k: D(row[k]) for k in ("open", "high", "low", "close")}
        weeks[monday][int((opened - datetime(*monday.timetuple()[:3], tzinfo=timezone.utc)).total_seconds()) // 3600] = (closed, bar)
    return weeks


def expected_trades(weeks, step, cash):
    trades = []
    for monday in sorted(weeks):
        bars = weeks[monday]
        if 0 not in bars or 71 not in bars:
            continue
        seen = [bars[h][1] for h in sorted(bars) if h <= 71]
        low, high = min(b["low"] for b in seen), max(b["high"] for b in seen)
        monday_low = min(bars[h][1]["low"] for h in bars if h < 24)
        at, bar = bars[71]
        close = bar["close"]
        if monday_low != low or close <= (high + low) / 2:
            continue
        size = min(cash * RISK / (close - low), cash * CAP / close).quantize(step, ROUND_DOWN)
        entry = halfway(close, bar["high"])
        for h in sorted(h for h in bars if h > 71):
            left, b = bars[h]
            if b["low"] <= low:
                reason, exit_price = "stop", min(low, b["open"])
                break
        else:
            reason, exit_price = "week", halfway(b["close"], b["low"])
        exit_seen = exit_price if reason == "stop" else b["close"]
        fees = [(size * p * FEE).quantize(D("1e-8"), ROUND_HALF_EVEN) for p in (entry, exit_price)]
        pnl = size * (exit_price - entry) - sum(fees)
        cash += pnl
        trades.append((at, entry, size, left, exit_price, reason, pnl, sum(fees), close, exit_seen))
    return trades, cash


def costs(trades):
    """Average per trade in basis points of the decision close: what the price did, and what was paid to be there."""
    n = len(trades)
    move = sum((t[9] - t[8]) / t[8] for t in trades) / n
    fills = -sum(((t[1] - t[8]) + (t[9] - t[4])) / t[8] for t in trades) / n
    fees = -sum(FEE * (t[1] + t[4]) / t[8] for t in trades) / n
    print("\nper trade, basis points")
    for name, value in (("price move", move), ("candle fills", fills), ("fees", fees), ("net", move + fills + fees)):
        print(f"{name:12} {value * 10000:8.1f}")


def premise(weeks):
    """Is Monday's low the week's low more often in weeks that rise, and does knowing it on Thursday help?"""
    whole = [w for w in weeks.values() if all(h in w for h in (0, 71, 167))]
    up, down, signal, rest = [], [], [], []
    for w in whole:
        lows = {h: w[h][1]["low"] for h in w}
        monday = min(v for h, v in lows.items() if h < 24)
        rose = w[167][1]["close"] > w[0][1]["open"]
        (up if rose else down).append(monday == min(lows.values()))
        so_far = [w[h][1] for h in w if h <= 71]
        low, high, close = min(b["low"] for b in so_far), max(b["high"] for b in so_far), w[71][1]["close"]
        picked = monday == low and close > (high + low) / 2
        (signal if picked else rest).append(w[167][1]["close"] > close)
    share = lambda x: f"{sum(x)} of {len(x)} ({100 * sum(x) / len(x):.0f}%)"
    print("\nweek's low set on Monday")
    print("  weeks that rose:", share(up))
    print("  weeks that fell:", share(down))
    print("price higher at the end of Sunday than at the decision")
    print("  weeks the rule picks:", share(signal))
    print("  weeks it skips:      ", share(rest))


def main():
    path, result_path = sys.argv[1:3]
    result = json.load(open(result_path, encoding="utf-8"), parse_float=D, parse_int=D)
    step = D("0.0001") if "ETH" in result["positions"][0]["marketKey"] else D("0.00001")
    account = next(c for c in result["currencies"] if c["currency"] == "USDT")
    weeks = read_weeks(path)
    trades, cash = expected_trades(weeks, step, D(account["startingBalance"]))

    time = lambda ns: datetime.fromtimestamp(int(ns) // 10**9, timezone.utc)
    engine = [(time(p["tsOpened"]), D(p["avgPxOpen"]), D(p["peakQuantity"]), time(p["tsClosed"]), D(p["avgPxClose"])) for p in result["positions"]]
    wrong = [(e, t[:5]) for e, t in zip(engine, trades) if e != t[:5]]
    for e, t in wrong[:5]:
        print("engine  ", *e, "\nexpected", *t)
    print(f"trades: engine {len(engine)}, recomputed {len(trades)}, different {len(wrong)}")
    print(f"ending balance: engine {account['endingBalance']}, recomputed {cash}")

    print("\nyear  trades  stopped  P&L USDT  of which fees")
    for year in sorted({t[3].year for t in trades}):
        of_year = [t for t in trades if t[3].year == year]
        print(f"{year}  {len(of_year):6}  {sum(t[5] == 'stop' for t in of_year):7}  {sum(t[6] for t in of_year):8.2f}  {sum(t[7] for t in of_year):.2f}")
    costs(trades)
    premise(weeks)
    if wrong or len(engine) != len(trades) or cash != D(account["endingBalance"]):
        raise SystemExit("MISMATCH")
    print("\nOK")


main()
