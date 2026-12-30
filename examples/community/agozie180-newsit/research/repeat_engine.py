from run_engine import *
import hashlib
def economic(p):
 x=json.loads(p.read_text())
 for k in ('runStarted','runFinished','elapsedSeconds'):x.pop(k,None)
 return x
specs=[]
for n,p in configs():specs.append((n,p,W/'reports'))
from run_minute_engine import minute_configs
for n,p in minute_configs():specs.append((n,p,W/'minute-reports'))
def rep(a):
 n,p,f=a;out=W/'repeat'/f.name
 log(CLI+['--plugins',W/'plugins','backtest','--config',p,'--output',out],'repeat-'+n)
 x=economic(f/n/'result.json');y=economic(out/n/'result.json');assert x==y,n
 src=(f/n/'result.json').read_bytes();re=(out/n/'result.json').read_bytes()
 def dec(logfile):
  return [a.split('NEWSIT3',1)[1] for a in logfile.read_text().splitlines() if 'NEWSIT3' in a]
 assert dec(W/'logs'/f'{n}.log')==dec(W/'logs'/f'repeat-{n}.log')
 return n,hashlib.sha256(json.dumps(x,sort_keys=True).encode()).hexdigest(),hashlib.sha256(src).hexdigest(),hashlib.sha256(re).hexdigest()
with concurrent.futures.ThreadPoolExecutor(max_workers=2) as e:
 z=list(e.map(rep,specs))
with (W/'engine-repeat-hashes.csv').open('w') as f:
 w=csv.writer(f);w.writerow(['run','economic_sha256','first_sha256','repeat_sha256']);w.writerows(z)
print('PASS:',len(z),'genuine BYTEX configurations repeated; all economic fields and decision log payloads exactly equal.')
