import json, math, random, statistics
# Deterministic synthetic hourly bars, regime-switching. Seed fixed.
rng=random.Random(20261220)
bars=[]; price=100000.0
for i in range(20000):
    regime=(i//2000)%4  # 0 trend up,1 chop,2 trend down,3 volatile chop
    drift=[0.00035,0.0,-0.0003,0.00005][regime]
    vol=[0.004,0.0025,0.0045,0.008][regime]
    ret=rng.gauss(drift,vol)
    o=price; c=price*math.exp(ret)
    h=max(o,c)*math.exp(abs(rng.gauss(0,vol/2))); l=min(o,c)*math.exp(-abs(rng.gauss(0,vol/2)))
    bars.append((o,h,l,c)); price=c

def ema_series(vals,p):
    k=2/(p+1); out=[None]*len(vals); e=None
    for i,v in enumerate(vals):
        e=v if e is None else v*k+e*(1-k)
        if i>=p-1: out[i]=e
    return out

def run(ema_p=8,don_p=30,stop=0.015,target=0.045,time_stop=120,fee=0.001,frac=0.25,start_bal=100000.0):
    closes=[b[3] for b in bars]; ema=ema_series(closes,ema_p)
    bal=start_bal; pos=None; trades=[]; equity=[]
    for i,b in enumerate(bars):
        o,h,l,c=b
        if pos:
            exit_px=None; reason=None
            if l<=pos['stop']: exit_px,reason=pos['stop'],'stop'
            elif h>=pos['target']: exit_px,reason=pos['target'],'target'
            elif i-pos['i']>=time_stop: exit_px,reason=c,'time'
            if exit_px:
                pnl=pos['qty']*(exit_px-pos['entry'])-fee*pos['qty']*(pos['entry']+exit_px)
                bal+=pnl; trades.append({**pos,'exit_i':i,'exit':exit_px,'reason':reason,'pnl':pnl}); pos=None
        if not pos and i>=don_p+1 and ema[i] and ema[i-1]:
            window=bars[i-don_p:i]  # exclude current
            mid=(max(x[1] for x in window)+min(x[2] for x in window))/2
            window_prev=bars[i-don_p-1:i-1]
            mid_prev=(max(x[1] for x in window_prev)+min(x[2] for x in window_prev))/2
            if ema[i-1]<=mid_prev and ema[i]>mid:
                qty=bal*frac/c
                pos={'i':i,'entry':c,'qty':qty,'stop':c*(1-stop),'target':c*(1+target)}
        equity.append(bal+(pos['qty']*(c-pos['entry']) if pos else 0))
    if pos:
        pnl=pos['qty']*(bars[-1][3]-pos['entry'])-fee*pos['qty']*(pos['entry']+bars[-1][3])
        bal+=pnl; trades.append({**pos,'exit_i':len(bars)-1,'exit':bars[-1][3],'reason':'end','pnl':pnl})
    peak=-1e18; maxdd=0
    for e in equity:
        peak=max(peak,e); maxdd=max(maxdd,peak-e)
    wins=[t for t in trades if t['pnl']>0]; losses=[t for t in trades if t['pnl']<=0]
    # per 2000-bar regime blocks by entry
    blocks=[]
    for s in range(0,20000,2000):
        bt=[t for t in trades if s<=t['i']<s+2000]
        blocks.append({'bars':f"{s}-{s+1999}",'regime':['trend-up','chop','trend-down','volatile-chop'][(s//2000)%4],
                       'trades':len(bt),'pnl':round(sum(t['pnl'] for t in bt),2)})
    return {'trades':len(trades),'wins':len(wins),'losses':len(losses),
            'win_rate_pct':round(100*len(wins)/len(trades),1) if trades else 0,
            'final_balance':round(bal,2),'pnl':round(bal-start_bal,2),
            'pnl_pct':round(100*(bal/start_bal-1),2),'max_drawdown':round(maxdd,2),
            'profit_factor':round(sum(t['pnl'] for t in wins)/abs(sum(t['pnl'] for t in losses)),2) if losses and sum(t['pnl'] for t in losses)!=0 else None,
            'exit_reasons':{r:sum(1 for t in trades if t['reason']==r) for r in ['stop','target','time','end']},
            'blocks':blocks}
if __name__=='__main__':
    print(json.dumps({'base':run(),'ema6':run(ema_p=6),'ema12':run(ema_p=12),'don20':run(don_p=20),'don40':run(don_p=40)},indent=1))
