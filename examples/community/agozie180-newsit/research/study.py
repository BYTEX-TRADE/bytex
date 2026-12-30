from pathlib import Path
import csv,json,math,bisect,statistics,itertools,hashlib,collections
from datetime import datetime,timezone
import numpy as np
W=Path('.newsit-v3');P=Path('examples/community/agozie180-newsit');H=3600000
def ms(s):return int(datetime.fromisoformat(s.replace('Z','+00:00')).timestamp()*1000)
def iso(x):return datetime.fromtimestamp(x/1000,timezone.utc).isoformat().replace('+00:00','Z')
def read(p):return list(csv.DictReader(p.open()))
def write(p,rows):
 if not rows:return
 with p.open('w') as f:z=csv.DictWriter(f,list(rows[0]),lineterminator='\n');z.writeheader();z.writerows(rows)
OBS=(1,2,4,24);HOLD=(1,2,4,24,168,720);MODES=('follow','fade','long-follow','short-follow','trend-follow')
PARAMS=list(itertools.product(OBS,HOLD,MODES));assert len(PARAMS)==120
EVENTS=json.loads((P/'events-v2.json').read_text())['events']
class Market:
 def __init__(self,symbol):
  self.symbol=symbol; self.rows={int(r['end_ms']):{k:float(r[k]) for k in ['open','high','low','close','volume']} for r in read(W/f'{symbol}_candles.csv')}
  self.funding=[(int(r['effective_ms']),float(r['rate']),float(r['oracle_price'])) for r in read(W/f'{symbol}_historicalFunding.csv')]
  self.times=[r[0] for r in self.funding]
  self.start=min(self.rows);self.end=max(self.rows);self.assert_coverage()
 def assert_coverage(self):
  assert self.times==sorted(set(self.times))
  assert all(r['close']>0 and 0<r['low']<=min(r['open'],r['close'])<=max(r['open'],r['close'])<=r['high'] and r['volume']>0 for r in self.rows.values())
 def signal(self,t,obs,mode):
  anchor=t//H*H;end=((t+H-1)//H+obs)*H
  required=range(anchor-168*H,end+H,H)
  if any(x not in self.rows for x in required):return end,0,'incomplete-past'
  p=lambda q:self.rows[q]['close']
  move=math.log(p(end)/p(anchor));sigma=statistics.stdev(math.log(p(x)/p(x-H)) for x in range(anchor-23*H,anchor+H,H))
  z=move/(sigma*math.sqrt((end-anchor)/H)) if sigma else 0
  if mode=='always-long':return end,1,'beta-control'
  if abs(z)<.5:return end,0,'weak-shock'
  s=1 if move>0 else -1
  if mode=='fade':s=-s
  if mode=='long-follow' and s<0:return end,0,'long-filter'
  if mode=='short-follow' and s>0:return end,0,'short-filter'
  if mode=='trend-follow' and s*(p(anchor)/p(anchor-168*H)-1)<=0:return end,0,'trend-filter'
  return end,s,'signal'
 def replay(self,year,group,params,friction,record=False):
  obs,hold,mode=params; start=ms(f'{year}-01-01T00:00:00Z');end=min(ms(f'{year+1}-01-01T00:00:00Z'),self.end)
  cash=10000.;peak=cash;maxdd=0.;busy=-1;decs=[];trades=[]
  ev=sorted((e for e in EVENTS if e['group']==group and e['sample_year']==year),key=lambda e:ms(e['timestamp']))
  for e in ev:
   t=ms(e['timestamp']);decision,s,why=self.signal(t,obs,mode);a=decision+H;b=a+hold*H
   def journal(r,side=s):decs.append(dict(event=e['id'],release_utc=iso(t),decision_utc=iso(decision),direction=side,status=r))
   if a<start or b>end:journal('outside-eval-period');continue
   if a<=busy:journal('overlapping');continue
   if not s:journal(why);continue
   if a not in self.rows:journal('missing-entry');continue
   q=math.floor(750/self.rows[decision]['close']*1000)/1000
   if q>self.rows[a]['volume']*.1:journal('entry-volume-insufficient');continue
   # Future gaps do not retract signal; record invalid trial.
   missing=sum(x not in self.rows for x in range(a,b+H,H))
   if missing or b not in self.rows:
    journal('invalid-observed-path');busy=b;continue
   if q>self.rows[b]['volume']*.1:journal('invalid-exit-liquidity');busy=b;continue
   lo=bisect.bisect_right(self.times,a);hi=bisect.bisect_right(self.times,b)
   fixes=self.funding[lo:hi]
   expected=set(range(a+H,b+H,H))
   # Effective times usually just AFTER their nominal hour. They count only if actual <= b;
   # raw oracle and timestamp exact; check coverage of all FULL interior hourly settlements,
   # and edge nominal hours when effective time is <= close.
   all_nominal={x[0]//H*H for x in self.funding[max(0,lo-2):min(len(self.funding),hi+2)]}
   needed={a+i*H for i in range(hold+1)}
   if not needed<=all_nominal:
    journal('invalid-funding-coverage');busy=b;continue
   p0,p1=self.rows[a]['close'],self.rows[b]['close']; f=-s*q*sum(r*px for _,r,px in fixes)
   gross=s*q*(p1-p0);fees=(p0+p1)*q*friction;net=gross+f-fees
   # Intrahour exposure and hourly close paths; marked cash drawdown uses known funding only.
   cumulative=0.; pointer=0
   for x in range(a,b+H,H):
    while pointer<len(fixes) and fixes[pointer][0]<=x:
     _,r,px=fixes[pointer];cumulative+=r*px;pointer+=1
    price=self.rows[x]['close'];ff=-s*q*cumulative
    mark=cash+s*q*(price-p0)+ff-q*p0*friction-(q*p1*friction if x==b else 0)
    peak=max(peak,mark);maxdd=max(maxdd,peak-mark)
    # Conservative intrabar worst bound using trade bar high/low (before-entry extremes excluded).
    if x>a:
     extreme=self.rows[x]['low'] if s>0 else self.rows[x]['high']
     if cash+s*q*(extreme-p0)+ff-q*p0*friction < q*p0*.05:raise ValueError('liquidation-risk')
   cash+=net;busy=b;journal('closed')
   trades.append(dict(event=e['id'],entry_utc=iso(a),exit_utc=iso(b),side=s,btc=q,entry=p0,exit=p1,funding=f,cost=fees,gross=gross,net=net,return_bps=10000*net/(q*p0),funding_events=len(fixes),cash=cash))
  invalid=sum(x['status'].startswith('invalid-') for x in decs)
  out=dict(year=year,group=group,observe=obs,hold=hold,mode=mode,friction_bps=friction*10000,events=len(ev),trades=len(trades),invalid=invalid,net=sum(x['net'] for x in trades),gross=sum(x['gross'] for x in trades),funding=sum(x['funding'] for x in trades),cost=sum(x['cost'] for x in trades),wins=sum(x['net']>0 for x in trades),max_marked_drawdown=maxdd,mean_bps=statistics.mean(x['return_bps'] for x in trades) if trades else 0)
  return (out,trades,decs) if record else out

def main():
 m=Market('BTC-USD');train=[];cache={}
 for y in (2024,2025):
  for p in PARAMS:
   for g in ('scheduled','control'):
    for f in (.00075,.0015):
     c=m.replay(y,g,p,f);train.append(c);cache[y,g,p,f]=c
  for o,h in itertools.product(OBS,HOLD):
   p=(o,h,'always-long');c=m.replay(y,'scheduled',p,.00075);train.append(c);cache[y,'scheduled',p,.00075]=c
  print('Completed research year',y,flush=True)
 write(W/'training-trials.csv',train)
 ranking=[]
 for p in PARAMS:
  why=[]; scores=[]
  for y in (2024,2025):
   base=cache[y,'scheduled',p,.00075];stress=cache[y,'scheduled',p,.0015];ctrl=cache[y,'control',p,.00075];beta=cache[y,'scheduled',(*p[:2],'always-long'),.00075]
   if any(x['invalid'] for x in (base,stress,ctrl,beta)):why.append(f'{y}:invalid-path')
   if base['trades']<10:why.append(f'{y}:too-few-trades')
   if min(base['net'],stress['net'])<=0:why.append(f'{y}:nonpositive')
   if base['net']<=ctrl['net']:why.append(f'{y}:matched-control')
   if base['net']<=beta['net']:why.append(f'{y}:long-beta')
   scores.append(stress['net']/max(stress['trades'],1))
  ranking.append(dict(observe=p[0],hold=p[1],mode=p[2],worst_stress_per_trade=min(scores),eligible=not why,reasons=';'.join(why)))
 ranking.sort(key=lambda r:(not r['eligible'],-r['worst_stress_per_trade'],r['observe'],r['hold'],r['mode']))
 write(W/'selection.csv',ranking);selected=next((r for r in ranking if r['eligible']),None)
 (W/'frozen-selection.json').write_text(json.dumps(dict(selected=selected,training_sha256=hashlib.sha256((W/'training-trials.csv').read_bytes()).hexdigest(),ranking_sha256=hashlib.sha256((W/'selection.csv').read_bytes()).hexdigest(),holdout_exposure='v2 earlier intraday results known; V3 long-horizon not examined'),indent=2)+'\n')
 print('SELECTION',selected,flush=True)
 # No fallback search on the held-out period.
 if selected:
  p=selected['observe'],selected['hold'],selected['mode'];summary=[]
  for y in (2024,2025,2026):
   for k,pp in [('chosen',p),('long-beta',(*p[:2],'always-long'))]:
    for g in ('scheduled','control'):
     for f in (.00075,.0015):
      sr,tr,dec=m.replay(y,g,pp,f,True);summary.append(sr);write(W/f'{y}-{k}-{g}-{f}-positions.csv',tr);write(W/f'{y}-{k}-{g}-{f}-decisions.csv',dec)
  write(W/'chosen-reports.csv',summary);print('HOLDOUT',list(x for x in summary if x['year']==2026 and x['group']=='scheduled' and x['mode']==p[2]),flush=True)
if __name__=='__main__':main()
