"""Post-selection robustness only. Never used to select/fine-tune the frozen rule."""
from study import *
from collections import Counter,defaultdict
R=json.loads((W/'frozen-selection.json').read_text())['selected'];assert R; p=(R['observe'],R['hold'],R['mode'])
class DiagnosticMarket(Market):
 def signal(self,t,obs,mode):
  a,s,w=super().signal(t,obs,'always-long' if mode=='always-short' else mode)
  return (a,-s,'short-beta' if s else w) if mode=='always-short' else (a,s,w)
def diag(m):
 out=[];paired=[];unc=[]
 for year in (2024,2025,2026):
  data={}
  for key,param in [('candidate',p),('always-short',(*p[:2],'always-short')),('always-long',(*p[:2],'always-long'))]:
   for group in ('scheduled','control'):
    s,t,d=m.replay(year,group,param,.00075,True);data[key,group]=s,t,d;out.append(s)
    if key=='always-short':
     write(W/f'{m.symbol}-{year}-{key}-{group}-positions.csv',t);write(W/f'{m.symbol}-{year}-{key}-{group}-decisions.csv',d)
  ds,ts,es=data['candidate','scheduled'];dc,tc,ec=data['candidate','control']
  ts={r['event']:r['net'] for r in ts};tc={r['event']:r['net'] for r in tc};es={r['event']:r for r in es};ec={r['event']:r for r in ec}
  for x in EVENTS:
   if x['group']!='control' or x['sample_year']!=year:continue
   e=x['paired_event'];c=x['id'];a,b=es[e],ec[c]
   # Complete eligibility from anchor through fixed exit, independent of direction.
   def complete(a):
    t=ms(a['release_utc']);dec=ms(a['decision_utc']);start=t//H*H-168*H;end=dec+(1+p[1])*H
    yend=ms(f'{year+1}-01-01T00:00:00Z')
    return end<=min(m.end,yend) and all(z in m.rows for z in range(start,end+H,H))
   paired.append(dict(year=year,event=e,control=c,event_status=a['status'],control_status=b['status'],complete_pair=complete(a) and complete(b),
                      candidate_net=ts.get(e,0.),control_net=tc.get(c,0.)))
  vals=list(ts.values());months=defaultdict(float)
  for e,v in ts.items():months[es[e]['release_utc'][:7]]+=v
  blocks=np.array([months.get(f'{year}-{k:02}',0.) for k in range(1,13)])
  rng=np.random.default_rng(2701);samples=blocks[rng.integers(0,12,(10000,12))].sum(axis=1)
  unc.append(dict(year=year,trades=len(vals),monthly_block_percentile_low=float(np.percentile(samples,2.5)),monthly_block_percentile_high=float(np.percentile(samples,97.5)),
                  best_trade=max(vals,default=0),worst_trade=min(vals,default=0),net_minus_best=sum(vals)-max(vals,default=0),net=sum(vals)))
 write(W/f'{m.symbol}-post-selection-controls.csv',out);write(W/f'{m.symbol}-matched-complete-pairs.csv',paired);write(W/f'{m.symbol}-uncertainty.csv',unc)
 print(m.symbol,json.dumps(unc,indent=2))
if __name__=='__main__':
 import sys;diag(DiagnosticMarket(sys.argv[1] if len(sys.argv)>1 else 'BTC-USD'))
