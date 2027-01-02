#!/usr/bin/env python3
"""Independent simulation of the regression-quality pullback rules.

This is NOT the Bytex engine. It exists so a reviewer can check the idea and
the arithmetic without trusting the strategy document: it re-implements the
same entry/exit rules in plain Python over public OKX BTC-USDT 1H candles
(no API key) and prints the figures quoted in the README.

Assumptions (stated so they can be challenged):
- Signal is evaluated on a closed 1H bar; entry fills at the next bar open.
- Stop = signal close - 2.5 * ATR(14, Wilder). Target = entry + 2R.
- If a bar touches both stop and target, the stop is assumed to fill first.
- After a bar's high reaches entry + 1R, the stop moves to entry * 1.001
  from the next bar on (breakeven lock-in, never loosened).
- Time stop: exit at the close 72 bars after entry.
- Fees 0.10% of notional on entry and exit. No slippage beyond that.
- Size risks 0.5% of equity to the stop, capped at 25% of equity notional.
- 12-bar cooldown after a losing close; no new entry on a UTC day whose
  realised loss already reached 2% of equity.
"""
import json
import math
import statistics
import sys
import urllib.request
from datetime import datetime, timezone

START_MS = int(datetime(2025, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)
END_MS = int(datetime(2027, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)


def fetch():
    bars, after = {}, END_MS
    while after > START_MS:
        url = ("https://www.okx.com/api/v5/market/history-candles"
               f"?instId=BTC-USDT&bar=1H&limit=300&after={after}")
        req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-sim"})
        with urllib.request.urlopen(req, timeout=30) as resp:
            payload = json.load(resp)
        rows = payload["data"]
        if not rows:
            break
        for r in rows:
            ts = int(r[0])
            if START_MS <= ts < END_MS and r[8] == "1":
                bars[ts] = tuple(float(x) for x in r[1:6])  # o h l c vol
        after = min(int(r[0]) for r in rows)
    return [(ts, *bars[ts]) for ts in sorted(bars)]


def indicators(bars):
    closes = [b[4] for b in bars]
    ema, k = [], 2 / 51
    for c in closes:
        ema.append(c if not ema else ema[-1] + k * (c - ema[-1]))
    atr, prev_close = [], None
    for _, o, h, l, c, _v in bars:
        tr = h - l if prev_close is None else max(h - l, abs(h - prev_close), abs(l - prev_close))
        atr.append(tr if len(atr) < 14 else (atr[-1] * 13 + tr) / 14)
        if len(atr) == 14:
            atr[-1] = sum(atr) / 14
        prev_close = c
    slope_r2 = [(0.0, 0.0)] * len(bars)
    n, xs = 48, list(range(48))
    mx, sxx = statistics.mean(xs), sum((x - statistics.mean(xs)) ** 2 for x in xs)
    for i in range(n - 1, len(bars)):
        ys = closes[i - n + 1:i + 1]
        my = statistics.mean(ys)
        sxy = sum((x - mx) * (y - my) for x, y in zip(xs, ys))
        syy = sum((y - my) ** 2 for y in ys)
        slope_r2[i] = (sxy / sxx, (sxy * sxy) / (sxx * syy) if syy else 0.0)
    z = [0.0] * len(bars)
    for i in range(23, len(bars)):
        w = closes[i - 23:i + 1]
        sd = statistics.pstdev(w)
        z[i] = (closes[i] - statistics.mean(w)) / sd if sd else 0.0
    return ema, atr, slope_r2, z


def run(bars, r2_min=0.55, z_entry=-1.0):
    ema, atr, slope_r2, z = indicators(bars)
    equity, peak, max_dd = 100_000.0, 100_000.0, 0.0
    trades, pos, cooldown_until, day_loss = [], None, -1, {}
    for i, (ts, o, h, l, c, _v) in enumerate(bars):
        if pos is not None:
            exit_price = reason = None
            if l <= pos["stop"]:
                exit_price, reason = min(pos["stop"], o), "stop"
            elif h >= pos["target"]:
                exit_price, reason = max(pos["target"], o), "target"
            elif i - pos["i"] >= 72:
                exit_price, reason = c, "time"
            if exit_price is not None:
                pnl = pos["qty"] * (exit_price - pos["entry"]) - 0.001 * pos["qty"] * (pos["entry"] + exit_price)
                equity += pnl
                day = datetime.fromtimestamp(ts / 1000, timezone.utc).date().isoformat()
                if pnl < 0:
                    day_loss[day] = day_loss.get(day, 0.0) - pnl
                    cooldown_until = i + 12
                trades.append({"entry_ts": pos["ts"], "exit_ts": ts, "entry": pos["entry"],
                               "exit": exit_price, "reason": reason, "pnl": round(pnl, 2),
                               "r": round(pnl / pos["risk"], 3) if pos["risk"] else None})
                pos = None
            elif h >= pos["entry"] + pos["risk_per_unit"]:
                pos["stop"] = max(pos["stop"], pos["entry"] * 1.001)
        peak, max_dd = max(peak, equity), max(max_dd, peak - equity)
        if pos is not None or i < 60 or i + 1 >= len(bars) or i <= cooldown_until:
            continue
        day = datetime.fromtimestamp(ts / 1000, timezone.utc).date().isoformat()
        if day_loss.get(day, 0.0) >= 0.02 * equity:
            continue
        slope, r2 = slope_r2[i]
        if c > ema[i] and slope > 0 and r2 >= r2_min and z[i - 1] <= z_entry < z[i]:
            entry, stop = bars[i + 1][1], c - 2.5 * atr[i]
            risk_per_unit = entry - stop
            if risk_per_unit <= 0:
                continue
            qty = min(0.005 * equity / risk_per_unit, 0.25 * equity / entry)
            pos = {"i": i + 1, "ts": bars[i + 1][0], "entry": entry, "stop": stop,
                   "target": entry + 2 * risk_per_unit, "qty": qty,
                   "risk": qty * risk_per_unit, "risk_per_unit": risk_per_unit}
    wins = [t for t in trades if t["pnl"] > 0]
    return {
        "bars": len(bars), "trades": len(trades), "wins": len(wins),
        "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else None,
        "net_pnl_usdt": round(equity - 100_000, 2), "ending_equity_usdt": round(equity, 2),
        "max_drawdown_usdt": round(max_dd, 2),
        "avg_r": round(statistics.mean(t["r"] for t in trades), 3) if trades else None,
        "exit_reasons": {r: sum(1 for t in trades if t["reason"] == r) for r in ("stop", "target", "time")},
        "open_at_end": pos is not None, "trade_list": trades,
    }


if __name__ == "__main__":
    data = fetch()
    print(f"fetched {len(data)} hourly bars", file=sys.stderr)
    if "--csv" in sys.argv:
        path = sys.argv[sys.argv.index("--csv") + 1]
        with open(path, "w") as fh:
            fh.write("timestamp,open,high,low,close,volume\n")
            for ts, o, h, l, c, v in data:
                fh.write(f"{ts},{o},{h},{l},{c},{v}\n")
        print(f"wrote {path}", file=sys.stderr)
    result = run(data)
    result["sensitivity"] = {
        f"r2>={r2},zCross>{zz}": {k: run(data, r2, zz)[k] for k in ("trades", "win_rate_pct", "net_pnl_usdt", "max_drawdown_usdt")}
        for r2, zz in [(0.45, -1.0), (0.65, -1.0), (0.55, -0.7), (0.55, -1.3)]
    }
    half = len(data) // 2
    result["first_half"] = {k: run(data[:half])[k] for k in ("trades", "win_rate_pct", "net_pnl_usdt")}
    result["second_half"] = {k: run(data[half:])[k] for k in ("trades", "win_rate_pct", "net_pnl_usdt")}
    print(json.dumps(result, indent=2))
