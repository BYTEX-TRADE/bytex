"""Independent logic check for strategy.json (not the Bytex engine).

Seeded synthetic hourly BTCUSDT-like bars: regime-switching drift so both
uptrends and pullbacks occur. Implements the documented rules: RSI(14)<30,
close>EMA(200), stop = 20-bar range low - 0.5*ATR(14), target 1.5R,
breakeven after 1R, 48-bar time stop, risk 0.5% capped at 25% notional,
0.1% fee per side. Deterministic: seed 42, 6000 bars.
"""
import json, math, random, statistics

random.seed(42)
bars=[]; price=50000.0
for i in range(6000):
    regime=(i//700)%3
    drift=[0.00045,-0.00035,0.00005][regime]
    shock=random.gauss(drift,0.006)
    o=price; c=price*math.exp(shock)
    h=max(o,c)*math.exp(abs(random.gauss(0,0.002)))
    l=min(o,c)*math.exp(-abs(random.gauss(0,0.002)))
    bars.append((o,h,l,c)); price=c

def ema(vals,p):
    k=2/(p+1); out=[None]*len(vals); v=vals[0]
    for i,x in enumerate(vals):
        v=x if i==0 else x*k+v*(1-k)
        if i>=p-1: out[i]=v
    return out

closes=[b[3] for b in bars]
trend=ema(closes,200)
# Wilder RSI(14) and ATR(14)
rsi=[None]*len(bars); atr=[None]*len(bars)
gains=[]; losses=[]; trs=[]
for i in range(1,len(bars)):
    d=closes[i]-closes[i-1]; gains.append(max(d,0)); losses.append(max(-d,0))
    trs.append(max(bars[i][1]-bars[i][2],abs(bars[i][1]-closes[i-1]),abs(bars[i][2]-closes[i-1])))
ag=sum(gains[:14])/14; al=sum(losses[:14])/14; a=sum(trs[:14])/14
for i in range(14,len(bars)):
    if i>14:
        ag=(ag*13+gains[i-1])/14; al=(al*13+losses[i-1])/14; a=(a*13+trs[i-1])/14
    rsi[i]=100 if al==0 else 100-100/(1+ag/al); atr[i]=a

cash=100000.0; equity=[]; trades=[]; pos=None
for i,b in enumerate(bars):
    o,h,l,c=b
    if pos:
        held=i-pos['i']
        if h>=pos['entry']+pos['risk'] and not pos['be']:
            pos['stop']=pos['entry']; pos['be']=True
        exit_price=None; reason=None
        if l<=pos['stop']: exit_price,reason=pos['stop'],'stop'
        elif h>=pos['target']: exit_price,reason=pos['target'],'target'
        elif held>=48: exit_price,reason=c,'time'
        if exit_price:
            pnl=pos['qty']*(exit_price-pos['entry'])-0.001*pos['qty']*(pos['entry']+exit_price)
            cash+=pnl; trades.append({**pos,'exit_i':i,'exit':round(exit_price,2),'reason':reason,'pnl':round(pnl,2)})
            pos=None
    if not pos and i>=220 and rsi[i] is not None and rsi[i]<30 and trend[i] and c>trend[i]:
        range_low=min(x[2] for x in bars[i-20:i])
        stop=range_low-0.5*atr[i]; risk=c-stop
        if risk>0:
            qty=min(0.005*cash/risk, 0.25*cash/c)
            pos={'i':i,'entry':round(c,2),'stop':round(stop,2),'target':round(c+1.5*risk,2),
                 'risk':risk,'qty':qty,'be':False,'rsi':round(rsi[i],2)}
    equity.append(cash+(pos['qty']*(c-pos['entry']) if pos else 0))

peak=-1e18; maxdd=0
for e in equity:
    peak=max(peak,e); maxdd=max(maxdd,peak-e)
wins=[t for t in trades if t['pnl']>0]
result={
 "note":"Independent Python logic check on seeded synthetic data; NOT a Bytex engine result. Engine result.json must come from running the official CLI (see README).",
 "data":{"kind":"synthetic regime-switching random walk","seed":42,"bars":6000,"timeframe":"60m","startPrice":50000},
 "startingBalanceUSDT":100000,"endingBalanceUSDT":round(cash,2),
 "netPnlUSDT":round(cash-100000,2),"trades":len(trades),
 "wins":len(wins),"winRatePct":round(100*len(wins)/len(trades),1) if trades else None,
 "maxDrawdownUSDT":round(maxdd,2),
 "exitReasons":{r:sum(1 for t in trades if t['reason']==r) for r in ('stop','target','time')},
 "openPositionAtEnd":bool(pos),
 "tradesDetail":[{k:t[k] for k in ('i','entry','stop','target','rsi','exit_i','exit','reason','pnl')} for t in trades],
}
print(json.dumps(result,indent=2))
with open(__file__.rsplit('/',1)[0]+'/independent_result.json','w') as f:
    json.dump(result,f,indent=2)
