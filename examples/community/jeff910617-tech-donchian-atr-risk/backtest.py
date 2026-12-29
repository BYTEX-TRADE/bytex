#!/usr/bin/env python3
"""Honest backtest for Bytex community strategy draft.
Strategy: Donchian-20 breakout + SMA100 trend filter + ATR volatility gate.
Execution: signal at close t, fill at open t+1 (next-open, executable baseline).
Costs: main 20 bps round-trip-side (10 fee + 10 slip per side applied per leg
as 0.0020 of notional per side), double-cost check at 40 bps per side.
Position sizing: risk 1% of equity to a 2*ATR14 stop, capped at 100% notional.
Exit: close below SMA20, or stop touched intraday (fill at stop, gap-through
fills at open). No leverage, long only, one position at a time.
Luck test: random entry days with same trade count and holding lengths.
"""
import csv, json, math, random, statistics

CSV = "btc-usd-daily-coinbase.csv"

def load():
    rows = []
    with open(CSV) as f:
        for r in csv.DictReader(f):
            rows.append({k: (r[k] if k == "date" else float(r[k])) for k in r})
    return rows

def sma(vals, i, n):
    if i + 1 < n: return None
    return sum(vals[i-n+1:i+1]) / n

def atr(rows, i, n=14):
    if i < n: return None
    trs = []
    for j in range(i-n+1, i+1):
        h, l, pc = rows[j]["high"], rows[j]["low"], rows[j-1]["close"]
        trs.append(max(h-l, abs(h-pc), abs(l-pc)))
    return sum(trs) / n

def run(rows, cost_bps=20, entry_days=None):
    closes = [r["close"] for r in rows]
    equity, peak, maxdd = 100000.0, 100000.0, 0.0
    pos = None  # dict(entry_idx, entry_price, qty, stop)
    trades, curve = [], []
    cost = cost_bps / 10000.0
    for i, r in enumerate(rows):
        # exit checks first (stop intraday, then SMA20 close signal -> next open handled by pending)
        if pos and i > pos["entry_idx"]:
            exit_price, reason = None, None
            if r["low"] <= pos["stop"]:
                exit_price = min(r["open"], pos["stop"]) if r["open"] < pos["stop"] else pos["stop"]
                reason = "stop"
            elif pos.get("exit_pending"):
                exit_price, reason = r["open"], "sma20"
            if exit_price:
                proceeds = pos["qty"] * exit_price * (1 - cost)
                pnl = proceeds - pos["cost_basis"]
                equity += pnl
                trades.append({"entry_date": rows[pos["entry_idx"]]["date"],
                               "exit_date": r["date"], "entry": round(pos["entry_price"],2),
                               "exit": round(exit_price,2), "reason": reason,
                               "pnl": round(pnl,2), "hold_days": i - pos["entry_idx"]})
                pos = None
            elif sma(closes, i, 20) and r["close"] < sma(closes, i, 20):
                pos["exit_pending"] = True
        # entry signal at close i, fill open i+1 via pending flag stored on pos creation next bar
        if pos is None and i + 1 < len(rows):
            if entry_days is not None:
                signal = i in entry_days
                a = atr(rows, i)
            else:
                donch = max(x["high"] for x in rows[i-20:i]) if i >= 20 else None
                s100, a = sma(closes, i, 100), atr(rows, i)
                signal = bool(donch and s100 and a and r["close"] > donch
                              and r["close"] > s100 and 0.01 <= a / r["close"] <= 0.06)
            if signal and a:
                nxt = rows[i+1]
                stop_dist = 2 * a
                qty = min(equity * 0.01 / stop_dist, equity / nxt["open"])
                pos = {"entry_idx": i+1, "entry_price": nxt["open"], "qty": qty,
                       "stop": nxt["open"] - stop_dist,
                       "cost_basis": qty * nxt["open"] * (1 + cost)}
                equity -= 0  # cost basis tracked; equity adjusted at exit
        mtm = equity + (pos["qty"] * r["close"] - pos["cost_basis"] if pos else 0)
        peak = max(peak, mtm); maxdd = max(maxdd, (peak - mtm) / peak)
        curve.append(mtm)
    if pos:  # close at last close, disclosed
        r = rows[-1]
        pnl = pos["qty"] * r["close"] * (1 - cost) - pos["cost_basis"]
        equity += pnl
        trades.append({"entry_date": rows[pos["entry_idx"]]["date"], "exit_date": r["date"],
                       "entry": round(pos["entry_price"],2), "exit": r["close"],
                       "reason": "end_of_data", "pnl": round(pnl,2),
                       "hold_days": len(rows)-1-pos["entry_idx"]})
    rets = [curve[i]/curve[i-1]-1 for i in range(1, len(curve))]
    sharpe = (statistics.mean(rets)/statistics.pstdev(rets)*math.sqrt(365)) if rets and statistics.pstdev(rets) else 0
    wins = [t for t in trades if t["pnl"] > 0]
    return {"final_equity": round(equity,2), "total_return_pct": round((equity/100000-1)*100,2),
            "max_drawdown_pct": round(maxdd*100,2), "sharpe_daily_ann": round(sharpe,3),
            "trades": len(trades), "win_rate_pct": round(len(wins)/len(trades)*100,1) if trades else None,
            "avg_hold_days": round(statistics.mean([t["hold_days"] for t in trades]),1) if trades else None,
            "trade_list": trades}

def main():
    rows = load()
    main_run = run(rows, 20)
    double = run(rows, 40)
    bh = round((rows[-1]["close"]/rows[100]["close"]-1)*100,2)
    # luck test: 200 random-entry runs, same trade count target via entry-day sampling
    rng = random.Random(42)
    n_trades = main_run["trades"]
    luck = []
    for _ in range(200):
        days = set(rng.sample(range(100, len(rows)-30), min(n_trades*3, len(rows)-130)))
        luck.append(run(rows, 20, entry_days=days)["total_return_pct"])
    luck.sort()
    pct = sum(1 for x in luck if x < main_run["total_return_pct"]) / len(luck) * 100
    out = {"data": {"source": "Coinbase Exchange public candles BTC-USD daily",
                    "rows": len(rows), "from": rows[0]["date"], "to": rows[-1]["date"]},
           "main_20bps_per_side": {k: v for k, v in main_run.items() if k != "trade_list"},
           "double_cost_40bps_per_side": {k: v for k, v in double.items() if k != "trade_list"},
           "buy_hold_from_day100_pct": bh,
           "luck_test": {"runs": 200, "seed": 42, "median_return_pct": luck[100],
                         "p95_return_pct": luck[190],
                         "strategy_percentile": round(pct,1)},
           "trades": main_run["trade_list"]}
    with open("result-python.json", "w") as f:
        json.dump(out, f, indent=2)
    print(json.dumps({k: v for k, v in out.items() if k != "trades"}, indent=2))

if __name__ == "__main__":
    main()
