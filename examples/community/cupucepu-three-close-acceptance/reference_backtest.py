"""Independent reference simulation of Three-Close Auction Acceptance rules.
NOT the Bytex engine. Long-only BTCUSDT 1h, Binance public klines.
Rules mirror strategy.json: close > prior 24-bar range high (excl. current)
for 3 consecutive bars, close above EMA200, RSI(14) < 75, enter next bar open, stop = range
high - 1.0*ATR(14), target 3R, breakeven trail after 1R (stop to entry),
time stop 72 bars, risk 0.5% equity capped 25% notional, fee 0.10%/side.
Intrabar: stop checked before target (conservative)."""
import json, urllib.request, urllib.parse, statistics, math, hashlib, datetime
BASE='https://data-api.binance.vision/api/v3/klines'
def fetch(start_ms,end_ms):
    rows=[]; cur=start_ms
    while cur<end_ms:
        q=urllib.parse.urlencode({'symbol':'BTCUSDT','interval':'1h','startTime':cur,'endTime':end_ms,'limit':1000})
        req=urllib.request.Request(BASE+'?'+q,headers={'User-Agent':'research'})
        d=json.load(urllib.request.urlopen(req,timeout=30))
        if not d: break
        rows+=d; cur=d[-1][0]+3600000
        if len(d)<1000: break
    return rows
start=int(datetime.datetime(2024,1,1,tzinfo=datetime.timezone.utc).timestamp()*1000)
end=int(datetime.datetime(2026,1,1,tzinfo=datetime.timezone.utc).timestamp()*1000)
raw=fetch(start,end-1)  # end exclusive: last bar is 2025-12-31 23:00 UTC
bars=[{'t':r[0],'o':float(r[1]),'h':float(r[2]),'l':float(r[3]),'c':float(r[4]),'v':float(r[5])} for r in raw]
print('bars',len(bars),datetime.datetime.fromtimestamp(bars[0]['t']/1000,datetime.timezone.utc),datetime.datetime.fromtimestamp(bars[-1]['t']/1000,datetime.timezone.utc))
json.dump(bars,open('/tmp/btcusdt_1h.json','w'))
# ATR14 Wilder, RSI14 Wilder
atr=[None]*len(bars); rsi=[None]*len(bars)
trs=[bars[0]['h']-bars[0]['l']]+[max(bars[i]['h']-bars[i]['l'],abs(bars[i]['h']-bars[i-1]['c']),abs(bars[i]['l']-bars[i-1]['c'])) for i in range(1,len(bars))]
a=sum(trs[1:15])/14; atr[14]=a
for i in range(15,len(bars)): a=(a*13+trs[i])/14; atr[i]=a
gains=[max(bars[i]['c']-bars[i-1]['c'],0) for i in range(1,len(bars))]; losses=[max(bars[i-1]['c']-bars[i]['c'],0) for i in range(1,len(bars))]
ag=sum(gains[:14])/14; al=sum(losses[:14])/14
def rs(ag,al): return 100 if al==0 else 100-100/(1+ag/al)
rsi[14]=rs(ag,al)
for i in range(15,len(bars)):
    ag=(ag*13+gains[i-1])/14; al=(al*13+losses[i-1])/14; rsi[i]=rs(ag,al)
ema200=[None]*len(bars); _k=2/201; _e=bars[0]['c']
for _i in range(len(bars)):
    _e=bars[_i]['c']*_k+_e*(1-_k); ema200[_i]=_e if _i>=200 else None
LOOK, HOLD, FEE, RISK, CAP = 24,3,0.001,0.005,0.25
equity=100000.0; peak=equity; maxdd=0.0; trades=[]; pos=None; consec=0
for i in range(LOOK, len(bars)-1):
    # manage position on bar i (entered at open of some bar <=i)
    if pos:
        b=bars[i]; exit_px=None; reason=None
        if b['l']<=pos['stop']: exit_px=min(pos['stop'],b['o']); reason='stop'
        elif b['h']>=pos['target']: exit_px=max(pos['target'],b['o']) if b['o']>pos['target'] else pos['target']; reason='target'
        elif i-pos['entry_i']>=72: exit_px=b['c']; reason='time'
        if exit_px is not None:
            pnl=pos['qty']*(exit_px-pos['entry'])-FEE*pos['qty']*(pos['entry']+exit_px)
            equity+=pnl; trades.append({**pos,'exit_i':i,'exit':exit_px,'reason':reason,'pnl':pnl,'equity':equity}); pos=None
        elif b['h']>=pos['entry']+pos['r'] and pos['stop']<pos['entry']:
            pos['stop']=pos['entry']  # breakeven after 1R, effective next bar
    peak=max(peak,equity); maxdd=max(maxdd,peak-equity)
    if pos: 
        consec=0; continue
    rng_high=max(x['h'] for x in bars[i-LOOK:i])  # prior 48 excl current? range excl current uses last 48 completed incl? approx prior window
    # NOTE document level.range excludeCurrent: last N completed bars before current.
    if bars[i]['c']>rng_high: consec+=1
    else: consec=0
    if consec>=HOLD and rsi[i] is not None and rsi[i]<75 and atr[i] and ema200[i] and bars[i]['c']>ema200[i]:
        entry=bars[i+1]['o']; stop=rng_high-1.0*atr[i]; r=entry-stop
        if r<=0: continue
        qty=min(equity*RISK/r, equity*CAP/entry)
        pos={'entry_i':i+1,'entry':entry,'stop':stop,'target':entry+3*r,'r':r,'qty':qty,'range_high':rng_high,'rsi':rsi[i]}
        consec=0
wins=[t for t in trades if t['pnl']>0]; losses_t=[t for t in trades if t['pnl']<=0]
res={'data':'Binance BTCUSDT 1h 2024-01-01..2025-12-31 UTC','bars':len(bars),'startingEquityUSDT':100000,'endingEquityUSDT':round(equity,2),'netPnlUSDT':round(equity-100000,2),'returnPct':round((equity/100000-1)*100,3),'trades':len(trades),'wins':len(wins),'winRatePct':round(len(wins)/len(trades)*100,2) if trades else None,'maxDrawdownUSDT':round(maxdd,2),'maxDrawdownPctOfPeak':round(maxdd/peak*100,3),'profitFactor':round(sum(t['pnl'] for t in wins)/abs(sum(t['pnl'] for t in losses_t)),3) if losses_t and sum(t['pnl'] for t in losses_t)!=0 else None,'exitReasons':{r:sum(1 for t in trades if t['reason']==r) for r in ['stop','target','time']},'openPositionAtEnd':pos is not None,'feePerSide':FEE}
print(json.dumps(res,indent=2))
json.dump({'summary':res,'trades':trades},open('/tmp/bytex_ref_result.json','w'),indent=2)
