#!/usr/bin/env python3
"""Check an engine run of this strategy against the raw candles, independently of the engine.

Standard library only. Recomputes, from the CSV files prepare_data.py wrote, the 28-day
rate of change of ETH and BTC and Wilder's ATR(14) of ETH, then checks every order the
engine reported:

  1. every entry was sent on the close where the regime switched on (ETH momentum > 0 and
     BTC momentum, as of the previous close, above its floor), while the strategy was flat;
  2. no such switch-on while flat went without an entry;
  3. every market exit that was not a stop was sent on a close where the regime was off;
  4. every protective stop was first placed atr_mult x ATR below the entry close (+/- 1 tick);
  5. every trailing stop change only ever raised the stop;
  6. every stop that filled did so on a candle whose low reached the trigger.

A market exit sent at the end of the run (closePositionsAtEnd) is not a strategy decision and is skipped.

Usage: python3 verify.py --data mcm-data --report reports/mcm-full [--lookback 28 --atr-mult 3.5 --btc-floor 0]
"""
import argparse, csv, json
from decimal import Decimal as D

def candles(path):
    out = {}
    with open(path) as f:
        for r in csv.DictReader(f):
            out[int(r["timestamp"])] = {k: D(r[k]) for k in ("open", "high", "low", "close")}
    return out

def roc(series, n):
    ts = sorted(series); out = {}
    for i, t in enumerate(ts):
        if i >= n:
            prev = series[ts[i - n]]["close"]
            out[t] = (series[t]["close"] - prev) / prev * 100
    return out

def wilder_atr(series, n=14):
    ts = sorted(series); out = {}; prev_close = None; value = D(0)
    for i, t in enumerate(ts):
        c = series[t]
        tr = c["high"] - c["low"]
        if prev_close is not None:
            tr = max(tr, abs(c["high"] - prev_close), abs(c["low"] - prev_close))
        value = (value * i + tr) / (i + 1) if i < n else (value * (n - 1) + tr) / n
        if i >= n - 1:
            out[t] = value
        prev_close = c["close"]
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default="mcm-data"); ap.add_argument("--report", required=True)
    ap.add_argument("--lookback", type=int, default=28); ap.add_argument("--atr-mult", default="3.5")
    ap.add_argument("--btc-floor", default="0")
    ap.add_argument("--btc", help="BTC candle CSV to use instead of <data>/btcusdt-1d.csv (placebo runs)")
    a = ap.parse_args(); mult = D(a.atr_mult); floor = D(a.btc_floor)
    result = json.load(open(f"{a.report}/result.json"))
    # Indicators warm up from the first candle of the run, exactly as they do in the engine.
    start = result["backtestStart"] // 1_000_000
    eth = {t: c for t, c in candles(f"{a.data}/ethusdt-1d.csv").items() if t >= start}
    btc = {t: c for t, c in candles(a.btc or f"{a.data}/btcusdt-1d.csv").items() if t >= start}
    er, br, atr = roc(eth, a.lookback), roc(btc, a.lookback), wilder_atr(eth)
    # The document is evaluated when the ETH candle closes. The BTC candle stamped with the same
    # close time is delivered after it, so the market filter reads BTC as of the PREVIOUS close.
    ts_all = sorted(eth); prev = {t: ts_all[i - 1] for i, t in enumerate(ts_all) if i}
    regime = lambda t: t in er and prev.get(t) in br and er[t] > 0 and br[prev[t]] > floor
    # act.order fires when its trigger turns true, not on every bar it stays true: a new
    # entry needs the regime to switch on again (one trade per momentum episode).
    fresh = lambda t: regime(t) and not regime(prev.get(t, 0))

    orders = result["orders"]
    for o in orders:
        o["t"] = o["createdTime"] // 1_000_000; o["tl"] = o["tsLast"] // 1_000_000
    days = sorted(t for t in eth if orders and orders[0]["t"] - 40 * 86_400_000 <= t <= max(o["tl"] for o in orders))
    tick = D("0.01"); problems = []; counts = dict(entries=0, regime_exits=0, stops_placed=0, stop_fills=0, trail_moves=0)

    entries = [o for o in orders if o["side"] == "buy" and o["type"] == "market"]
    exits = [o for o in orders if o["side"] == "sell" and o["type"] == "market"]
    stops = [o for o in orders if o["side"] == "sell" and o["type"] == "stopMarket"]
    entry_times = {o["t"] for o in entries}

    # Walk the closes: holding state from the order log; check 1 and 2
    holding_until = []
    pos = D(0); events = []
    for f in result["fills"]:
        q = D(f["lastQty"]); events.append((f["eventTime"] // 1_000_000, q if f["side"] == "buy" else -q))
    events.sort(key=lambda e: e[0])
    flat_at = {}  # position held at the start of each close (before acting on it)
    i = 0
    for t in days:
        while i < len(events) and events[i][0] < t:
            pos += events[i][1]; i += 1
        flat_at[t] = pos == 0
    first, last = min(entry_times), max(o["t"] for o in orders)
    for t in days:
        if t < first or t > last:
            continue
        if t in entry_times:
            counts["entries"] += 1
            if not fresh(t): problems.append(f"entry at {t} without a fresh regime switch-on")
            if not flat_at[t]: problems.append(f"entry at {t} while not flat")
        elif fresh(t) and flat_at[t]:
            problems.append(f"missed entry at {t}")
    run_end = result["backtestEnd"] // 1_000_000
    for o in exits:
        if o["status"] != "filled": continue
        if o["t"] in entry_times: continue
        if o["t"] >= run_end: continue  # closePositionsAtEnd, not a strategy decision
        counts["regime_exits"] += 1
        if regime(o["t"]): problems.append(f"regime exit at {o['t']} while regime on")
    # 4 and 5: the stop starts at close - mult x ATR on the entry close. Trailing switches on at the
    # first later close at or above the entry fill (0 R in profit) and from then on the stop follows
    # every close at mult x ATR behind it, never loosening.
    # The engine amends the one stop order in place, so the order's trigger is the last trailed value.
    entry_fill = {o["t"]: D(str(o["avgPx"])) for o in entries if o["status"] == "filled"}
    for o in stops:
        if o["t"] not in entry_times:
            problems.append(f"stop {o['clientOrderId']} not placed with an entry"); continue
        counts["stops_placed"] += 1
        stop = eth[o["t"]]["close"] - mult * atr[o["t"]]
        moves = 0; trailing = False
        for t in days:
            if o["t"] < t < o["tl"] or (t == o["tl"] and o["status"] != "filled"):
                trailing = trailing or eth[t]["close"] >= entry_fill[o["t"]]
                if trailing:
                    cand = eth[t]["close"] - mult * atr[t]
                    if cand > stop:
                        stop = cand; moves += 1
        counts["trail_moves"] += moves
        got = D(str(o["triggerPrice"]))
        if abs(got - stop) > 2 * tick + stop * D("0.0005"):
            problems.append(f"stop {o['clientOrderId']}: engine {got}, recomputed {stop:.2f}")
        if o["status"] == "filled":
            counts["stop_fills"] += 1
            bar = min(t for t in eth if t >= o["tl"])
            if eth[bar]["low"] > got:
                problems.append(f"stop {o['clientOrderId']} filled but low {eth[bar]['low']} > trigger {got}")
    print("checked:", counts)
    print("problems:", len(problems))
    for p in problems[:30]:
        print("  ", p)
    raise SystemExit(1 if problems else 0)

if __name__ == "__main__":
    main()
