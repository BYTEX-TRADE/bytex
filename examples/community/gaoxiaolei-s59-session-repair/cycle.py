"""Reproduce the first-recovery event study and matched Bytex executions."""
import argparse
import csv
import json
import random
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from datetime import date
from decimal import Decimal as D
from itertools import product
from pathlib import Path

from confirmation import document, holdout_bars
from controls import audit, covers
from research import buys, import_market, read, run, save, summary
from study import ENTRY, MINUTE, DAY, require

DEV = tuple(product(("BTC", "ETH", "SOL"), (2024,)))
TEST = tuple(product(("BTC", "ETH", "LTC"), (2018, 2019)))
# Minutes per candle, both confirmations, closed-equity brake, double fees.
ARMS = {
    "default": (1, False, False, False),
    "fast": (1, True, False, False),
    "fast_brake": (1, True, True, False),
    "slow": (15, True, False, False),
    "slow_brake": (15, True, True, False),
    "stress": (15, True, True, True),
}


def days(rows):
    block = []
    for row in rows:
        if not block:
            start = (row[0]-1)//DAY*DAY
        require(row[0] == start+(len(block)+1)*MINUTE, row)
        block.append(row)
        if len(block) == 1440:
            yield start, block
            block = []
    require(not block, "partial day")


def aggregate(rows, step):
    require(step in (1,15) and len(rows)==1440, step)
    if step == 1:
        return rows
    bars = []
    for k in range(0,1440,step):
        group = rows[k:k+step]
        bars.append((group[-1][0], group[0][1], max(r[2] for r in group),
                     min(r[3] for r in group), group[-1][4], sum(r[5] for r in group)))
    return bars


def recovery(bars, step):
    opening = bars[0][1]
    dipped, streak = False, 0
    for i, (_, _, _, low, close, _) in enumerate(bars[:960//step]):
        dipped |= low <= opening*D(".997")
        streak = streak+1 if dipped and close > opening else 0
        if streak == 3:
            return i


def mark(prices, i, horizon):
    ratio = prices[i+horizon]/prices[i]
    return (ratio-1)*10000 - 10*(1+ratio)


def events(rows):
    prior = {}
    for day, minute in days(rows):
        closes = [r[4] for r in minute]
        last = prior.get(day-7*DAY)
        prior = {k:v for k,v in prior.items() if k>day-7*DAY}
        prior[day] = closes
        for step in (1,15):
            found = recovery(aggregate(minute,step),step)
            if found is None:
                continue
            i = (found+1)*step-1
            for horizon in (60,360):
                net = mark(closes,i,horizon)
                yield dict(day=str(date.fromordinal(date(1970,1,1).toordinal()+day//DAY)),
                           minute=i+1, step=step, horizon=horizon, net_bp=net,
                           delta_bp=net-mark(last,i,horizon) if last else "")


def bootstrap(values, months):
    """Resample calendar months intact, including months with no observations."""
    buckets = {m: [] for m in months}
    for month, value in values:
        buckets[month].append(value)
    totals = [(float(sum(v)),len(v)) for v in buckets.values()]
    rng = random.Random(2718)
    means = []
    for _ in range(5000):
        sample = rng.choices(totals,k=len(totals))
        n = sum(count for _,count in sample)
        if n:
            means.append(sum(v for v,_ in sample)/n)
    means.sort()
    require(len(means)>=4900, "too few active months for interval")
    return means[len(means)//40], means[len(means)*39//40]


def calendar(blocks):
    return sorted({f"{year}-{m:02}" for _,year in blocks for m in range(1,13)})


def describe(records, blocks):
    for step,horizon,key in product((1,15),(60,360),("net_bp","delta_bp")):
        values = [(r["day"][:7],D(r[key])) for r in records if int(r["step"])==step
                  and int(r["horizon"])==horizon and r[key]!=""]
        lo,hi = bootstrap(values,calendar(blocks))
        yield dict(step=step,horizon=horizon,measure=key,n=len(values),
                   mean=f"{sum(v for _,v in values)/len(values):.4f}",
                   low=f"{lo:.4f}",high=f"{hi:.4f}")


def inputs(cache, asset, year, missing):
    name = "archives.sha256" if (asset,year) in DEV else "cycle.sha256"
    yield from holdout_bars(cache,asset,year,missing,name)


def event_study(folder, cache, asset, year):
    folder.mkdir(parents=True,exist_ok=True)
    missing = []
    save(folder/"events.csv",list(events(inputs(cache,asset,year,missing))))
    (folder/"missing.txt").write_text("\n".join(missing))
    print("events",asset,year,flush=True)


def event_report(root, blocks):
    records = [r for a,y in blocks for r in read(root/a/str(y)/"events.csv")]
    save(root/"events.csv",list(describe(records,blocks)))
    print((root/"events.csv").read_text(),flush=True)


def build(asset, arm):
    step,confirmed,brake,_ = ARMS[arm]
    doc = document(asset,"both" if confirmed else "reference",brake)
    if step == 15:
        doc["description"] = "First UTC recovery on 15m closes, with trend and volume."
        doc["candleSeriesDefinitions"][0].update(step=step,ref="m15")
        params = {n["id"]:n["params"] for n in doc["nodes"] if "params" in n}
        params["bars"]["candleSeries"] = "m15"
        params["quiet"]["value"] = "0.00581"
        params["early"]["value"] = str(960//step)
        params["protect"]["timeStopBars"] = 360//step
        params["rest"]["bars"] = 1440//step
        for node in ("fast","slow","relVolume"):
            params[node]["period"] //= step
    return doc


def catalog(folder, cache, asset, year):
    missing = []
    slow = folder/"15m"
    slow.mkdir()
    with (folder/"minutes.csv").open("w",newline="") as fast_file, \
            (slow/"minutes.csv").open("w",newline="") as slow_file:
        fast_writer,slow_writer = csv.writer(fast_file),csv.writer(slow_file)
        for writer in (fast_writer,slow_writer):
            writer.writerow("timestamp open high low close volume".split())
        for _,block in days(inputs(cache,asset,year,missing)):
            fast_writer.writerows(block)
            slow_writer.writerows(aggregate(block,15))
    require(missing==(folder/"missing.txt").read_text().splitlines(),folder)
    precision = 2 if asset=="BTC" or (year==2024 and asset=="ETH") else 4
    import_market(folder,asset,precision)
    import_market(slow,asset,precision,15)


def trial(folder, asset, arm):
    step,_,brake,stress = ARMS[arm]
    root = folder if step==1 else folder/"15m"
    doc = folder/(arm+".json")
    cfg = json.loads((ENTRY/"backtest.json").read_text().replace("BTCUSDT",asset+"USDT"))
    cfg["data"][0].update(catalogPath=str(root/"catalog"),
                          candleSeries=f"bx-candle:v2/SIM/{asset}USDT/minute/{step}/last/provider")
    if stress:
        cfg["venues"][0]["feeModel"] = {"kind":"percent","rate":0.002}
    cfg["strategies"][0]["payload"]["documentPath"] = str(doc)
    doc.write_text(json.dumps(build(asset,arm),indent=2)+"\n")
    config = folder/(arm+"-config.json")
    config.write_text(json.dumps(cfg,indent=2)+"\n")
    prefix = ["--plugins",ENTRY/"Brake/bin/Release/net10.0"] if brake else []
    run(*prefix,"documents","validate","--document",doc,"--catalog",root/"catalog")
    run(*prefix,"backtest","--config",config,"--output",folder/arm)
    print(asset,folder.name,arm,flush=True)


def engine(folder, cache, asset, year):
    catalog(folder,cache,asset,year)
    for arm in ARMS:
        trial(folder,asset,arm)


def scan(source, step):
    """Independently recompute eligibility, reading only completed bars."""
    short, long = 60//step,1440//step
    closes, volumes = deque(maxlen=long),deque(maxlen=short)
    fast = slow = volume = atr = D(0)
    limit = D(".0015") if step==1 else D(".00581")
    prev = session = None
    with source.open() as stream:
        next(stream)
        for i,(ts,o,h,l,c,v) in enumerate(csv.reader(stream)):
            t = int(ts)
            o,h,l,c,v = map(D,(o,h,l,c,v))
            day,elapsed = divmod(t-1,DAY)
            if day!=session:
                session,opening,low,high,streak,used = day,o,l,h,0,False
            low,high = min(low,l),max(high,h)
            tr = h-l if prev is None else max(h,prev)-min(l,prev)
            atr += (tr-atr)/min(14,i+1)
            prev = c
            if i>=long:
                slow -= closes[0]
            if i>=short:
                fast -= closes[-short]
                volume -= volumes[0]
            closes.append(c)
            volumes.append(v)
            fast += c
            slow += c
            volume += v
            streak = streak+1 if low*1000<=opening*997 and c>opening else 0
            if not used and streak==3 and elapsed<960*MINUTE:
                used = True
                ok = i>=13 and 0<atr<=c*limit and covers(high,c)
                confirmed = i+1>=long and fast*24>slow and v*short>volume
                yield i,day,t,c,ok,confirmed


def verify(folder, asset, year):
    skipped = (folder/"missing.txt").read_text().splitlines()
    valid = (date(year+1,1,1)-date(year,1,1)).days-len(skipped)
    signals = {step:list(scan(base/"minutes.csv",step))
               for step,base in [(1,folder),(15,folder/"15m")]}
    rows = []
    for arm,(step,confirm,brake,stress) in ARMS.items():
        path = folder/arm/"session-repair"
        require(json.loads((folder/(arm+".json")).read_text())==build(asset,arm),path)
        entries = ((i,d,t,c,ok and (not confirm or both))
                   for i,d,t,c,ok,both in signals[step])
        actions = audit(path,asset,"brake" if brake else "default",entries,
                        step=step,stress=stress)
        metrics = summary(path,year,asset,valid*1440//step)
        if (asset,year) in DEV and arm in ("default","fast"):
            old = next(r for r in read(ENTRY/"confirmation.csv") if r["asset"]==asset
                       and int(r["year"])==year and r["arm"]==("reference" if arm=="default" else "both"))
            require(all(D(old[k])==v for k,v in metrics.items()),(path,"prior mismatch"))
        fills = read(path/"fills.csv")
        turnover = sum(D(r["LastQty"])*D(r["LastPx"]) for r in fills if r["Side"]=="Buy")
        orders = [r for r in read(path/"orders.csv") if r["Side"]=="Buy"]
        closes = {t:p for _,_,t,p,_,_ in signals[step]}
        reference = sum(D(r["FilledQuantity"])*closes[t] for r,t in zip(orders,buys(path)))
        require(sum(D(r["FilledQuantity"])*D(r["AvgPx"]) for r in orders)==turnover,path)
        rows.append(dict(asset=asset,year=year,arm=arm,days=valid,**metrics,
                         entered_usdt=turnover,entry_impact=turnover-reference,**actions))
    print("Audited",asset,year,flush=True)
    return rows


def promote(slow, fast, lower):
    def total(rows,key):
        return sum(D(r[key]) for r in rows)
    return (len(slow)==len(fast)==6 and min(int(r["trades"]) for r in slow+fast)>0
            and total(slow,"trades")>=60 and total(slow,"net")>0 and lower>0
            and sum(D(r["net"])>0 for r in slow)>=4
            and total(slow,"fees")<total(fast,"fees")
            and total(slow,"net")*total(fast,"trades")>total(fast,"net")*total(slow,"trades")
            and max(D(r["drawdown"]) for r in slow)<=max(D(r["drawdown"]) for r in fast))


def report(root, blocks):
    results = [r for a,y in blocks for r in verify(root/a/str(y),a,y)]
    save(root/"runs.csv",results)

    def group(arm):
        return [r for r in results if r["arm"]==arm]

    for arm in ARMS:
        rows = group(arm)
        n = sum(r["trades"] for r in rows)
        fees = sum(r["fees"] for r in rows)
        net = sum(r["net"] for r in rows)
        print(arm,n,"fees",round(fees,2),"net",round(net,2),"worst DD",
              max(r["drawdown"] for r in rows),"wins",sum(r["net"]>0 for r in rows))
    trades = [(r["TsOpened"][:7],D(r["RealizedPnl"].split()[0])) for a,y in blocks
              for r in read(root/a/str(y)/"slow_brake/session-repair/positions.csv")]
    low,high = bootstrap(trades,calendar(blocks))
    print("15m with brake, mean USDT per trade, month bootstrap interval",low,high)
    if blocks==TEST:
        print("Promote:",promote(group("slow_brake"),group("fast_brake"),low))


def intervals(rows):
    """Pooled six-hour mark and the matched prior-week difference, in bp."""
    from charts import label, panel
    items = []
    y = 98
    x = lambda bp: 582 + bp*8
    for bp in range(-50,41,10):
        color = "#415972" if bp==0 else "#dce6ed"
        items.append(f'<path d="M{x(bp)} 112 V414" stroke="{color}"/>')
        items.append(label(x(bp),y,f"{bp:+}" if bp else "0",13,"#415972","middle"))
    for i,(measure,title) in enumerate([("net_bp","Net after 10 bp per side"),
                                        ("delta_bp","Difference vs the same time one week earlier")]):
        y = 136 + i*154
        items.append(label(26,y,title,16))
        for j,step in enumerate((1,15)):
            r = next(v for v in rows if v["measure"]==measure and int(v["step"])==step
                     and int(v["horizon"])==360)
            lo,mid,hi = [x(float(r[k])) for k in ("low","mean","high")]
            row = y + 39 + j*55
            ink = "#146980" if j==0 else "#9e4729"
            items.append(label(26,row+5,f"{step}m   ({int(r['n']):,})",15,ink))
            items.append(f'<path d="M{lo:.2f} {row} H{hi:.2f}" stroke="{ink}" stroke-width="3"/>')
            items.append(f'<circle cx="{mid:.2f}" cy="{row}" r="6" fill="{ink}"/>')
            items.append(label(hi+12,row+5,f"{float(r['mean']):+.2f}",14,ink))
    items.append(label(26,448,"Counts are events. Matching excludes dates without a complete comparison day in the same year.",14))
    return panel("First recovery   /   Six-hour change in basis points",
                 "BTC, ETH and LTC, 2018–19. Points show means. Lines show 95% intervals from resampling whole months.",
                 470,items)


def check_tables(root, sample):
    for table in ("runs","events"):
        expected = [r for r in read(ENTRY/("cycle-"+table+".csv")) if r.pop("sample")==sample]
        require(read(root/(table+".csv"))==expected,(sample,table,"published rows differ"))
    blocks = DEV if sample=="dev" else TEST
    dates = [(a,d) for a,y in blocks for d in (root/a/str(y)/"missing.txt").read_text().splitlines()]
    expected = [(r["asset"],r["utc_date"]) for r in read(ENTRY/"cycle-omitted.csv")
                if (r["asset"],int(r["utc_date"][:4])) in blocks]
    require(dates==expected,"omission list changed")
    if sample=="test":
        require(intervals(read(root/"events.csv"))==(ENTRY/"cycle.svg").read_text(),"figure changed")
    print("All published rows and omitted dates match",sample)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("phase",choices=["events","engine","verify"])
    parser.add_argument("sample",choices=["dev","test"])
    parser.add_argument("--root",type=Path,default=Path("cycle-work"))
    parser.add_argument("--jobs",type=int,default=2)
    args = parser.parse_args()
    root,cache = args.root.resolve()/args.sample,args.root.resolve()/"cache"
    cache.mkdir(parents=True,exist_ok=True)
    blocks = DEV if args.sample=="dev" else TEST
    if args.phase=="verify":
        event_report(root,blocks)
        report(root,blocks)
        check_tables(root,args.sample)
        return
    action = event_study if args.phase=="events" else engine
    with ThreadPoolExecutor(args.jobs) as pool:
        jobs = [pool.submit(action,root/a/str(y),cache,a,y) for a,y in blocks]
        for job in jobs:
            job.result()
    if args.phase=="events":
        event_report(root,blocks)


if __name__=="__main__":
    main()
