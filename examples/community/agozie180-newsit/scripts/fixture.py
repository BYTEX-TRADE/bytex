"""Deterministic fabricated market, testing capability only, never a historical return."""
from pathlib import Path
from datetime import datetime,timedelta,timezone
from decimal import Decimal as D
import csv,json,hashlib
P=Path(__file__).resolve().parents[1]
W=Path('.newsit-community');H=3600000;M=60000
def ms(s):return int(datetime.fromisoformat(s.replace('Z','+00:00')).timestamp()*1000)
def iso(t):return datetime.fromtimestamp(t/1000,timezone.utc).isoformat().replace('+00:00','Z')
def sha(x):return hashlib.sha256(x.read_bytes()).hexdigest()
def write(path,columns,rows):
 with path.open('w',newline='') as f:w=csv.writer(f,lineterminator='\n');w.writerow(columns);w.writerows(rows)
def generate(root=W):
 root.mkdir(parents=True,exist_ok=True)
 # Every day/time is illustrative; no actual publications or market observations.
 start=ms('2020-01-01T00:00:00Z');end=ms('2020-01-23T00:00:00Z')
 cases=[('FIX-01-short', '2020-01-09T12:00:00Z','short',9700,9500),('FIX-02-overlap','2020-01-09T18:00:00Z','overlap',9700,9500),
        ('FIX-03-upward','2020-01-12T12:00:00Z','upward',10300,10300),('FIX-04-thin','2020-01-14T12:00:00Z','thin',9700,9500),
        ('FIX-05-no-entry','2020-01-16T12:00:00Z','missing',9700,9500),('FIX-06-delayed-exit','2020-01-18T12:00:00Z','delayed',9700,9600),
        ('FIX-07-adverse','2020-01-20T12:00:00Z','adverse',9700,9900)]
 close={t:D(10000+(5 if (t//H)%2 else -5)) for t in range(start,end+H,H)};minutes={}
 def minute(t,price,vol='5'):
  p=D(price);minutes[t]=(p,p+D(2),p-D(2),p,D(vol))
 for name,stamp,case,ep,xp in cases:
  t=ms(stamp);close[t+H]=D(ep);close[t+2*H]=D(ep)
  ent=t+2*H+M;out=ent+24*H
  if case=='missing':minute(ent+M,ep)
  else:minute(ent,ep,'0.02' if case=='thin' else '5')
  if case=='delayed':minute(out,xp,'0.02');minute(out+M,xp)
  elif case not in ('overlap','upward','thin','missing'):minute(out,xp)
 hour=[]
 for t,c in sorted(close.items()):
  op=close.get(t-H,c);lo=min(op,c)-D(10);hi=max(op,c)+D(10)
  for z,bar in minutes.items():
   if t-H<z<=t:hi=max(hi,bar[1]);lo=min(lo,bar[2])
  hour.append((t,op,hi,lo,c,D(250)))
 minute_rows=[(t,*b) for t,b in sorted(minutes.items())]
 funding=[(t+1000,'0.00001',str(close[t]),i+1) for i,t in enumerate(sorted(close)) if t<end]
 names=['timestamp','open','high','low','close','volume']
 write(root/'fixture-hour.csv',names,hour);write(root/'fixture-minute.csv',names,minute_rows);write(root/'fixture-funding.csv',['effective_ms','rate','oracle_price','height'],funding)
 data=dict(kind='deterministic synthetic test only',generator='scripts/fixture.py',seed=42,formula='Alternating ±5 around USD 10000, explicit illustrative impulses and minute execution windows',hourly=len(hour),minute=len(minute_rows),funding=len(funding),files={p.name:sha(p) for p in (root/'fixture-hour.csv',root/'fixture-minute.csv',root/'fixture-funding.csv')})
 (root/'fixture-input.json').write_text(json.dumps(data,indent=2)+'\n')
 return (start,end,[(name,ms(stamp)) for name,stamp,*_ in cases],data)
if __name__=='__main__':
 s,e,ev,data=generate();print(json.dumps(data,indent=2))
