from pathlib import Path
import json,csv,hashlib,urllib.request as U,urllib.parse as Q,time,concurrent.futures as F
from datetime import datetime,timedelta,timezone
from decimal import Decimal
W=Path('.newsit-v3');R=W/'minute-raw';R.mkdir(exist_ok=True,parents=True)
P=Path('examples/community/agozie180-newsit');H=3600000;M=60000
def ms(s):return int(datetime.fromisoformat(s.replace('Z','+00:00')).timestamp()*1000)
def iso(x):return datetime.fromtimestamp(x/1000,timezone.utc).isoformat(timespec='milliseconds').replace('+00:00','Z')
def sha(x):return hashlib.sha256(x).hexdigest()
e=json.loads((P/'events-v2.json').read_text())['events'];planned={}
for a in e:
 if a['group']!='scheduled':continue
 t=ms(a['timestamp']);ent=((t+H-1)//H+2)*H;ex=ent+24*H
 for role,z in [('entry',ent),('exit',ex)]:planned.setdefault(z,[]).append(a['id']+':'+role)
# All windows fixed before any minute payload is downloaded: starts at scheduled hour, through +17m for latency and fallback.
def one(kv):
 a,links=kv;end=a+17*M
 url='https://indexer.dydx.trade/v4/candles/perpetualMarkets/BTC-USD?'+Q.urlencode(dict(resolution='1MIN',fromISO=iso(a),toISO=iso(end),limit=100))
 p=R/f'{a}.json'
 if p.exists():raw=p.read_bytes()
 else:
  for attempt in range(5):
   try:
    with U.urlopen(U.Request(url,headers={'Accept':'application/json','User-Agent':'Newsit market research 3.1'}),timeout=30) as f:raw=f.read()
    json.loads(raw)['candles'];p.write_bytes(raw);break
   except Exception:
    if attempt==4:raise
    time.sleep(2**attempt)
 rows={};seen=set();zero=0
 for q in json.loads(raw)['candles']:
  t=ms(q['startedAt'])
  if not a<=t<end:continue
  if q['ticker']!='BTC-USD' or q['resolution']!='1MIN' or t in seen:raise ValueError('bad market candle')
  seen.add(t);keys=['open','high','low','close','baseTokenVolume'];vals=[q[k] for k in keys];o,h,l,c,v=map(Decimal,vals)
  assert 0<l<=min(o,c)<=max(o,c)<=h and v>=0
  if int(q['trades'])<=0 or not v:zero+=1;continue
  rows[t+M]=vals
 return dict(hour=iso(a),ids=links,source=url,observed=len(seen),usable=len(rows),zero_trade=zero,expected=17,missing=17-len(seen),sha256=sha(raw),file=str(p.relative_to(W))),rows
def main():
 manifest=[];out={}
 with F.ThreadPoolExecutor(max_workers=5) as ex:
  for meta,rows in ex.map(one,sorted(planned.items())):
   manifest.append(meta)
   for t,q in rows.items():
    if t in out:assert out[t]==q
    out[t]=q
   print(meta['hour'],meta['usable'],flush=True)
 with (W/'execution-minutes.csv').open('w') as f:
  wr=csv.writer(f,lineterminator='\n');wr.writerow(['timestamp','open','high','low','close','volume']);wr.writerows([t,*q] for t,q in sorted(out.items()))
 (W/'minute-manifest.json').write_text(json.dumps(manifest,indent=2)+'\n')
 print('WINDOWS',len(manifest),'EVENT LINKS',sum(len(a) for a in planned.values()),'MARKET BARS',len(out),'SHA',sha((W/'execution-minutes.csv').read_bytes()),flush=True)
if __name__=='__main__':main()
