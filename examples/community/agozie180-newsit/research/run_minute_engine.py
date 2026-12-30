from run_engine import *
import sys
MIN='bx-candle:v2/SIM/BTCUSD-PERP/minute/1/last/provider'
def prepare():
 shutil.copy(P/'Strategy/bin/Release/net10.0/NewsitV3.dll',W/'plugins/NewsitV3.dll')
 log(CLI+['catalog','import-csv','--path',CAT,'--file',W/'execution-minutes.csv','--kind','bars','--instrument',MK,'--candle-series',MIN,'--timestamp-format','unix_ms'],'v3-minute-bars')
 log(CLI+['catalog','check','--path',CAT],'v3-minute-catalog-check')
def minute_configs():
 out=[]
 for base,p in configs():
  cfg=json.loads(p.read_text())
  for latency in (1,2):
   c=json.loads(json.dumps(cfg));name=base+f'-minute{latency}';c['engine']['runId']=name
   c['data'].append({'catalogPath':str(CAT),'dataKind':'bars','candleSeries':MIN})
   pay=c['strategies'][0]['payload']
   for k in ('observation','holding','mode'):del pay[k]
   pay.update(executionSeries=MIN,latencyMinutes=latency)
   c['strategies'][0]['name']='NewsitV3.MinuteExecutionStrategy'
   c['outputDirectory']=str(W/'minute-reports');p0=W/'configs'/f'{name}.json';dump(p0,c);out.append((name,p0))
 return out
def run_min(x):
 name,p=x;log(CLI+['--plugins',W/'plugins','backtest','--config',p,'--output',W/'minute-reports'],name);print('CLI COMPLETED',name,flush=True)
if __name__=='__main__':
 if 'prepare' in sys.argv:prepare()
 if 'run' in sys.argv:
  with concurrent.futures.ThreadPoolExecutor(max_workers=2) as e:list(e.map(run_min,minute_configs()))
