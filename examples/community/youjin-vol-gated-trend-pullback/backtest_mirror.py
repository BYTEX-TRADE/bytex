#!/usr/bin/env python3
"""Independent mirror backtest of the Bytex strategy document logic.

The official engine could not be executed in the authoring environment
(untrusted-code execution check), so this stdlib-only script mirrors the
document graph bar-by-bar on public Binance BTCUSDT 1h klines.
It is NOT the engine result.json; the README says so plainly.

Logic (identical to strategy.json):
  entry (all, at bar close, only when flat):
    close > EMA200            trend regime
    ADX14 > 25                trend strength (skip chop)
    zscore(ATR14, 100) < 1.0  volatility gate (skip vol spikes)
    RSI14 < 50                pullback, not chasing
    close crosses above EMA20 reclaim trigger
  sizing: risk 0.75% of equity to a 2xATR stop, notional capped at 25%
  exit: stop 2xATR, target 2.5R, breakeven trail after +1R, time stop 72 bars
  fills: next bar open, 5 bps fee + 2 bps slippage per side
"""
import json, math, os, statistics, urllib.request

START = 1735689600000          # 2025-01-01T00:00Z
END = 1798243200000            # 2026-12-26T00:00Z (authoring date)
URL = ("https://data-api.binance.vision/api/v3/klines"
       "?symbol=BTCUSDT&interval=1h&limit=1000&startTime={}&endTime={}")

def fetch():
    if os.path.exists("btcusdt-1h-cache.json"):
        return [tuple(b) for b in json.load(open("btcusdt-1h-cache.json"))]
    bars, t = [], START
    while t < END:
        with urllib.request.urlopen(URL.format(t, END), timeout=30) as r:
            chunk = json.load(r)
        if not chunk:
            break
        bars += chunk
        t = chunk[-1][0] + 3600000
    out = [(int(b[0]), float(b[1]), float(b[2]), float(b[3]), float(b[4])) for b in bars]
    json.dump(out, open("btcusdt-1h-cache.json", "w"))
    return out

def ema(vals, period):
    k, out, cur = 2 / (period + 1), [], None
    for v in vals:
        cur = v if cur is None else v * k + cur * (1 - k)
        out.append(cur)
    return out

def rsi(closes, period=14):
    out, gains, losses = [50.0] * len(closes), [], []
    for i in range(1, len(closes)):
        d = closes[i] - closes[i - 1]
        gains.append(max(d, 0)); losses.append(max(-d, 0))
        if i >= period:
            g = sum(gains[-period:]) / period; l = sum(losses[-period:]) / period
            out[i] = 100.0 if l == 0 else 100 - 100 / (1 + g / l)
    return out

def atr_adx(bars, period=14):
    n = len(bars); atr = [0.0] * n; adx = [0.0] * n
    trs, pdm, mdm = [], [], []
    for i in range(1, n):
        _, _, h, l, c = bars[i]; pc = bars[i - 1][4]; ph, pl = bars[i - 1][2], bars[i - 1][3]
        trs.append(max(h - l, abs(h - pc), abs(l - pc)))
        up, dn = h - ph, pl - l
        pdm.append(up if up > dn and up > 0 else 0.0)
        mdm.append(dn if dn > up and dn > 0 else 0.0)
    def wilder(vals):
        out, cur = [], None
        for v in vals:
            cur = v if cur is None else (cur * (period - 1) + v) / period
            out.append(cur)
        return out
    atr_s, p_s, m_s = wilder(trs), wilder(pdm), wilder(mdm)
    dx = []
    for i in range(len(trs)):
        atr[i + 1] = atr_s[i]
        pdi = 100 * p_s[i] / atr_s[i] if atr_s[i] else 0
        mdi = 100 * m_s[i] / atr_s[i] if atr_s[i] else 0
        dx.append(100 * abs(pdi - mdi) / (pdi + mdi) if pdi + mdi else 0)
    for i, v in enumerate(wilder(dx)):
        adx[i + 1] = v
    return atr, adx

def zscore(vals, period=100):
    out = [0.0] * len(vals)
    for i in range(period, len(vals)):
        w = vals[i - period:i]; sd = statistics.pstdev(w)
        out[i] = (vals[i] - statistics.mean(w)) / sd if sd else 0.0
    return out

def main():
    bars = fetch()
    closes = [b[4] for b in bars]
    e20, e200 = ema(closes, 20), ema(closes, 200)
    r = rsi(closes); atr, adx = atr_adx(bars); az = zscore(atr)
    equity, peak, maxdd = 100000.0, 100000.0, 0.0
    pos, trades, curve = None, [], []
    FEE, SLIP = 0.0005, 0.0002
    for i in range(300, len(bars) - 1):
        ts, o, h, l, c = bars[i]
        if pos:
            stop, target, qty, entry, held = pos["stop"], pos["target"], pos["qty"], pos["entry"], i - pos["i"]
            exit_px = reason = None
            if l <= stop: exit_px, reason = min(o, stop), "stop"
            elif h >= target: exit_px, reason = max(o, target), "target"
            elif held >= 72: exit_px, reason = c, "time"
            if not pos["be"] and h >= entry + pos["risk_dist"]:
                pos["stop"] = max(pos["stop"], entry); pos["be"] = True
            if exit_px:
                px = exit_px * (1 - SLIP)
                pnl = qty * (px - entry) - FEE * qty * (px + entry)
                equity += pnl
                trades.append({"entry_i": pos["i"], "exit_i": i, "entry": round(entry, 2),
                               "exit": round(px, 2), "qty": round(qty, 6), "pnl": round(pnl, 2),
                               "reason": reason, "bars": held})
                pos = None
        if not pos:
            cross = closes[i - 1] <= e20[i - 1] and c > e20[i]
            if os.environ.get("MODE") == "breakout":
                hh = max(b[2] for b in bars[i-20:i])
                cross = c > hh and closes[i-1] <= max(b[2] for b in bars[i-21:i-1])
            if c > e200[i] and adx[i] > float(os.environ.get("ADX_MIN","25")) and az[i] < 1.0 and r[i] < float(os.environ.get("RSI_CAP","50")) and cross:
                entry = bars[i + 1][1] * (1 + SLIP)
                dist = float(os.environ.get("STOP_MULT","2")) * atr[i]
                qty = min(equity * 0.0075 / dist, equity * 0.25 / entry)
                pos = {"i": i + 1, "entry": entry, "qty": qty, "stop": entry - dist,
                       "target": entry + float(os.environ.get("TARGET_R","2.5")) * dist, "risk_dist": dist, "be": False}
        mark = equity + (pos["qty"] * (c - pos["entry"]) if pos else 0)
        peak = max(peak, mark); maxdd = max(maxdd, (peak - mark) / peak)
        curve.append(mark)
    wins = [t for t in trades if t["pnl"] > 0]
    rets = [curve[i] / curve[i - 1] - 1 for i in range(1, len(curve))]
    sharpe = (statistics.mean(rets) / statistics.pstdev(rets) * math.sqrt(24 * 365)) if rets and statistics.pstdev(rets) else 0
    bh = closes[-1] / closes[300] - 1
    result = {
        "mirror": True, "engineResult": False,
        "data": {"source": "Binance public klines BTCUSDT 1h", "bars": len(bars),
                 "from": bars[0][0], "to": bars[-1][0]},
        "startingEquityUsdt": 100000, "finalEquityUsdt": round(equity, 2),
        "netReturnPct": round((equity / 100000 - 1) * 100, 2),
        "buyHoldReturnPct": round(bh * 100, 2),
        "trades": len(trades), "winRatePct": round(100 * len(wins) / len(trades), 1) if trades else 0,
        "maxDrawdownPct": round(maxdd * 100, 2), "sharpeAnnualizedHourly": round(sharpe, 2),
        "avgBarsHeld": round(statistics.mean([t["bars"] for t in trades]), 1) if trades else 0,
        "exitReasons": {k: sum(1 for t in trades if t["reason"] == k) for k in ("stop", "target", "time")},
        "feesSlippage": "5bps fee + 2bps slippage per side, next-bar-open fills",
        "tradesDetail": trades,
    }
    print(json.dumps({k: v for k, v in result.items() if k != "tradesDetail"}, indent=2))
    with open("mirror-result.json", "w") as f:
        json.dump(result, f, indent=2)

if __name__ == "__main__":
    main()
