"""Long-only 15m execution, hourly setups and completed 4h trend, Bytex 1.0.1."""
import argparse
from calendar import timegm
from concurrent.futures import ThreadPoolExecutor
import csv
from datetime import datetime, timezone
from decimal import Decimal as D, ROUND_DOWN
import hashlib
import io
from itertools import product
import json
import random
import urllib.request
import zipfile
from pathlib import Path

from controls import brake
from research import import_market, read, reconcile, run, save
from study import ENTRY, DAY, MINUTE, URL, require

SAMPLES = {"dev": list(product(("BTC","ETH","SOL"), (2022,2023))),
           "test": list(product(("LINK","DOGE","DOT","AVAX"), (2024,2025)))}
PRECISION = dict(BTC=2, ETH=2, SOL=4, LINK=4, DOGE=6, DOT=4, AVAX=4,
                 BCH=3, TRX=6, XLM=6, SUI=5)
RULES = ("breakout", "pullback", "alignment")
ARMS = ("cap", "brake", "stress", "uncapped_target", "uncapped_stress")
Q = 15*MINUTE
H = 4*Q
HOLD = 192
RATE = D(".0012")


def boundary(year):
    return timegm((year,1,1,0,0,0))*1000


def iso(t):
    return datetime.fromtimestamp(t//1000, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def millis(s):
    return timegm(datetime.fromisoformat(s[:19]).timetuple())*1000


def candles(cache, asset, year, *, manifest="trend.sha256", months=12, first_month=1, daily=False):
    cache.mkdir(exist_ok=True, parents=True)
    hashes = {n:s for s,n in map(str.split, (ENTRY/manifest).read_text().splitlines())}
    step,label = (DAY,"1d") if daily else (Q,"15m")
    scale = 1000 if year>=2025 else 1
    prev = boundary(year)
    tick = D(1).scaleb(-PRECISION[asset])
    for m in range(first_month,months+1):
        name = f"{asset}USDT-{label}-{year}-{m:02}.zip"
        f = cache/name
        if not f.exists():
            url = URL.replace("/1m/",f"/{label}/").format(symbol=asset+"USDT")
            with urllib.request.urlopen(url+name, timeout=120) as r:
                data = r.read()
            require(hashlib.sha256(data).hexdigest()==hashes[name], name)
            f.write_bytes(data)
        require(hashlib.sha256(f.read_bytes()).hexdigest()==hashes[name],name)
        with zipfile.ZipFile(f) as z, z.open(f.stem+".csv") as stream:
            for row in csv.reader(io.TextIOWrapper(stream, encoding="ascii")):
                start,end = int(row[0]),int(row[6])
                # Zero-volume shortened candles on 2023-03-24 are gaps.
                if start%(step*scale)==0 and start<=end<start+step*scale-1 and D(row[5])==0:
                    continue
                require(start%(step*scale)==0 and end+1==start+step*scale, row)
                t = (end+1)//scale
                require(prev<t and iso(t-1000)[:7]==f"{year}-{m:02}", t)
                o,h,l,c,v = map(D,row[1:6])
                require(0<l<=min(o,c)<=max(o,c)<=h and v>=0 and
                        all(x%tick==0 for x in (o,h,l,c)),row)
                yield t,o,h,l,c,v
                prev = t
    limit = timegm((year,months+1,1,0,0,0))*1000 if months<12 else boundary(year+1)
    require(prev==limit, (asset,year,prev))


def signals(rows, year):
    """Independent scan on explicit end timestamps. Return delayed entries as indices."""
    eligible = {k:[] for k in ("clock",*RULES)}
    until = {k:0 for k in RULES}
    end = boundary(year+1)
    for i in range(287,len(rows)-1):
        t,_,_,_,close,_ = rows[i]
        if t%H or t+Q+48*H>=end or rows[i+1][0]!=t+Q:
            continue
        four = t//(4*H)*(4*H)
        j = i-(t-four)//Q
        if j<287 or rows[j-287][0]!=four-287*Q:
            continue
        eligible["clock"].append(i+1)
        def span(count):
            part = rows[i-3-count:i-3]
            return max(r[2] for r in part)-min(r[3] for r in part)
        def above(count):
            return close>max(r[2] for r in rows[i-3-count:i-3])
        four_closes = [r[4] for r in rows[j-272:j+1:16]]
        hourly = [r[4] for r in rows[i-48:i+1:4]]
        up = 2*sum(four_closes[-6:])>sum(four_closes[:-6])
        wide = span(192)
        matches = dict(
            breakout=wide>0 and 2*span(48)<=wide and above(96),
            pullback=up and 12*hourly[-2]<=sum(hourly[:-1]) and 12*close>sum(hourly[1:]),
            alignment=up and above(24) and close>rows[i-1][2])
        for k,ok in matches.items():
            if ok and t>until[k]:
                eligible[k].append(i+1)
                until[k] = t+Q+48*H
    return eligible


def mark(a,b,tick):
    return ((b-tick)*(1-RATE)-(a+tick)*(1+RATE))*10000/a


def prepare(folder, cache, asset, year):
    folder.mkdir(parents=True)
    rows = list(candles(cache,asset,year))
    tick = D(1).scaleb(-PRECISION[asset])
    missing = (boundary(year+1)-boundary(year))//Q-len(rows)
    with (folder/"minutes.csv").open("w",newline="") as f:
        w = csv.writer(f)
        w.writerow("timestamp open high low close volume".split())
        w.writerows(rows)
    events, stats = [], []
    for rule,indices in signals(rows,year).items():
        gross,net = [],[]
        for i in indices:
            t = rows[i][0]
            complete = i+HOLD<len(rows) and rows[i+HOLD][0]==t+HOLD*Q
            if complete:
                a,b = rows[i][4],rows[i+HOLD][4]
                gross.append((b/a-1)*10000)
                net.append(mark(a,b,tick))
            if rule!="clock":
                events.append(dict(rule=rule,decision=iso(t-Q),entry=iso(t),price=rows[i][4],
                                   net_bp=round(net[-1],6) if complete else ""))
        require(net, (asset,year,rule))
        stats.append(dict(asset=asset,year=year,rule=rule,missing=missing,signals=len(indices),
                          marks=len(net),gross_sum_bp=round(sum(gross),6),net_sum_bp=round(sum(net),6)))
    save(folder/"signals.csv",events)
    save(folder/"marks.csv",stats)
    print(asset,year,missing,"missing",flush=True)


def document(asset, rule, arm):
    require(rule in RULES and arm in ARMS,(rule,arm))
    doc = json.loads((ENTRY/"baseline.json").read_text().replace("BTCUSDT",asset+"USDT"))
    doc["description"] = f"Hourly {rule} with delayed 15m execution. Sizing: {arm}."
    doc["parameters"] = []
    doc["candleSeriesDefinitions"][0].update(step=15,ref="m15")
    nodes = {n["id"]:n for n in doc["nodes"]}
    nodes["bars"]["params"]["candleSeries"] = "m15"
    nodes["enter"]["params"]["sizing"]["value"] = "1000000"
    p = nodes["protect"]["params"]
    p["stop"]["offset"]["value"] = "2"
    p["target"]["value"] = "4"
    if arm.startswith("uncapped_"):
        p["target"] = {"unit":"none"}
    p["timeStopBars"] = HOLD
    doc["nodes"] = [nodes["bars"],{"id":"trend","type":"sessionrepair.trend"},
                    nodes["enter"],nodes["protect"]]
    doc["edges"] = [{"from":a,"to":b} for a,b in [
        ("bars:close","trend:price"),("admit:out","enter:trigger"),("enter:position","protect:position")]]
    if arm!="cap":
        brake(doc)
    for edge in doc["edges"]:
        if edge["from"]=="admit:out":
            edge["from"] = "trend:"+rule
    doc["requires"] = [{"prefix":"sessionrepair","package":"SessionBrake","minVersion":"1.2"}]
    return doc


def trial(folder,asset,rule,arm,*,custom=None):
    name = rule+"-"+arm
    path = folder/(name+".json")
    doc = custom if custom is not None else document(asset,rule,arm)
    path.write_text(json.dumps(doc,indent=2)+"\n")
    cfg = json.loads((ENTRY/"backtest.json").read_text())
    cfg["venues"][0].update(probSlippage=1, feeModel={"kind":"percent","rate":0.0024 if arm.endswith("stress") else 0.0012})
    cfg["data"][0].update(catalogPath=str(folder/"catalog"),
                          candleSeries=f"bx-candle:v2/SIM/{asset}USDT/minute/15/last/provider")
    cfg["strategies"][0]["payload"]["documentPath"] = str(path)
    config = folder/(name+"-config.json")
    config.write_text(json.dumps(cfg,indent=2)+"\n")
    prefix = ["--plugins",ENTRY/"Brake/bin/Release/net10.0"]
    run(*prefix,"documents","validate","--document",path,"--catalog",folder/"catalog")
    run(*prefix,"backtest","--config",config,"--output",folder/name)
    print(asset,folder.name,name,flush=True)


def audit(folder,asset,year,rule,arm,*,entries=None,limit=None,use_brake=None):
    path = folder/(rule+"-"+arm)/"session-repair"
    fills,positions = (read(path/(k+".csv")) for k in ("fills","positions"))
    rate = RATE*(2 if arm.endswith("stress") else 1)
    tick = D(1).scaleb(-PRECISION[asset])
    with (path/"result.json").open() as f:
        prefix = f.read(65536)
    require('"equityCurves":' in prefix,path)
    result = json.loads(prefix.split('"equityCurves":')[0].rstrip().removesuffix(",")+"}",parse_float=D)
    missing = int(read(folder/"marks.csv")[0]["missing"])
    expected = ((limit or boundary(year+1))-boundary(year))//Q-missing
    require(not result["faultedStrategies"] and result["iterations"]==expected,path)
    account = next(a for a in result["currencies"] if a["currency"]=="USDT")
    require(len(positions)==result["totalPositions"],path)
    # A single order can consume several bars. Reconcile every fill up to flat.
    cursor = partial = 0
    orders = [r for r in read(path/"orders.csv") if r["Side"]=="Buy"]
    require(len(orders)==len(positions),path)
    equity = peak = D(100000)
    cash = charges = D(0)
    trades = []
    resume = losses = half = pause = halt = 0
    if use_brake is None:
        use_brake = arm!="cap"
    for signal in (read(folder/"signals.csv") if entries is None else entries):
        if signal["rule"]!=rule:
            continue
        t = millis(signal["entry"])
        day = (t-1)//DAY
        scale = D(1)
        if use_brake:
            if equity<=peak*D(".99"):
                halt += 1
                continue
            if day<resume:
                pause += 1
                continue
            if equity<=peak*D(".995"):
                half += 1
                scale = D(".5")
        i = len(trades)
        require(i<len(positions),(path,signal))
        p = positions[i]
        order = orders[i]
        price = D(signal["price"])
        available = (cash+100000).quantize(D("1e-8"))
        qty = min(D(1000000),available*D(".05")/price,5000/price)*scale
        size = qty.quantize(D(".000001"),rounding=ROUND_DOWN)
        require(p["Side"]=="Flat" and millis(p["TsOpened"])==millis(order["CreatedTime"])==t,
                (path,signal,p))
        require(D(order["Quantity"])==size and D(order["FilledQuantity"])==size,(path,order,size))
        require(millis(fills[cursor]["EventTime"])==t and D(fills[cursor]["LastPx"])==price+tick,
                (path,signal,fills[cursor]))
        spent = inventory = bought = D(0)
        start = cursor
        while cursor==start or inventory:
            fill = fills[cursor]
            cursor += 1
            units = D(fill["LastQty"])
            require(units>0 and t<=millis(fill["EventTime"])<=millis(p["TsClosed"]),fill)
            if fill["Side"]=="Buy":
                require(fill["ClientOrderId"]==order["ClientOrderId"],fill)
                bought += units
                sign = -1
            else:
                require(fill["Side"]=="Sell",fill)
                sign = 1
            inventory -= sign*units
            require(0<=inventory<=size,fill)
            amount = D(fill["LastPx"])*units
            cost = D(fill["Commission"].split()[0])
            require((amount.quantize(D("1e-8"))*rate).quantize(D("1e-8"))==cost,fill)
            charges += cost
            spent += amount*sign-cost
        require(bought==size and millis(fill["EventTime"])==millis(p["TsClosed"]),p)
        partial += cursor-start>2
        cash += spent
        net = D(p["RealizedPnl"].split()[0])
        require(abs(net-spent)<=D(".00000001"),p)
        trades.append((p["TsOpened"][:7],net))
        equity += net
        peak = max(peak,equity)
        losses = losses+1 if net<0 else 0
        if losses==3:
            resume = (millis(p["TsClosed"])-1)//DAY+3
            losses = 0
    require(cursor==len(fills) and len(trades)==len(positions) and charges==account["totalCommissions"],path)
    reconcile(account,equity-100000,cash)
    row = dict(asset=asset,year=year,rule=rule,arm=arm,trades=len(trades),net=equity-100000,
               proportional_cost=charges,drawdown=account["maxDrawdown"],halved=half,paused=pause,halted=halt)
    if partial:
        print(asset,year,rule,arm,"split positions",partial)
    return row,trades


def lower_bound(trades,years):
    months = {f"{y}-{m:02}":[] for y in sorted(years) for m in range(1,13)}
    for m,pnl in trades:
        months[m].append(pnl)
    totals = [(float(sum(v)),len(v)) for v in months.values()]
    rng = random.Random(2718)
    means = []
    for _ in range(10000):
        sample = rng.choices(totals,k=len(totals))
        n = sum(count for _,count in sample)
        means.append(sum(x for x,_ in sample)/n if n else float("-inf"))
    return sorted(means)[len(means)//60]


def check_sample(sample, marks, runs, trades):
    def average(rule,key):
        group = [r for r in marks if r["rule"]==rule]
        return sum(D(r[key+"_sum_bp"]) for r in group)/sum(int(r["marks"]) for r in group)
    baseline = average("clock","net")
    print(sample,"hourly net bp",round(baseline,3))
    verdict = {}
    for rule in RULES:
        raw,net = average(rule,"gross"),average(rule,"net")
        print(rule,"gross and net bp",round(raw,3),round(net,3))
        ok = net>max(0,baseline)
        for arm in ARMS:
            group = [r for r in runs if r["rule"]==rule and r["arm"]==arm]
            profit = sum(r["net"] for r in group)
            n = sum(r["trades"] for r in group)
            pos = sum(r["net"]>0 for r in group)
            print(arm,n,profit,round(profit/n,3) if n else "empty",pos,"positive",
                  "DD",max(r["drawdown"] for r in group),
                  "cost",sum(r["proportional_cost"] for r in group))
            if arm=="brake":
                low = lower_bound(trades[rule],{r["year"] for r in group})
                print("lower",round(low,3),"half/pause/halt",
                      [sum(r[k] for r in group) for k in ("halved","paused","halted")])
                ok &= (profit>0 and n>=40 and all(r["trades"] for r in group)
                       and pos>=(4 if sample=="dev" else 6) and (sample=="dev" or low>0))
            if arm=="stress":
                ok &= profit>0
        verdict[rule] = ok
    return verdict


def verify(root,sample):
    marks,runs = [],[]
    trades = {k:[] for k in RULES}
    for a,y in SAMPLES[sample]:
        folder = root/a/str(y)
        marks.extend(read(folder/"marks.csv"))
        for rule,arm in product(RULES,ARMS):
            row,ledger = audit(folder,a,y,rule,arm)
            runs.append(row)
            if arm=="brake":
                trades[rule].extend(ledger)
    for name,rows in (("marks",marks),("runs",runs)):
        target = root/(name+".csv")
        save(target,rows)
        published = ENTRY/("trend-"+name+".csv")
        if published.exists():
            require(read(target)==[r for r in read(published)
                                  if (r["asset"],int(r["year"])) in SAMPLES[sample]],published)
    verdict = check_sample(sample,marks,runs,trades)
    print(sample,verdict,flush=True)
    return verdict


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("stage",choices=["signals","engine","verify"])
    parser.add_argument("sample",choices=SAMPLES)
    parser.add_argument("--root",type=Path,required=True)
    parser.add_argument("--jobs",type=int,default=2)
    args = parser.parse_args()
    work = args.root.resolve()
    root = work/args.sample
    if args.stage=="verify":
        if args.sample=="test":
            dev = verify(work/"dev","dev")
            test = verify(root,"test")
            print("Passed both:",[r for r in RULES if dev[r] and test[r]])
        else:
            verify(root,"dev")
        return

    def execute(pair):
        asset,year = pair
        folder = root/asset/str(year)
        if args.stage=="signals":
            prepare(folder,work/"cache",asset,year)
        else:
            import_market(folder,asset,PRECISION[asset],15)
            for rule,arm in product(RULES,ARMS):
                trial(folder,asset,rule,arm)
    with ThreadPoolExecutor(args.jobs) as pool:
        list(pool.map(execute,SAMPLES[args.sample]))


if __name__=="__main__":
    main()
