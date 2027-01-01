"""Reproduce the pre-recovery structure and failed-reclaim study on Bytex 1.0.1."""
import argparse
import csv
import json
from concurrent.futures import ThreadPoolExecutor
from datetime import date
from decimal import Decimal as D
from itertools import product
from pathlib import Path

from confirmation import holdout_bars
from controls import audit, brake, covers, portable
from cycle import bootstrap, calendar, days, mark, recovery
from research import import_market, read, run, save, summary
from study import DAY, ENTRY, MINUTE, history, require

DEV = tuple(product(("BTC", "ETH", "SOL"), (2022, 2023)))
TEST = tuple(product(("BNB", "LTC", "XRP", "ADA"), (2024, 2025)))
ARMS = ("first", "rising", "second", "candidate", "stress")
PRECISION = dict(BTC=2, ETH=2, SOL=4, BNB=4, LTC=4, XRP=5, ADA=5)


def classify(rows, first):
    """Use only the 30 minutes strictly before the three confirming closes."""
    if first < 32:
        return "early"
    prior = [r[3] for r in rows[first-32:first-2]]
    return "rising" if min(prior[15:]) > min(prior[:15]) else "other"


def identify(rows):
    """Offline oracle. Emit a separate timestamp at each stage."""
    i = recovery(rows, 1)
    if i is None:
        return {}
    hits = {"first": i}
    if classify(rows, i) == "rising":
        hits["rising"] = i
    opening = rows[0][1]
    failure = next((j for j in range(i+1, i+61) if rows[j][4] < opening), None)
    if failure is None:
        return hits
    hits["failure"] = failure
    streak = 0
    for j in range(failure+1, min(failure+61, 1020)):
        streak = streak+1 if rows[j][4] > opening else 0
        if streak == 3:
            hits["second"] = j
            floor = min(r[3] for r in rows[:i+1])
            if "rising" in hits and min(r[3] for r in rows[failure:j+1]) > floor:
                hits["candidate"] = j
            break
    return hits


def observations(rows):
    prior = {}
    for day, block in days(rows):
        closes = [r[4] for r in block]
        last = prior.get(day-7*DAY)
        prior = {k:v for k,v in prior.items() if k > day-7*DAY}
        prior[day] = closes
        hits = identify(block)
        if not hits:
            continue
        label = classify(block, hits["first"])
        for event in ("first", "failure", "second", "candidate"):
            if event not in hits:
                continue
            i = hits[event]
            for horizon in (60,360):
                down = (1-closes[i+horizon]/closes[i])*10000
                paired = down-(1-last[i+horizon]/last[i])*10000 if last else ""
                yield dict(day=str(date.fromordinal(date(1970,1,1).toordinal()+day//DAY)),
                           minute=i+1, structure=label, event=event, horizon=horizon,
                           down_bp=down, paired_bp=paired, long_bp=mark(closes,i,horizon))


def inputs(cache, asset, year, missing):
    if (asset,year) in DEV:
        if year==2023:
            if asset=="SOL":
                missing.append("2023-02-14")
            missing.append("2023-03-24")
        yield from history(year,cache,asset)
    else:
        yield from holdout_bars(cache,asset,year,missing,"structure.sha256")


def prepare(folder, cache, asset, year):
    folder.mkdir(parents=True)
    missing = []
    def record():
        with (folder/"minutes.csv").open("w", newline="") as f:
            out = csv.writer(f)
            out.writerow("timestamp open high low close volume".split())
            for row in inputs(cache,asset,year,missing):
                out.writerow(row)
                yield row
    save(folder/"signals.csv",list(observations(record())))
    (folder/"omitted.txt").write_text("\n".join(missing))
    print("Prepared",asset,year,flush=True)


def interval(values, blocks):
    if not values:
        return ("","","")
    mean = sum(v for _,v in values)/len(values)
    try:
        lo,hi = bootstrap(values,calendar(blocks))
    except ValueError as error:
        if str(error)!="too few active months for interval":
            raise
        return (f"{mean:.4f}","","")
    return (f"{mean:.4f}",f"{lo:.4f}",f"{hi:.4f}")


def events(root, blocks):
    data = [r for a,y in blocks for r in read(root/a/str(y)/"signals.csv")]
    stats = []
    for label in ("all","rising","other","early"):
        subset = [r for r in data if label=="all" or r["structure"]==label]
        for event in ("first","failure","second","candidate"):
            if event=="candidate" and label!="all":
                continue
            for h in ("60","360"):
                group = [r for r in subset if r["event"]==event and r["horizon"]==h]
                row = dict(structure=label,event=event,horizon=h,n=len(group),
                           declines=sum(D(r["down_bp"])>0 for r in group))
                for key in ("down_bp","paired_bp","long_bp"):
                    values = [(r["day"][:7],D(r[key])) for r in group if r[key]!=""]
                    if key=="paired_bp":
                        row["paired_n"] = len(values)
                    row[key],row[key+"_lo"],row[key+"_hi"] = interval(values,blocks)
                stats.append(row)
    save(root/"events.csv",stats)
    for r in stats:
        if r["horizon"]=="360":
            print(r["structure"],r["event"],r["n"],r["declines"],r["down_bp"],
                  r["paired_bp"],r["long_bp"],flush=True)


def document(asset,arm):
    require(arm in ARMS,arm)
    doc = brake(portable(asset))
    if arm=="first":
        return doc
    doc["requires"][0]["minVersion"] = "1.1"
    name = "candidate" if arm=="stress" else arm
    doc["description"] = "Recovery structure with closed-equity brake. Signal = "+name
    doc["nodes"].append({"id":"structure","type":"sessionrepair.structure"})
    edge = next(e for e in doc["edges"] if e["to"]=="safe:a")
    edge["from"] = "structure:"+name
    doc["edges"].append({"from":"first:out","to":"structure:first"})
    return doc


def trial(folder,asset,arm):
    doc = folder/(arm+".json")
    cfg = json.loads((ENTRY/"backtest.json").read_text().replace("BTCUSDT",asset+"USDT"))
    cfg["data"][0]["catalogPath"] = str(folder/"catalog")
    if arm=="stress":
        cfg["venues"][0]["feeModel"] = {"kind":"percent","rate":0.002}
    cfg["strategies"][0]["payload"]["documentPath"] = str(doc)
    doc.write_text(json.dumps(document(asset,arm),indent=2)+"\n")
    config = folder/(arm+"-config.json")
    config.write_text(json.dumps(cfg,indent=2)+"\n")
    plugin = ENTRY/"Brake/bin/Release/net10.0"
    run("--plugins",plugin,"documents","validate","--document",doc,"--catalog",folder/"catalog")
    run("--plugins",plugin,"backtest","--config",config,"--output",folder/arm)
    print(asset,folder.name,arm,flush=True)


def replay(folder,asset):
    import_market(folder,asset,PRECISION[asset])
    for arm in ARMS:
        trial(folder,asset,arm)


def scan(source):
    """Independent clock, session-high and ATR check for each generated document."""
    prior = None
    atr = D(0)
    result = {arm:[] for arm in ARMS[:-1]}
    def candles():
        with source.open() as stream:
            next(stream)
            for t,*fields in csv.reader(stream):
                yield (int(t),*map(D,fields))

    count = 0
    for day,block in days(candles()):
        hits = identify(block)
        high = block[0][2]
        for j,(stamp,_,h,low,close,_) in enumerate(block):
            high = max(high,h)
            tr = h-low if prior is None else max(h,prior)-min(low,prior)
            atr += (tr-atr)/min(count+1,14)
            prior = close
            for arm,index in hits.items():
                if index==j and arm in result:
                    ok = count>=13 and 0<atr<=close*D(".0015") and covers(high,close)
                    result[arm].append((count,day//DAY,stamp,close,ok))
            count += 1
    result["stress"] = result["candidate"]
    return result,count


def check_block(folder,asset,year):
    signals,count = scan(folder/"minutes.csv")
    missing = (folder/"omitted.txt").read_text().splitlines()
    require(count==((date(year+1,1,1)-date(year,1,1)).days-len(missing))*1440,folder)
    rows = []
    for arm in ARMS:
        path = folder/arm/"session-repair"
        require(json.loads((folder/(arm+".json")).read_text())==document(asset,arm),path)
        actions = audit(path,asset,"brake",signals[arm],stress=arm=="stress")
        metrics = summary(path,year,asset,count)
        if arm=="first" and (asset,year) in DEV:
            old = next(r for r in read(ENTRY/"controls.csv") if r["arm"]=="brake"
                       and r["asset"]==asset and int(r["year"])==year)
            require(all(D(old[k])==v for k,v in metrics.items()),(asset,year,"prior mismatch"))
        rows.append(dict(asset=asset,year=year,arm=arm,bars=count,signals=len(signals[arm]),
                         after_atr_room=sum(r[-1] for r in signals[arm]),**metrics,**actions))
    print("Audited",asset,year,flush=True)
    return rows


def promote(rows,lower):
    def group(arm):
        return [r for r in rows if r["arm"]==arm]

    def total(arm,key):
        return sum(r[key] for r in group(arm))

    candidate = group("candidate")
    n = total("candidate","trades")
    net = total("candidate","net")
    return (len(candidate)==8 and n>=40 and all(r["trades"] for r in candidate)
            and sum(r["net"]>0 for r in candidate)>=6 and net>0 and lower!="" and D(lower)>0
            and all(net*total(arm,"trades")>n*total(arm,"net") for arm in ("first","second"))
            and max(r["drawdown"] for r in candidate)<=max(r["drawdown"] for r in group("first"))
            and total("stress","net")>0)


def report(root, blocks):
    rows = [r for a,y in blocks for r in check_block(root/a/str(y),a,y)]
    save(root/"runs.csv",rows)
    for arm in ARMS:
        subset = [r for r in rows if r["arm"]==arm]
        trades = [(r["TsOpened"][:7],D(r["RealizedPnl"].split()[0])) for a,y in blocks
                  for r in read(root/a/str(y)/arm/"session-repair/positions.csv")]
        mean,lo,hi = interval(trades,blocks)
        if arm=="candidate":
            lower = lo
        print(arm,len(trades),"net",sum(r["net"] for r in subset),"fees",
              sum(r["fees"] for r in subset),"positive",sum(r["net"]>0 for r in subset),
              "DD",max(r["drawdown"] for r in subset),"mean",mean,lo,hi,flush=True)
    if blocks==TEST:
        print("Promote:",promote(rows,lower))


def check_tables(root,sample,blocks):
    for table in ("runs","events"):
        expected = [r for r in read(ENTRY/("structure-"+table+".csv")) if r.pop("sample")==sample]
        require(read(root/(table+".csv"))==expected,(sample,table,"published rows differ"))
    omitted = [(a,d) for a,y in blocks for d in (root/a/str(y)/"omitted.txt").read_text().splitlines()]
    expected = [(r["asset"],r["utc_date"]) for r in read(ENTRY/"structure-omitted.csv")
                if (r["asset"],int(r["utc_date"][:4])) in blocks]
    require(omitted==expected,"omission list changed")
    print("Published rows and dates match",sample)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("phase",choices=["events","engine","verify"])
    parser.add_argument("sample",choices=["dev","test"])
    parser.add_argument("--root",type=Path,default=Path("structure-work"))
    parser.add_argument("--jobs",type=int,default=2)
    args = parser.parse_args()
    root,cache = args.root.resolve()/args.sample,args.root.resolve()/"cache"
    cache.mkdir(parents=True,exist_ok=True)
    blocks = DEV if args.sample=="dev" else TEST
    if args.phase=="verify":
        events(root,blocks)
        report(root,blocks)
        check_tables(root,args.sample,blocks)
        return
    with ThreadPoolExecutor(args.jobs) as pool:
        jobs = [pool.submit(prepare,root/a/str(y),cache,a,y) if args.phase=="events"
                else pool.submit(replay,root/a/str(y),a) for a,y in blocks]
        for job in jobs:
            job.result()
    if args.phase=="events":
        events(root,blocks)


if __name__=="__main__":
    main()
