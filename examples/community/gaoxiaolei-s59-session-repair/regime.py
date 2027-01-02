"""Reproduce the market-state experiment on the original no-target alignment trade."""
import argparse
from calendar import timegm
from concurrent.futures import ThreadPoolExecutor
import csv
from decimal import Decimal as D
from itertools import product
from pathlib import Path
import random
from statistics import median

import trend as t
from research import import_market, read, save
from study import DAY, ENTRY, require

DEV = t.SAMPLES["dev"]
TEST = list(product(("BCH","TRX","XLM","SUI"),(2024,2025,2026)))
SPLIT = {"dev":DEV, "test":TEST}
OUTPUT = {"raw":"baseline", "base":"baseline", "ready":"ready",
          "trend":"trend", "cap":"trend", "stress":"trend",
          "seeded":"trend", "seeded_stress":"trend"}
UNBRAKED = {"raw","cap"}


def months(year):
    return 11 if year==2026 else 12


def limit(year):
    return timegm((2026,12,1,0,0,0))*1000 if year==2026 else t.boundary(year+1)


def classify(rows,i,history=()):
    """i is the delayed entry bar. Use only observations through i-1."""
    end = rows[i-1][0]
    j = i-1-(end%DAY)//t.Q
    count = min(31,(j+1)//96)
    if count+len(history)<31:
        return "cold"
    if count and rows[j-count*96+1][0]!=end//DAY*DAY-count*DAY+t.Q:
        return "cold"
    if count<31 and (j+1!=count*96 or rows[0][0]!=end//DAY*DAY-count*DAY+t.Q):
        return "cold"
    days = [rows[j-d*96][4] for d in range(count)]
    days.extend(list(reversed(history))[:31-count])
    current,prior = sum(days[:30]),sum(days[1:])
    return "trend" if 30*days[0]>current>prior else "other"


def accepts(arm,state):
    return (OUTPUT[arm]=="baseline" or state=="trend" or
            (OUTPUT[arm]=="ready" and state=="other"))


def document(asset,year,arm,seed=None):
    doc = t.document(asset,"alignment","cap" if arm in UNBRAKED else "uncapped_target")
    nodes = {n["id"]:n for n in doc["nodes"]}
    nodes["protect"]["params"]["target"] = {"unit":"none"}
    doc["description"] = f"Delayed alignment with a daily market state. Control: {arm}."
    doc["requires"][0]["minVersion"] = "1.3"
    doc["nodes"].append({"id":"daily","type":"sessionrepair.regime",
                         "params":{"lastMonth":months(year)}})
    if arm.startswith("seeded"):
        require(seed, "Missing December reference")
        doc["nodes"][-1]["params"]["history"] = seed
    edge = next(e for e in doc["edges"] if e["from"]=="trend:alignment")
    edge["from"] = "daily:"+OUTPUT[arm]
    doc["edges"].extend([{"from":"bars:close","to":"daily:price"},
                         {"from":"trend:alignment","to":"daily:pulse"}])
    return doc


def prepare(folder, cache, asset, year):
    rows = list(t.candles(cache,asset,year,manifest="regime.sha256",months=months(year)))
    require(rows[0][0]==t.boundary(year)+t.Q,asset)
    missing = (limit(year)-t.boundary(year))//t.Q-len(rows)
    tick = D(1).scaleb(-t.PRECISION[asset])
    december = list(t.candles(cache,asset,year-1,manifest="regime.sha256",first_month=12,daily=True))
    require([r[0] for r in december]==[t.boundary(year)-d*DAY for d in reversed(range(31))],asset)
    history = [r[4] for r in december]
    seed = "|".join([f"{year}-01-01",*map(str,history)])
    signals = []
    for i in t.signals(rows,year)["alignment"]:
        start = rows[i][0]
        if start+t.HOLD*t.Q>=limit(year):
            continue
        price = rows[i][4]
        full = i+t.HOLD<len(rows) and rows[i+t.HOLD][0]==start+t.HOLD*t.Q
        net = t.mark(price,rows[i+t.HOLD][4],tick) if full else None
        signals.append(dict(rule="daily",decision=t.iso(start-t.Q),entry=t.iso(start),
                            price=price,state=classify(rows,i),seeded=classify(rows,i,history),
                            net_bp=round(net,6) if full else ""))
    folder.mkdir(parents=True)
    with (folder/"minutes.csv").open("w",newline="") as f:
        w = csv.writer(f)
        w.writerow("timestamp open high low close volume".split())
        w.writerows(rows)
    (folder/"history.txt").write_text(seed)
    save(folder/"signals.csv",signals)
    drift = (rows[-1][4]/rows[0][1]-1)*100
    save(folder/"marks.csv",[dict(missing=missing,change_pct=round(drift,6))])
    print(asset,year,"signals",len(signals),"missing",missing,flush=True)


def play(folder,asset,year):
    import_market(folder,asset,t.PRECISION[asset],15)
    seed = (folder/"history.txt").read_text()
    for arm in OUTPUT:
        t.trial(folder,asset,"daily",arm,custom=document(asset,year,arm,seed))


def pnl(position):
    return D(position["RealizedPnl"].split()[0])


def describe(positions):
    values = sorted(map(pnl,positions))
    stops = [p for p in positions if p["ExitReason"]=="stop"]
    require(all(p["ExitReason"] in ("market","stop") for p in positions),"unexpected exit")
    return dict(wins=sum(v>0 for v in values),stops=len(stops),stop_net=sum(map(pnl,stops),D(0)),
                timeout_net=sum(map(pnl,positions),D(0))-sum(map(pnl,stops),D(0)),
                median=median(values) if values else "",ex_top3=sum(values[:-3],D(0)))


def check_block(folder,asset,year):
    marks = read(folder/"marks.csv")[0]
    signals = read(folder/"signals.csv")
    by_time = {t.millis(s["entry"]):s["state"] for s in signals}
    runs,groups,ledgers = [],[],{}
    for arm in OUTPUT:
        field = "seeded" if arm.startswith("seeded") else "state"
        entries = [s for s in signals if accepts(arm,s[field])]
        row,ledger = t.audit(folder,asset,year,"daily",arm,entries=entries,
                             limit=limit(year),use_brake=arm not in UNBRAKED)
        positions = read(folder/("daily-"+arm)/"session-repair/positions.csv")
        require(len(entries)==row["trades"]+row["paused"]+row["halted"],row)
        if (asset,year) in DEV and arm=="base":
            old = next(r for r in read(ENTRY/"trend-runs.csv") if r["asset"]==asset and
                       int(r["year"])==year and r["arm"]=="uncapped_target" and r["rule"]=="alignment")
            for col in ("net","trades","drawdown","proportional_cost","halved","paused","halted"):
                require(row[col]==D(old[col]),(col,row,old))
        runs.append(dict(**row,**marks,**describe(positions)))
        ledgers[arm] = ledger
        if arm=="raw":
            for state in ("cold","trend","other"):
                subset = [p for p in positions if by_time[t.millis(p["TsOpened"])]==state]
                obs = [D(s["net_bp"]) for s in signals if s["state"]==state and s["net_bp"]]
                groups.append(dict(asset=asset,year=year,state=state,trades=len(subset),
                                   net=sum(map(pnl,subset),D(0)),marks=len(obs),
                                   sum_bp=sum(obs,D(0)),**describe(subset)))
    return runs,groups,ledgers


def intervals(ledgers,years):
    """Bootstrap paired calendars. A draw without trades cannot establish an edge."""
    calendar = [f"{y}-{m:02}" for y in sorted(years) for m in range(1,months(y)+1)]
    def totals(name):
        buckets = {m:[] for m in calendar}
        for m,value in ledgers[name]:
            buckets[m].append(value)
        return [(float(sum(b)),len(b)) for b in buckets.values()]
    pairs = list(zip(totals("trend"),totals("ready")))
    rng = random.Random(2718)
    level,delta = [],[]
    for _ in range(10000):
        sample = rng.choices(pairs,k=len(calendar))
        (a,n),(b,k) = [(sum(x for x,_ in group),sum(y for _,y in group))
                       for group in zip(*sample)]
        level.append(a/n if n else float("-inf"))
        delta.append(a/n-b/k if n and k else float("-inf"))
    return [(sorted(x)[250],sorted(x)[9749]) for x in (level,delta)]


def pooled(ledger):
    return sum((v for _,v in ledger),D(0))


def average(ledger):
    return pooled(ledger)/len(ledger) if ledger else D("-Infinity")


def passes(sample,runs,ledgers,lower):
    values = ledgers["trend"]
    test = [r for r in runs if r["arm"]=="trend"]
    require(len(test)==len(SPLIT[sample]),sample)
    if not (pooled(values)>0 and average(values)>max(average(ledgers[k]) for k in ("base","ready"))):
        return False
    if sample=="dev":
        return True
    annual = [sum(r["net"] for r in test if r["year"]==y) for y in (2024,2025,2026)]
    return (len(values)>=60 and all(r["trades"] for r in test) and sum(r["net"]>0 for r in test)>=8
            and min(annual)>0 and pooled(ledgers["stress"])>0
            and sum(sorted(v for _,v in values)[:-3])>0 and lower>0)


def verify(root,sample):
    rows,groups = [],[]
    ledgers = {k:[] for k in OUTPUT}
    for asset,year in SPLIT[sample]:
        block,by_state,positions = check_block(root/asset/str(year),asset,year)
        rows.extend(block)
        groups.extend(by_state)
        for arm in OUTPUT:
            ledgers[arm].extend(positions[arm])
    for table,items in (("runs",rows),("states",groups)):
        save(root/(table+".csv"),items)
        expected = ENTRY/("regime-"+table+".csv")
        if expected.exists():
            require(read(root/(table+".csv"))==[r for r in read(expected)
                    if (r["asset"],int(r["year"])) in SPLIT[sample]],expected)
    for arm,ledger in ledgers.items():
        g = [r for r in rows if r["arm"]==arm]
        print(sample,arm,len(ledger),pooled(ledger),round(average(ledger),3),
              "positive",sum(r["net"]>0 for r in g),"worst DD",max(r["drawdown"] for r in g))
    ci,diff = intervals(ledgers,{y for _,y in SPLIT[sample]})
    print(sample,"mean interval",ci,"paired vs ready",diff)
    print(sample,"drop top three",sum(sorted(v for _,v in ledgers["trend"])[:-3]))
    for y in sorted({r["year"] for r in rows}):
        for arm in ("base","ready","trend"):
            selected = [r for r in rows if r["year"]==y and r["arm"]==arm]
            print(y,arm,*(sum(r[k] for r in selected) for k in
                         ("trades","stops","stop_net","timeout_net","net","proportional_cost")))
    decision = passes(sample,rows,ledgers,ci[0])
    print(sample,"qualified",decision)
    return decision


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("stage",choices=("signals","engine","verify"))
    parser.add_argument("sample",choices=SPLIT)
    parser.add_argument("--root",type=Path,required=True)
    parser.add_argument("--jobs",type=int,default=2)
    args = parser.parse_args()
    work = args.root.resolve()
    if args.stage=="verify":
        dev = verify(work/"dev","dev")
        if args.sample=="test":
            test = verify(work/"test","test")
            print("Promote:",dev and test)
        return

    def execute(pair):
        a,y = pair
        folder = work/args.sample/a/str(y)
        if args.stage=="signals":
            prepare(folder,work/"cache",a,y)
        else:
            play(folder,a,y)
    with ThreadPoolExecutor(args.jobs) as pool:
        list(pool.map(execute,SPLIT[args.sample]))


if __name__=="__main__":
    main()
