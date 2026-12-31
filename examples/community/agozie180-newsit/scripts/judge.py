"""Prepare, run and verify the Newsit community example. All trades are simulated."""
from pathlib import Path
from decimal import Decimal as D
import argparse,csv,hashlib,json,os,shutil,subprocess
from fixture import generate,ms,iso,H,M
P=Path('examples/community/agozie180-newsit');W=Path('.newsit-community')
DOT=os.environ.get('DOTNET','dotnet');CLI=[DOT,'src/Bytex.Cli/bin/Release/net10.0/bytex.dll']
MARKET='bx-market:v2/SIM/BTCUSD-PERP';CANDLE='bx-candle:v2/SIM/BTCUSD-PERP'
def run(cmd,label):
 path=W/'logs'/f'{label}.log';path.parent.mkdir(parents=True,exist_ok=True)
 with path.open('w',encoding='utf-8') as f:r=subprocess.run([str(x) for x in cmd],stdout=f,stderr=subprocess.STDOUT)
 if r.returncode:raise RuntimeError(path.read_text(errors='replace')[-3000:])
def build():
 for part,proj in [('engine','src/Bytex.Cli/Bytex.Cli.csproj'),('checks',P/'Checks/Checks.csproj'),('funding',P/'FundingImport/FundingImport.csproj')]:
  run([DOT,'build','-m:1','-c','Release',proj],'build-'+part)
 run([DOT,P/'Checks/bin/Release/net10.0/Checks.dll'],'unit-checks')
 d=W/'plugins';d.mkdir(exist_ok=True,parents=True);shutil.copy2(P/'Strategy/bin/Release/net10.0/NewsitV3.dll',d/'NewsitV3.dll')
def prepare():
 s,e,ev,data=generate()
 assert data==json.loads((P/'evidence/fixture-input.json').read_text()),'Generated fixture hash changed'
 cat=W/'catalog-fixture'
 if cat.exists():
  marker=W/'catalog-fixture.sha256'
  want=hashlib.sha256((W/'fixture-input.json').read_bytes()).hexdigest()
  if not marker.exists() or marker.read_text().strip()!=want:raise ValueError('Existing catalog differs or is incomplete; use a fresh working directory.')
  run(CLI+['catalog','check','--path',cat],'catalog-recheck');return
 run(CLI+['catalog','add-instrument','--path',cat,'--file',P/'instrument.json'],'instrument')
 for period in ('hour','minute'):
  series=f'{CANDLE}/{period}/1/last/provider'
  run(CLI+['catalog','import-csv','--path',cat,'--file',W/f'fixture-{period}.csv','--kind','bars','--instrument',MARKET,'--candle-series',series,'--timestamp-format','unix_ms'],'import-'+period)
 run([DOT,P/'FundingImport/bin/Release/net10.0/FundingImport.dll',cat,W/'fixture-funding.csv',MARKET],'import-funding')
 run(CLI+['catalog','check','--path',cat],'catalog-check')
 (W/'catalog-fixture.sha256').write_text(hashlib.sha256((W/'fixture-input.json').read_bytes()).hexdigest()+'\n')
def replay(dest):
 name='newsit-synthetic-fixture'
 run(CLI+['--plugins',W/'plugins','backtest','--config',P/'backtest.json','--output',dest],f'backtest-{dest.name}')
 return dest/name
def verify(report,destname):
 x=json.loads((report/'result.json').read_text(),parse_float=D)
 assert not x['faultedStrategies'] and not x['liquidations'] and x['trades']['openPositions']==0
 expected={'FIX-01-short':'submitted','FIX-02-overlap':'overlapping','FIX-03-upward':'short-filter','FIX-04-thin':'entry-volume-insufficient','FIX-05-no-entry':'missing-entry','FIX-06-delayed-exit':'submitted','FIX-07-adverse':'submitted'}
 log=(W/'logs'/f'backtest-{destname}.log').read_text().splitlines();dec={}
 for l in log:
  if 'NEWSIT3MIN ' in l:
   q=l.split('NEWSIT3MIN ',1)[1].split(',');assert q[0] not in dec;dec[q[0]]=q[3]
 assert dec==expected,(dec,expected)
 assert len(x['positions'])==3 and len(x['fills'])==6 and x['funding']
 ev={q['id']:q['releaseMs'] for q in json.loads((P/'backtest.json').read_text())['strategies'][0]['payload']['events']}
 intervals=[(ev[key]+2*H+M,ev[key]+26*H+M+(M if key=='FIX-06-delayed-exit' else 0)) for key in ('FIX-01-short','FIX-06-delayed-exit','FIX-07-adverse')]
 bars={int(q['timestamp']):q for q in csv.DictReader((W/'fixture-minute.csv').open())}
 for pos,(a,b) in zip(x['positions'],intervals):
  assert pos['entrySide']=='short' and pos['side']=='flat' and pos['tsOpened']//1000000==a and pos['tsClosed']//1000000==b
  assert D(pos['avgPxOpen'])==(D(bars[a]['close'])+D(bars[a]['low']))/2
  assert D(pos['avgPxClose'])==(D(bars[b]['close'])+D(bars[b]['high']))/2
 for f in x['fills']:
  t=f['eventTime']//1000000;assert t in bars and D(f['lastQty'])<=D(bars[t]['volume'])*D('.1')
 for f in x['funding']:
  assert any(a<f['timestamp']//1000000<=b for a,b in intervals)
 return x,dec
def economic(x):return {k:v for k,v in x.items() if k not in ('runStarted','runFinished','elapsedSeconds')}
def main():
 p=argparse.ArgumentParser(description='Offline paper simulation; run in BYTEX checkout root.')
 p.add_argument('action',choices=('build','prepare','run','all'));p.add_argument('--record',action='store_true',help='Maintainer only: write canonical result from actual engine output.');a=p.parse_args()
 if not (Path('src/Bytex.Cli/Bytex.Cli.csproj').is_file() and (P/'Strategy/NewsitV3.csproj').is_file()):raise SystemExit('Run from BYTEX repository root with exact example directory installed.')
 if a.action in ('all','build'):build()
 if a.action in ('all','prepare'):prepare()
 if a.action in ('all','run'):
  d1=replay(W/'reports');x,dec=verify(d1,'reports');d2=replay(W/'repeat');y,dec2=verify(d2,'repeat')
  assert economic(x)==economic(y) and dec==dec2,'Economic rerun mismatch'
  if a.record:shutil.copyfile(d1/'result.json',P/'result.json')
  else:
   orig=json.loads((P/'result.json').read_text(),parse_float=D)
   assert economic(x)==economic(orig),'Reproduced result differs from committed fixture'
  c=x['currencies'][0];print('PASS: actual BYTEX synthetic fixture; 2 economic runs agree.')
  print('Positions',len(x['positions']),'fills',len(x['fills']),'funding receipts',len(x['funding']),'end USD',c['endingBalance'],'max drawdown USD',c['maxDrawdown'])
  print('Reports:',d1/'result.json',d1/'tearsheet.html')
  print('Decision checks:',dec)
  print('Synthetic prices only. Not historical trading profit.')
if __name__=='__main__':main()
