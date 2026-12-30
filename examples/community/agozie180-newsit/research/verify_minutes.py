"""Independent minute-path and settlement oracle; never used for candidate selection."""
from study import Market,EVENTS,H,W,ms,iso,read,write
from decimal import Decimal as D
import json,bisect,collections
M=60000
hours=Market('BTC-USD')
minbars={int(q['timestamp']):{k:D(q[k]) for k in ['open','high','low','close','volume']} for q in read(W/'execution-minutes.csv')}
fund={int(q['effective_ms']):q for q in read(W/'BTC-USD_historicalFunding.csv')};ft=sorted(fund)
def model(y,lag):
 start=ms(f'{y}-01-01T00:00:00Z');end=min(ms(f'{y+1}-01-01T00:00:00Z'),hours.end);out=[];dec=[];busy=-1
 for e in sorted((e for e in EVENTS if e['group']=='scheduled' and e['sample_year']==y),key=lambda q:ms(q['timestamp'])):
  d,s,why=hours.signal(ms(e['timestamp']),1,'short-follow');a=d+H+lag*M;b=a+24*H
  label=why
  if a<start or b+15*M>end:label='outside-eval-period'
  elif a<=busy:label='overlapping'
  elif s!=0:
   q=(D(750)/D(str(hours.rows[d]['close']))*1000).to_integral_value(rounding='ROUND_FLOOR')/1000
   if a not in minbars:label='missing-entry'
   elif q>minbars[a]['volume']*D('.1'):label='entry-volume-insufficient'
   else:
    exit=next((t for t in range(b,b+16*M,M) if t in minbars and minbars[t]['volume']*D('.1')>=q),None)
    if exit is None:label='invalid-exit'
    elif any(t not in hours.rows for t in range((a+H-1)//H*H,exit//H*H+H,H)):label='invalid-holding-path'
    else:
     busy=exit;label='submitted';out.append((e['id'],a,exit,q))
  dec.append(dict(event=e['id'],decision_utc=iso(d),entry_due=iso(a),planned_exit=iso(b),side=s,reason=label))
 return out,dec
allout=[]
for p in sorted((W/'minute-reports').glob('newsit-v3-*')):
 parts=p.name.split('-');y=int(parts[2]);fee=D(parts[3][4:]);lag=int(parts[4][6:])
 x=json.loads((p/'result.json').read_text(),parse_float=D);cur=x['currencies'][0]
 want,decs=model(y,lag);write(W/f'{y}-lat{lag}-execution-decisions.csv',decs)
 # Do not conceal invalid intervals; any invalid or open/faulted run isn't a valid result.
 if any(d['reason'].startswith('invalid-') for d in decs) or x['faultedStrategies'] or x['liquidations'] or x['trades']['openPositions']:
  print('BLOCKED invalid/unfinished run',p.name, x['faultedStrategies']);allout.append(dict(run=p.name,valid=False,positions=len(x['positions']),cash_change='invalid',gross='',commission='',funding='',late_exits='',missed_entry='',oracle_funding='',notes='incomplete verified minute execution'));continue
 fills=read(p/'fills.csv');pos=read(p/'positions.csv')
 assert len(pos)==len(want) and len(fills)==2*len(pos),(p.name,'trade count',len(pos),len(want))
 gross=D(0);fees=D(0);fn=D(0);oracle=D(0);late=0
 for p0,(e,a,b,q) in zip(pos,want):
  assert p0['EntrySide']=='Short' and p0['Side']=='Flat' and D(p0['Quantity'])==0 and q==D(p0['PeakQuantity'])
  assert a==ms(p0['TsOpened']) and b==ms(p0['TsClosed']),(p.name,'interval',e,a,b,p0)
  if b>a+24*H:late+=1
  px=(minbars[a]['close']+minbars[a]['low'])/2;px1=(minbars[b]['close']+minbars[b]['high'])/2
  assert D(p0['AvgPxOpen'])==px and D(p0['AvgPxClose'])==px1,(p.name,e,px,px1,p0)
  gross+=q*(px-px1)
  for f in [z for z in fills if ms(z['EventTime']) in (a,b)]:
   k=ms(f['EventTime']);price=D(f['LastPx']);qty=D(f['LastQty']);actual=D(f['Commission'].split()[0])
   assert qty==q and qty<=minbars[k]['volume']*D('.1')
   assert abs(actual-qty*price*fee/10000)<=D('.005001')
   fees+=actual
  actual={z['timestamp']//1000000:z for z in x['funding'] if a<z['timestamp']//1000000<=b}
  expected={z:fund[z] for z in ft[bisect.bisect_right(ft,a):bisect.bisect_right(ft,b)] if D(fund[z]['rate'])!=0}
  assert set(actual)==set(expected),(p.name,e,'settlements')
  for z,f in actual.items():
   rate=D(expected[z]['rate']);price=D(str(f['price']));qty=D(str(f['quantity']));usd=D(str(f['amount']))
   assert qty==-q and rate==D(str(f['rate']))
   assert abs(usd-q*rate*price)<=D('.005001')
   oracle+=q*rate*D(expected[z]['oracle_price']);fn+=usd
 net=D(cur['endingBalance'])-D(cur['startingBalance'])
 assert abs(net-(gross-fees+fn))<=D('.02')*len(pos)
 count=collections.Counter(d['reason'] for d in decs)
 # Raw decision logs checked vs independent statuses; all events with completed minute-entry clock.
 log=(W/'logs'/f'{p.name}.log').read_text().splitlines()
 l={a[0]:a[3] for l in log if 'NEWSIT3MIN ' in l for a in [l.split('NEWSIT3MIN ',1)[1].split(',')]}
 for d in decs:
  if d['event'] in l:assert d['reason']==l[d['event']],(p.name,d,l[d['event']])
  else:assert d['reason']=='outside-eval-period',(p.name,d,'missing log')
 allout.append(dict(run=p.name,valid=True,positions=len(pos),cash_change=net,gross=gross,commission=fees,funding=fn,late_exits=late,
                    missed_entry=count['missing-entry']+count['entry-volume-insufficient'],oracle_funding=oracle,notes=''))
 print('PASS',p.name,len(pos),'positions',net,'USD',count)
write(W/'minute-reconciliation.csv',allout)
