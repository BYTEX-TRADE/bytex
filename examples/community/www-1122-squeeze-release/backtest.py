#!/usr/bin/env python3
"""Independent Python replica of strategy.json logic, for evidence only.

The authoritative run is the Bytex engine backtest (see README). This replica
exists so the reported figures can be checked without a .NET SDK: same entry
rules, next-bar-open fills, 0.1% fee per side, stop = BB middle - 0.5*ATR,
2R target, breakeven trail after 1R, 48-bar time stop, risk 0.5% capped at
25% of balance notional.

Data: Kraken public OHLC, XBTUSD 60m (no keys). Usage:
  curl -s 'https://api.kraken.com/0/public/OHLC?pair=XBTUSD&interval=60' -o kraken.json
  python3 backtest.py kraken.json
"""
import json, math, statistics, sys
from datetime import datetime, timezone

def indicators(bars):
    closes = [b[4] for b in bars]
    bb_u, bb_m, atr, mfi, adx = [None]*len(bars), [None]*len(bars), [None]*len(bars), [None]*len(bars), [None]*len(bars)
    for i in range(19, len(bars)):
        w = closes[i-19:i+1]; m = statistics.fmean(w); sd = statistics.pstdev(w)
        bb_m[i], bb_u[i] = m, m + 2*sd
    trs, pdm, mdm, tpv = [], [], [], []
    for i, b in enumerate(bars):
        if i == 0: trs.append(b[2]-b[3]); pdm.append(0.0); mdm.append(0.0)
        else:
            p = bars[i-1]
            trs.append(max(b[2]-b[3], abs(b[2]-p[4]), abs(b[3]-p[4])))
            up, dn = b[2]-p[2], p[3]-b[3]
            pdm.append(up if up > dn and up > 0 else 0.0)
            mdm.append(dn if dn > up and dn > 0 else 0.0)
        # Kraken OHLC row: [time, open, high, low, close, vwap, volume, count]
        # bars[] keeps that order, so volume is b[6]; b[5] is VWAP, not volume.
        tp = (b[2]+b[3]+b[4])/3; tpv.append((tp, tp*b[6]))
    def wilder(vals, period=14):
        out = [None]*len(vals); s = sum(vals[1:period+1]); out[period] = s/period
        for i in range(period+1, len(vals)):
            out[i] = (out[i-1]*(period-1) + vals[i]) / period
        return out
    atr = wilder(trs)
    str_, sp, sm = wilder(trs), wilder(pdm), wilder(mdm)
    dx = [None]*len(bars)
    for i in range(14, len(bars)):
        if str_[i]:
            pdi, mdi = 100*sp[i]/str_[i], 100*sm[i]/str_[i]
            dx[i] = 100*abs(pdi-mdi)/(pdi+mdi) if pdi+mdi else 0.0
    for i in range(27, len(bars)):
        window = [d for d in dx[i-13:i+1] if d is not None]
        if len(window) == 14: adx[i] = statistics.fmean(window)
    for i in range(14, len(bars)):
        pos = sum(tpv[j][1] for j in range(i-13, i+1) if tpv[j][0] > tpv[j-1][0])
        neg = sum(tpv[j][1] for j in range(i-13, i+1) if tpv[j][0] < tpv[j-1][0])
        mfi[i] = 100 - 100/(1 + pos/neg) if neg else 100.0
    return bb_u, bb_m, atr, mfi, adx

def main(path):
    raw = json.load(open(path))["result"]["XXBTZUSD"]
    bars = [[int(r[0])] + [float(x) for x in r[1:7]] for r in raw[:-1]]  # drop in-progress bar; r[5]=vwap, r[6]=volume
    bb_u, bb_m, atr, mfi, adx = indicators(bars)
    bal, peak, maxdd, trades, pos = 100_000.0, 100_000.0, 0.0, [], None
    for i in range(28, len(bars)-1):
        if pos:
            b = bars[i]; pos["bars"] += 1
            if b[2] >= pos["entry"] + pos["risk"]: pos["stop"] = max(pos["stop"], pos["entry"])
            exit_px = reason = None
            if b[3] <= pos["stop"]: exit_px, reason = min(pos["stop"], b[1]), "stop"
            elif b[2] >= pos["target"]: exit_px, reason = pos["target"], "target"
            elif pos["bars"] >= 48: exit_px, reason = b[4], "time"
            if exit_px:
                pnl = pos["qty"]*(exit_px - pos["entry"]) - 0.001*pos["qty"]*(pos["entry"]+exit_px)
                bal += pnl; trades.append({**pos, "exit": exit_px, "reason": reason, "pnl": round(pnl, 2),
                    "exitTime": datetime.fromtimestamp(b[0], timezone.utc).isoformat()})
                pos = None
        if not pos and None not in (bb_u[i], bb_u[i-1], adx[i], mfi[i], atr[i]):
            cross = bars[i-1][4] <= bb_u[i-1] and bars[i][4] > bb_u[i]
            if cross and adx[i] > 20 and 50 < mfi[i] < 80:
                entry = bars[i+1][1]; stop = bb_m[i] - 0.5*atr[i]; risk = entry - stop
                if risk > 0:
                    qty = min(bal*0.005/risk, bal*0.25/entry)
                    pos = {"entry": entry, "stop": stop, "target": entry+2*risk, "risk": risk,
                           "qty": qty, "bars": 0,
                           "entryTime": datetime.fromtimestamp(bars[i+1][0], timezone.utc).isoformat()}
        peak = max(peak, bal); maxdd = max(maxdd, peak-bal)
    wins = [t for t in trades if t["pnl"] > 0]
    result = {
        "engine": "python-replica (not the Bytex engine; see README)",
        "data": {"source": "Kraken public OHLC XBTUSD 60m", "bars": len(bars),
                 "from": datetime.fromtimestamp(bars[0][0], timezone.utc).isoformat(),
                 "to": datetime.fromtimestamp(bars[-1][0], timezone.utc).isoformat()},
        "startingBalanceUSD": 100000, "endingBalanceUSD": round(bal, 2),
        "netPnlUSD": round(bal-100000, 2), "trades": len(trades),
        "winRatePct": round(100*len(wins)/len(trades), 1) if trades else None,
        "maxDrawdownUSD": round(maxdd, 2), "openPositionAtEnd": bool(pos),
        "feePerSidePct": 0.1, "tradeLog": trades}
    json.dump(result, open("result.json", "w"), indent=2)
    print(json.dumps({k: v for k, v in result.items() if k != "tradeLog"}, indent=2))

if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "kraken.json")
