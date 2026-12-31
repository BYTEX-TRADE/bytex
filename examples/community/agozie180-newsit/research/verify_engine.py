from pathlib import Path
from decimal import Decimal as D
import json,csv,datetime as dt,hashlib,collections,bisect
W=Path('.newsit-v3');h=lambda p:hashlib.sha256(p.read_bytes()).hexdigest()
def rows(p):return list(csv.DictReader(p.open()))
def ms(s):return int(dt.datetime.fromisoformat(s.replace('Z','+00:00')).timestamp()*1000+.5)
bars={int(q['end_ms']):q for q in rows(W/'BTC-USD_candles.csv')};rates={int(q['effective_ms']):q for q in rows(W/'BTC-USD_historicalFunding.csv')};times=sorted(rates)
out=[]
for p in sorted((W/'reports').glob('newsit-v3-*')):
 parts=p.name.split('-');year=int(parts[2]);bps=D(parts[3][4:]);f=bps/10000
 expect=rows(W/f'{year}-chosen-scheduled-{float(f)}-positions.csv')
 r=json.loads((p/'result.json').read_text(),parse_float=D); cur=r['currencies'][0]
 assert not r['faultedStrategies'] and not r['liquidations'] and not r['trades']['openPositions']
 pos=rows(p/'positions.csv');fills=rows(p/'fills.csv');assert len(pos)==len(expect) and len(fills)==2*len(pos)
 # Source simulator chooses adverse half-wick when touch=close.
 oracle_total=D(0);engine_fee=D(0);engine_funding=D(0);gross_actual=D(0);close_gross=D(0)
 for p0,e in zip(pos,expect):
  assert p0['EntrySide']=='Short' and p0['Side']=='Flat' and D(p0['Quantity'])==0
  a,b=ms(p0['TsOpened']),ms(p0['TsClosed']);q=D(p0['PeakQuantity'])
  assert a==ms(e['entry_utc']) and b==ms(e['exit_utc']) and b-a==24*3600000 and q==D(e['btc'])
  ps=D(p0['AvgPxOpen']);pb=D(p0['AvgPxClose']);pa,pb0=D(bars[a]['close']),D(bars[b]['close'])
  assert ps==(pa+D(bars[a]['low']))/2 and pb==(pb0+D(bars[b]['high']))/2,(p.name,p0)
  gross_actual+=q*(ps-pb);close_gross+=q*(pa-pb0)
  these=[x for x in fills if ms(x['EventTime']) in (a,b)]
  assert len(these)==2 and these[0]['Side']=='Sell' and these[1]['Side']=='Buy'
  for x in these:
   size=D(x['LastQty']);price=D(x['LastPx']);fee=D(x['Commission'].split()[0])
   assert size==q and abs(fee-size*price*f)<=D('.005001')
   engine_fee+=fee
  every={m:rates[m] for m in times[bisect.bisect_right(times,a):bisect.bisect_right(times,b)] if D(rates[m]['rate'])!=0}
  pays={z['timestamp']//1000000:z for z in r['funding'] if a<z['timestamp']//1000000<=b}
  assert set(pays)==set(every),(p.name,a,len(pays),len(every),set(pays)^set(every))
  for m,z in pays.items():
   src=every[m];rate=D(src['rate']);price=D(str(z['price']));payment=D(str(z['amount']));quantity=D(str(z['quantity']))
   assert rate==D(str(z['rate'])) and quantity==-q
   assert price==D(bars[m//3600000*3600000]['close'])
   assert abs(payment-q*rate*price)<=D('.005001')
   engine_funding+=payment;oracle_total+=q*rate*D(src['oracle_price'])
 net=D(cur['endingBalance'])-D(cur['startingBalance'])
 # Gross price quantities are exact; each realized round can produce <= 0.01 aggregate per position.
 assert abs(net-(gross_actual-engine_fee+engine_funding))<=D('.02')*len(pos),(p.name,net,gross_actual-engine_fee+engine_funding)
 out.append(dict(run=p.name,positions=len(pos),fills=len(fills),funding_records=len(r['funding']),cash_change=net,actual_price_gross=gross_actual,ideal_close_gross=close_gross,adverse_wick_cost=close_gross-gross_actual,commissions=engine_fee,engine_funding=engine_funding,independent_oracle_funding=oracle_total,engine_rounding_residual=net-(gross_actual-engine_fee+engine_funding)))
with (W/'engine-reconciliation.csv').open('w') as f:z=csv.DictWriter(f,list(out[0]),lineterminator='\n');z.writeheader();z.writerows(out)
print('PASS all',len(out),'runs checked: event/time/side/qty matches independent study, exact adverse half-wick fills, all funding timestamps/rates and last-trade prices, commission arithmetic, net cash reconciliation, all flat.')
for x in out:print(x)
