#!/usr/bin/env python3
"""Independent reference simulator for strategy.json (NOT the Bytex engine).

Purpose: sanity-check the entry/exit logic and produce clearly-labelled
synthetic-data evidence before the engine backtest is run. Indicator
definitions follow the textbook forms (Bollinger population SD, Keltner
EMA20 +/- 2*ATR10 Wilder, Aroon 25, MFI 14, ATR 14 Wilder); small
differences from the engine's implementations are possible, so numbers
here must never be presented as engine results.
"""
import json, math, random, statistics

def ema_series(xs, period):
    out=[None]*len(xs); k=2/(period+1)
    if len(xs)>=period:
        v=sum(xs[:period])/period; out[period-1]=v
        for i in range(period,len(xs)):
            v=xs[i]*k+v*(1-k); out[i]=v
    return out

def atr_series(bars, period):
    out=[None]*len(bars); trs=[]
    for i,b in enumerate(bars):
        pc=bars[i-1][3] if i else b[3]
        trs.append(max(b[1]-b[2],abs(b[1]-pc),abs(b[2]-pc)))
    if len(bars)>period:
        v=sum(trs[1:period+1])/period; out[period]=v
        for i in range(period+1,len(bars)):
            v=(v*(period-1)+trs[i])/period; out[i]=v
    return out

def aroon_up(bars, period, i):
    window=bars[i-period:i+1]
    highs=[b[1] for b in window]
    since=period-max(range(len(highs)),key=lambda j:highs[j])
    return 100*(period-since)/period

def mfi(bars, period, i):
    pos=neg=0.0
    for j in range(i-period+1,i+1):
        tp=lambda b:(b[1]+b[2]+b[3])/3
        flow=tp(bars[j])*bars[j][4]
        if tp(bars[j])>tp(bars[j-1]): pos+=flow
        elif tp(bars[j])<tp(bars[j-1]): neg+=flow
    return 100.0 if neg==0 else 100-100/(1+pos/neg)

def synthetic_bars(n=6000, seed=20261225):
    rng=random.Random(seed); price=60000.0; bars=[]
    regimes=[(0.0012,0.006),(0.0,0.0025),(-0.0010,0.007),(0.0004,0.010),(0.0,0.002)]
    for i in range(n):
        drift,vol=regimes[(i//600)%len(regimes)]
        o=price; c=o*math.exp(rng.gauss(drift,vol))
        h=max(o,c)*math.exp(abs(rng.gauss(0,vol/2))); l=min(o,c)*math.exp(-abs(rng.gauss(0,vol/2)))
        bars.append((o,h,l,c,rng.uniform(50,500))); price=c
    return bars

def run(bars, balance=100000.0, fee=0.001):
    closes=[b[3] for b in bars]; ema20=ema_series(closes,20)
    atr10=atr_series(bars,10); atr14=atr_series(bars,14)
    trades=[]; pos=None; cooldown_until=-1; peak=balance; maxdd=0.0; equity=balance
    for i,b in enumerate(bars):
        o,h,l,c,_=b
        if pos:
            exit_px=reason=None
            if l<=pos["stop"]: exit_px,reason=pos["stop"],"stop"
            elif h>=pos["target"]: exit_px,reason=pos["target"],"target"
            elif i-pos["i"]>=48: exit_px,reason=c,"time"
            if exit_px is not None:
                pnl=pos["qty"]*(exit_px-pos["entry"])-fee*pos["qty"]*(pos["entry"]+exit_px)
                balance+=pnl; trades.append({**pos,"exit_i":i,"exit":exit_px,"reason":reason,"pnl":pnl})
                if pnl<0: cooldown_until=i+12
                pos=None
            elif h>=pos["entry"]+pos["risk"]: pos["stop"]=max(pos["stop"],pos["entry"])
        equity=balance+(pos["qty"]*(c-pos["entry"]) if pos else 0)
        peak=max(peak,equity); maxdd=max(maxdd,peak-equity)
        if pos or i<30 or i<=cooldown_until: continue
        window=closes[i-19:i+1]; mid=sum(window)/20; sd=statistics.pstdev(window)
        bb_up,bb_lo=mid+2*sd,mid-2*sd
        if ema20[i] is None or atr10[i] is None or atr14[i] is None: continue
        kc_up,kc_lo=ema20[i]+2*atr10[i],ema20[i]-2*atr10[i]
        prev_window=closes[i-20:i]; prev_mid=sum(prev_window)/20
        squeeze=bb_up<kc_up and bb_lo>kc_lo
        reclaim=closes[i-1]<=prev_mid and c>mid
        if squeeze and reclaim and aroon_up(bars,25,i)>=72 and 45<=mfi(bars,14,i)<=68:
            risk_dist=1.5*atr14[i]
            qty=min(balance*0.005/risk_dist, balance*0.20/c)
            pos={"i":i,"entry":c,"qty":qty,"stop":c-risk_dist,"target":c+2*risk_dist,"risk":risk_dist}
    if pos:
        c=bars[-1][3]; pnl=pos["qty"]*(c-pos["entry"])-fee*pos["qty"]*(pos["entry"]+c)
        balance+=pnl; trades.append({**pos,"exit_i":len(bars)-1,"exit":c,"reason":"end","pnl":pnl})
    wins=sum(1 for t in trades if t["pnl"]>0)
    gross_w=sum(t["pnl"] for t in trades if t["pnl"]>0); gross_l=-sum(t["pnl"] for t in trades if t["pnl"]<0)
    return {"data":"SYNTHETIC (seed 20261225, 6000 regime-switching 4h bars) - not engine output, not live BTCUSDT",
            "startingBalanceUSDT":100000.0,"endingBalanceUSDT":round(balance,2),
            "closedPositions":len(trades),"wins":wins,
            "winRate":round(wins/len(trades),4) if trades else None,
            "profitFactor":round(gross_w/gross_l,4) if gross_l else None,
            "maxDrawdownUSDT":round(maxdd,2),"feePerSide":fee,
            "reasons":{r:sum(1 for t in trades if t["reason"]==r) for r in sorted({t["reason"] for t in trades})}}

if __name__=="__main__":
    print(json.dumps(run(synthetic_bars()),indent=2))
