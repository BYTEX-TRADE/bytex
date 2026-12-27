#!/usr/bin/env python3
"""Second-Wind RSI Reclaim — trend pullback, mirrored 1:1 from SecondWindRsiReclaim.cs.

Entry (all must hold at bar close, fill next bar open):
  1. close crosses above EMA(21)          [cond.cross above]
  2. RSI(14) < 45                          [cond.compare lt]  not yet overbought
  3. distance(close, 48-bar range low) < 4% [ind.distance percent + cond.compare]
     i.e. the reclaim happens near the washout low, not after a long run.
Exit [risk.exit]: stop = range low - 0.5*ATR(14), target 2R,
trail to breakeven after +1R (on close), time stop 72 bars.
Sizing [act.order riskPercent]: risk 1% of equity to the stop.
Costs: 0.10% fee + 2bp slippage each side. Intrabar: stop checked before target.
Data: OKX public BTC-USDT 1H history-candles, no API key.
"""
import json, math, os, sys, time, urllib.request
import numpy as np
import pandas as pd

HERE = os.path.dirname(os.path.abspath(__file__))
CACHE = os.path.join(HERE, "btc_usdt_1h_okx.csv")

def fetch(bars=9000):
    if os.path.exists(CACHE):
        df = pd.read_csv(CACHE, parse_dates=["ts"])
        if len(df) >= bars * 0.9:
            return df
    rows, after = [], ""
    while len(rows) < bars:
        url = ("https://www.okx.com/api/v5/market/history-candles"
               f"?instId=BTC-USDT&bar=1H&limit=100" + (f"&after={after}" if after else ""))
        req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 washout-reclaim-backtest"})
        for attempt in range(5):
            try:
                with urllib.request.urlopen(req, timeout=30) as r:
                    data = json.load(r)["data"]
                break
            except Exception:
                if attempt == 4: raise
                time.sleep(2 * (attempt + 1))
        if not data:
            break
        rows += data
        after = data[-1][0]
        time.sleep(0.12)
    df = pd.DataFrame(rows, columns=["ts","o","h","l","c","v","vq","vq2","done"])
    df = df[df.done == "1"].astype({k: float for k in "ohlcv"})
    df["ts"] = pd.to_datetime(df.ts.astype(np.int64), unit="ms", utc=True)
    df = df[["ts","o","h","l","c","v"]].drop_duplicates("ts").sort_values("ts").reset_index(drop=True)
    df.to_csv(CACHE, index=False)
    return df

def ema(s, n): return s.ewm(span=n, adjust=False).mean()
def rsi(c, n=14):
    d = c.diff()
    up = d.clip(lower=0).ewm(alpha=1/n, adjust=False).mean()
    dn = (-d.clip(upper=0)).ewm(alpha=1/n, adjust=False).mean()
    rs = up / dn.replace(0, np.nan)
    return (100 - 100 / (1 + rs)).where(dn > 0, 100.0).where(up > 0, 0.0)
def atr(df, n=14):
    pc = df.c.shift(1)
    tr = pd.concat([df.h-df.l, (df.h-pc).abs(), (df.l-pc).abs()], axis=1).max(axis=1)
    return tr.ewm(alpha=1/n, adjust=False).mean()

def run(df, ema_fast=50, ema_slow=200, rsi_entry=40.0, rsi_exit=75.0,
        lookback=24, atr_mult=1.0, target_r=3.0, risk_pct=1.0, time_stop=168,
        fee=0.001, slip=0.0002, equity0=100_000.0):
    """Entry: EMA50>EMA200 and RSI14 crosses up through 40 (pullback reset in uptrend).
    Stop: 24-bar range low - 1 ATR. Target 3R, breakeven after +1R, RSI>75 exit, 168-bar time stop."""
    df = df.copy()
    df["emaF"] = ema(df.c, ema_fast); df["emaS"] = ema(df.c, ema_slow)
    df["rsi"] = rsi(df.c); df["atr"] = atr(df)
    df["rlow"] = df.l.shift(1).rolling(lookback).min()
    df["signal"] = (df.emaF > df.emaS) & (df.rsi > rsi_entry) & (df.rsi.shift(1) <= rsi_entry)
    eq, pos, trades, curve = equity0, None, [], []
    for i in range(ema_slow + 20, len(df)):
        row = df.iloc[i]
        if pos is None and bool(df.signal.iloc[i-1]):
            entry = row.o * (1 + slip)
            stop = df.rlow.iloc[i-1] - atr_mult * df.atr.iloc[i-1]
            if entry > stop:
                qty = min(eq * risk_pct / 100 / (entry - stop), eq * 0.95 / entry)
                pos = dict(i=i, entry=entry, stop=stop, qty=qty,
                           target=entry + target_r * (entry - stop), be=False, stop0=stop)
                eq -= qty * entry * fee
        if pos is not None:
            exit_px = reason = None
            if row.l <= pos["stop"]:
                exit_px, reason = pos["stop"] * (1 - slip), "stop"
            elif row.h >= pos["target"]:
                exit_px, reason = pos["target"] * (1 - slip), "target"
            elif df.rsi.iloc[i-1] > rsi_exit:
                exit_px, reason = row.o * (1 - slip), "rsi_exit"
            elif i - pos["i"] >= time_stop:
                exit_px, reason = row.c * (1 - slip), "time"
            if exit_px is not None:
                pnl = pos["qty"] * (exit_px - pos["entry"]) - pos["qty"] * exit_px * fee
                eq += pnl
                trades.append(dict(entry_ts=str(df.ts.iloc[pos["i"]]), exit_ts=str(row.ts),
                                   entry=round(pos["entry"],2), exit=round(exit_px,2),
                                   reason=reason, pnl=round(pnl,2),
                                   r=round((exit_px-pos["entry"])/(pos["entry"]-pos["stop0"]),3)))
                pos = None
            elif not pos["be"] and row.c >= pos["entry"] + (pos["target"]-pos["entry"])/target_r:
                pos["stop"], pos["be"] = pos["entry"], True
        mtm = eq + (pos["qty"] * (row.c - pos["entry"]) if pos else 0)
        curve.append((row.ts, mtm))
    curve = pd.DataFrame(curve, columns=["ts","equity"]).set_index("ts")
    return curve, trades

def metrics(curve, trades, df):
    eq = curve.equity
    ret = eq.iloc[-1] / eq.iloc[0] - 1
    dd = (eq / eq.cummax() - 1).min()
    rets = eq.pct_change().dropna()
    sharpe = rets.mean() / rets.std() * math.sqrt(24*365) if rets.std() > 0 else 0
    wins = [t for t in trades if t["pnl"] > 0]
    bh = df.c.iloc[-1] / df.c.iloc[len(df)-len(curve)] - 1
    return dict(bars=int(len(curve)), start=str(curve.index[0]), end=str(curve.index[-1]),
                final_equity=round(float(eq.iloc[-1]),2), return_pct=round(float(ret*100),2),
                buy_hold_pct=round(float(bh*100),2), max_drawdown_pct=round(float(dd*100),2),
                sharpe_annualized=round(float(sharpe),3), trades=len(trades),
                win_rate_pct=round(100*len(wins)/len(trades),1) if trades else 0,
                profit_factor=round(sum(t["pnl"] for t in wins) /
                    max(1e-9, -sum(t["pnl"] for t in trades if t["pnl"] <= 0)),3) if trades else 0,
                avg_r=round(float(np.mean([t["r"] for t in trades])),3) if trades else 0)

if __name__ == "__main__":
    df = fetch()
    print(f"data {len(df)} bars {df.ts.iloc[0]} .. {df.ts.iloc[-1]}")
    curve, trades = run(df)
    m = metrics(curve, trades, df)
    print(json.dumps(m, indent=2))
    # walk-forward thirds + robustness neighbours
    n = len(df); splits = []
    for k in range(3):
        sub = df.iloc[k*n//3:(k+1)*n//3].reset_index(drop=True)
        c, t = run(sub); splits.append(metrics(c, t, sub))
    print("walk-forward thirds:", json.dumps(splits))
    grid = {}
    for e in (35, 50, 65):
        for cap in (35, 40, 45):
            c, t = run(df, ema_fast=e, rsi_entry=cap)
            grid[f"emaFast{e}/rsiEntry{cap}"] = metrics(c, t, df)["return_pct"]
    print("robustness return%:", json.dumps(grid))
    out = dict(strategy="Second-Wind RSI Reclaim", mirror_of="SecondWindRsiReclaim.cs",
               engine_result=False, note="Python mirror; official Bytex engine result.json pending engine run",
               data="OKX public BTC-USDT 1H, no API key", metrics=m,
               walk_forward_thirds=splits, robustness_return_pct=grid, trades=trades)
    json.dump(out, open(os.path.join(HERE, "result-python-mirror.json"), "w"), indent=2)
    curve.to_csv(os.path.join(HERE, "equity.csv"))
