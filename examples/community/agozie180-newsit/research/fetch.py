from pathlib import Path
import concurrent.futures as F,urllib.request as U,urllib.parse as Q,urllib.error as E
from datetime import datetime,timedelta,timezone
import hashlib,json,time,csv,os
W=Path('.newsit-v3'); R=W/'raw';R.mkdir(exist_ok=True,parents=True);UTC=timezone.utc
BASE='https://indexer.dydx.trade/v4/'
S=datetime(2023,12,24,tzinfo=UTC);END=datetime(2026,12,30,tzinfo=UTC)
def dt(s):return datetime.fromisoformat(s.replace('Z','+00:00'))
def iso(t):return t.isoformat(timespec='milliseconds').replace('+00:00','Z')
def ms(t):return int(t.timestamp()*1000+.5)
def sha(b):return hashlib.sha256(b).hexdigest()
def blocks():
 a=S
 while a<END:
  b=min(END,(a.replace(day=28)+timedelta(days=4)).replace(day=1));yield a,b;a=b
def get(job):
 asset,kind,a,b=job
 arg=dict(limit=1000)
 if kind=='candles':
  endpoint='candles/perpetualMarkets/'+asset;arg.update(resolution='1HOUR',fromISO=iso(a),toISO=iso(b))
 else: endpoint='historicalFunding/'+asset;arg.update(effectiveBeforeOrAt=iso(b))
 url=BASE+endpoint+'?'+Q.urlencode(arg)
 p=R/f'{asset}_{kind}_{a:%Y%m%d}.json'
 if p.exists(): data=p.read_bytes()
 else:
  for attempt in range(5):
   try:
    with U.urlopen(U.Request(url,headers={'Accept':'application/json','User-Agent':'Newsit educational research/3.0'}),timeout=35) as fin:data=fin.read()
    json.loads(data)[kind];p.write_bytes(data);break
   except (E.URLError,TimeoutError,KeyError,ValueError) as exc:
    if attempt==4:raise RuntimeError((url,str(exc))) from exc
    time.sleep(2**attempt)
 rows=[];seen=set()
 for row in json.loads(data)[kind]:
  if row['ticker']!=asset:raise ValueError('market mismatch')
  t=dt(row['startedAt'] if kind=='candles' else row['effectiveAt'])
  if not a<=t<b:continue
  if t in seen:raise ValueError('duplicate source time')
  seen.add(t)
  if kind=='candles':
   if row['resolution']!='1HOUR':raise ValueError('wrong bar resolution')
   if int(row['trades'])>0 and float(row['baseTokenVolume'])>0:
    rows.append([ms(t+timedelta(hours=1)),*[row[x] for x in ['open','high','low','close','baseTokenVolume','trades']]])
  else:rows.append([ms(t),row['rate'],row['price'],row['effectiveAtHeight']])
 print(asset,kind,a.strftime('%Y-%m-%d'),len(rows),flush=True)
 return dict(asset=asset,kind=kind,start=iso(a),end=iso(b),count=len(rows),returned=len(seen),expected=int((b-a).total_seconds()/3600),url=url,file=str(p.relative_to(W)),sha256=sha(data)),rows
def main(asset):
 jobs=[(asset,k,a,b) for a,b in blocks() for k in ('candles','historicalFunding')]
 out={'candles':[],'historicalFunding':[]};records=[]
 with F.ThreadPoolExecutor(max_workers=5) as ex:
  for meta,rows in ex.map(get,jobs):records.append(meta);out[meta['kind']].extend(rows)
 for k,rows in out.items():
  rows.sort();assert len(rows)==len({r[0] for r in rows})
  p=W/f'{asset}_{k}.csv'
  with p.open('w') as f:
   writer=csv.writer(f,lineterminator='\n');writer.writerow(['end_ms','open','high','low','close','volume','trades'] if k=='candles' else ['effective_ms','rate','oracle_price','height']);writer.writerows(rows)
  print('OUTPUT',p,len(rows),sha(p.read_bytes()),flush=True)
 (W/f'{asset}_manifest.json').write_text(json.dumps(records,indent=2)+'\n')
if __name__=='__main__':
 import sys;main(sys.argv[1] if len(sys.argv)>1 else 'BTC-USD')
