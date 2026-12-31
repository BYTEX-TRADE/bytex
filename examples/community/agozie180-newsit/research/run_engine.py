"""Reproduce frozen Newsit candidate in actual BYTEX simulator."""
from pathlib import Path
import csv,json,os,subprocess,shutil,concurrent.futures
from datetime import datetime,timedelta,timezone
W=Path('.newsit-v3');P=Path('examples/community/agozie180-newsit');OLD=Path('examples/community/agozie180-newsit')
D=os.getenv('DOTNET','dotnet');CLI=[D,'src/Bytex.Cli/bin/Release/net10.0/bytex.dll']
MK='bx-market:v2/SIM/BTCUSD-PERP';SER='bx-candle:v2/SIM/BTCUSD-PERP/hour/1/last/provider';CAT=W/'catalog-btc'
def ms(s):return int(datetime.fromisoformat(s.replace('Z','+00:00')).timestamp()*1000)
def iso(m):return datetime.fromtimestamp(m/1000,timezone.utc).isoformat().replace('+00:00','Z')
def log(cmd,name):
 p=W/'logs'/f'{name}.log';p.parent.mkdir(exist_ok=True)
 with p.open('w') as f:r=subprocess.run([str(x) for x in cmd],stdout=f,stderr=subprocess.STDOUT)
 if r.returncode:raise RuntimeError(p.read_text()[-2000:])
def dump(p,x):p.parent.mkdir(exist_ok=True,parents=True);p.write_text(json.dumps(x,indent=2)+'\n')
def prepare():
 (W/'plugins').mkdir(exist_ok=True)
 shutil.copy(P/'Strategy/bin/Release/net10.0/NewsitV3.dll',W/'plugins/NewsitV3.dll')
 if CAT.exists():raise RuntimeError('Use fresh catalog to avoid duplicate data')
 instrument=json.loads((OLD/'instrument.json').read_text());dump(W/'instrument.json',instrument)
 log(CLI+['catalog','add-instrument','--path',CAT,'--file',W/'instrument.json'],'v3-instrument')
 log(CLI+['catalog','import-csv','--path',CAT,'--file',W/'BTC-USD_candles.csv','--kind','bars','--instrument',MK,'--candle-series',SER,'--timestamp-format','unix_ms','--columns','timestamp=end_ms'],'v3-bars')
 log([D,P/'FundingImport/bin/Release/net10.0/FundingImport.dll',CAT,W/'BTC-USD_historicalFunding.csv',MK],'v3-funding')
 log(CLI+['catalog','check','--path',CAT],'v3-catalog-check')
def configs():
 ev=json.loads((OLD/'events-v2.json').read_text())['events'];x=json.loads((W/'frozen-selection.json').read_text())['selected']
 dates=[int(r['end_ms']) for r in csv.DictReader((W/'BTC-USD_candles.csv').open())]
 outputs=[]
 for year in (2024,2025,2026):
  start=ms(f'{year}-01-01T00:00:00Z');end=min(ms(f'{year+1}-01-01T00:00:00Z'),max(dates))
  for fee in (7.5,15):
   name=f'newsit-v3-{year}-cost{fee:g}';cfg=json.loads((OLD/'backtest.json').read_text());cfg['engine']['runId']=name;cfg['venues'][0]['feeModel']['rate']=fee/10000;cfg['venues'][0]['probSlippage']=0
   # Fees include modeled spread/slippage; avoid double charging additional adverse tick.
   cfg['data']=[{'catalogPath':str(CAT),'dataKind':'bars','candleSeries':SER},{'catalogPath':str(CAT),'dataKind':'funding','marketKey':MK}]
   payload={'strategyId':'NewsitV3-001','marketKey':MK,'candleSeries':SER,'observation':x['observe'],'holding':x['hold'],'mode':x['mode'],
            'evalStart':start,'evalEnd':end,'events':[{'id':e['id'],'releaseMs':ms(e['timestamp'])} for e in ev if e['group']=='scheduled' and e['sample_year']==year]}
   cfg['strategies']=[{'providerId':'bytex.importable','name':'NewsitV3.Strategy','payload':payload}]
   cfg['start']=iso(start-168*3600000);cfg['end']=iso(end);cfg['outputDirectory']=str(W/'reports')
   p=W/'configs'/f'{name}.json';dump(p,cfg);outputs.append((name,p))
 return outputs
def run(x):
 name,p=x;log(CLI+['--plugins',W/'plugins','backtest','--config',p,'--output',W/'reports'],name);print('PASS',name,flush=True)
if __name__=='__main__':
 import sys
 if 'prepare' in sys.argv:prepare()
 if 'run' in sys.argv:
  with concurrent.futures.ThreadPoolExecutor(max_workers=2) as e:list(e.map(run,configs()))
