"""Fixed trend and volume test. Run from the pinned engine root."""
import argparse
import csv
import io
import json
from calendar import timegm
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from datetime import date
from decimal import Decimal as D
from itertools import product
from pathlib import Path

from controls import audit, brake, candidates, portable
from research import prepare, read, run, save, summary
from study import DAY, ENTRY, MINUTE, download, require

HOLDOUT = tuple(product(("BTC", "ETH", "BNB"), (2020, 2021)))
SEEN = tuple(product(("BTC", "ETH", "SOL"), range(2022, 2027)))
ARMS = ("reference", "trend", "volume", "both", "stress")


def document(asset, arm, with_brake=False):
    require(arm in ARMS, arm)
    doc = portable(asset)
    if with_brake:
        doc = brake(doc)
    if arm == "reference":
        return doc
    doc["description"] = "First recovery with " + {
        "trend": "trend", "volume": "volume", "both": "trend and volume",
        "stress": "trend and volume under fee stress"}[arm] + " confirmation."
    nodes, edges = doc["nodes"], doc["edges"]
    # Preserve the one-shot gate and all downstream sizing and risk rules.
    outbound = next(e for e in edges if e["from"]=="admit:out")
    outbound["from"] = "confirmedEntry:out"
    nodes.append({"id":"confirmedEntry", "type":"cond.all"})

    def wire(a, b):
        edges.append({"from":a, "to":b})

    wire("admit:out", "confirmedEntry:a")
    if arm != "volume":
        for name, period in [("fast", 60), ("slow", 1440)]:
            nodes.append({"id":name, "type":"ind.sma", "params":{"period":period}})
            wire("bars:bars", name+":bars")
        nodes.append({"id":"uptrend", "type":"cond.compare", "params":{"op":"gt"}})
        wire("fast:value", "uptrend:a")
        wire("slow:value", "uptrend:b")
        wire("uptrend:out", "confirmedEntry:b")
    if arm != "trend":
        nodes.extend([
            {"id":"relVolume", "type":"ind.zscore", "params":{"period":60}},
            {"id":"activeVolume", "type":"cond.compare", "params":{"op":"gt","value":"0"}}])
        wire("bars:volume", "relVolume:value")
        wire("relVolume:value", "activeVolume:a")
        wire("activeVolume:out", "confirmedEntry:b" if arm=="volume" else "confirmedEntry:c")
    return doc


class Windows:
    """Independent cross-check using sums, without rounding or z-scores."""
    def __init__(self):
        self.prices = deque(maxlen=1440)
        self.volumes = deque(maxlen=60)
        self.fast = self.slow = self.volume = 0

    def add(self, close, volume):
        if len(self.prices)==1440:
            self.slow -= self.prices[0]
        if len(self.volumes)==60:
            self.fast -= self.prices[-60]
            self.volume -= self.volumes[0]
        self.prices.append(close)
        self.volumes.append(volume)
        self.fast += close
        self.slow += close
        self.volume += volume
        return (len(self.prices)==1440 and self.fast*24 > self.slow,
                len(self.volumes)==60 and volume*60 > self.volume)


def complete(rows, start):
    return len(rows)==1440 and all(row[0]==start+i*MINUTE for i,row in enumerate(rows,1))


def promote(refs, tests):
    if len(refs)!=6 or len(tests)!=6 or min(r["trades"] for r in refs+tests)<=0:
        return False
    return (sum(r["trades"] for r in tests)>=30 and sum(r["net"] for r in tests)>0
            and sum(r["net"]>0 for r in tests)>=4
            and sum(t["net"]*r["trades"]>r["net"]*t["trades"] for r,t in zip(refs,tests))>=4
            and max(r["drawdown"] for r in tests)<=max(r["drawdown"] for r in refs))


def holdout_bars(cache, asset, year, omitted, checksums="holdout.sha256"):
    """Reject corrupt rows and omit entire UTC dates with missing minutes."""
    manifest = {n:h for h,n in (line.split() for line in
                              (ENTRY/checksums).read_text().splitlines())}
    day = timegm(date(year,1,1).timetuple())*1000
    end = timegm(date(year+1,1,1).timetuple())*1000
    rows = []
    scale = 1000 if year >= 2025 else 1
    previous = day-MINUTE
    for month in range(1,13):
        name = f"{asset}USDT-1m-{year}-{month:02}.zip"
        with download(cache, name, manifest[name]) as archive:
            with archive.open(name[:-3]+"csv") as stream:
                for row in csv.reader(io.TextIOWrapper(stream, encoding="ascii")):
                    t, remainder = divmod(int(row[0]), scale)
                    require(previous<t<end, (name,t))
                    previous = t
                    while t>=day+DAY:
                        if complete(rows,day):
                            yield from rows
                        else:
                            omitted.append(str(date.fromordinal(date(1970,1,1).toordinal()+day//DAY)))
                        day += DAY
                        rows = []
                    # Maintenance can truncate the final minute before a gap.
                    # Its absence makes complete() reject the entire UTC date.
                    if remainder or t%MINUTE or int(row[6])!=(t+MINUTE)*scale-1:
                        continue
                    o,h,low,c,v = map(D,row[1:6])
                    require(0<low<=min(o,c)<=max(o,c)<=h and v>=0, row)
                    rows.append((t+MINUTE,o,h,low,c,v))
    while day<end:
        if complete(rows,day):
            yield from rows
        else:
            omitted.append(str(date.fromordinal(date(1970,1,1).toordinal()+day//DAY)))
        day += DAY
        rows = []


def catalog(root, cache, asset, year):
    from research import import_market
    if (asset,year) in SEEN:
        prepare(root,cache,asset,year)
        return
    folder = root/asset/str(year)
    folder.mkdir(parents=True)
    omitted = []
    with (folder/"minutes.csv").open("w",newline="") as f:
        writer = csv.writer(f)
        writer.writerow("timestamp open high low close volume".split())
        writer.writerows(holdout_bars(cache,asset,year,omitted))
    (folder/"omitted.txt").write_text("\n".join(omitted))
    import_market(folder,asset,2 if asset=="BTC" else 4)


def trial(folder, asset, arm, sample=False, with_brake=False):
    doc = folder/(arm+".json")
    config = folder/(arm+"-config.json")
    cfg = json.loads((ENTRY/"backtest.json").read_text().replace("BTCUSDT",asset+"USDT"))
    if not sample:
        cfg["data"][0]["catalogPath"] = str(folder/"catalog")
    if arm=="stress":
        cfg["venues"][0]["feeModel"] = {"kind":"percent","rate":0.002}
    cfg["strategies"][0]["payload"]["documentPath"] = str(doc)
    doc.write_text(json.dumps(document(asset, arm, with_brake), indent=2)+"\n")
    config.write_text(json.dumps(cfg, indent=2)+"\n")
    prefix = ["--plugins", ENTRY/"Brake/bin/Release/net10.0"] if with_brake else []
    run(*prefix, "documents", "validate", "--document", doc, "--catalog", cfg["data"][0]["catalogPath"])
    run(*prefix, "backtest", "--config", config, "--output", folder/arm)
    print(asset,folder.name,arm,flush=True)


def filter_states(source):
    """Compute the two predicates at first-recovery times, independently of the engine."""
    entries = list(candidates(source))
    wanted = {r[0] for r in entries}
    states = {}
    windows = Windows()
    with source.open() as f:
        next(f)
        for index, row in enumerate(csv.reader(f)):
            state = windows.add(D(row[4]), D(row[5]))
            if index in wanted:
                states[index] = state
    return entries, states, index+1


def eligible(entries, states, arm):
    for i,day,stamp,close,room in entries:
        trend, volume = states[i]
        admit = (room and (arm in ("reference","volume") or trend)
                 and (arm in ("reference","trend") or volume))
        yield i,day,stamp,close,admit


def check_block(root, asset, year):
    folder = root/asset/str(year)
    entries, states, bars = filter_states(folder/"minutes.csv")
    unseen = (asset,year) in HOLDOUT
    if unseen:
        skipped = (folder/"omitted.txt").read_text().splitlines()
        require(bars==((date(year+1,1,1)-date(year,1,1)).days-len(skipped))*1440, folder)
    else:
        from research import count
        require(bars==count(asset,year), folder)
    rows = []
    for arm in ARMS:
        path = folder/arm/"session-repair"
        require(json.loads((folder/(arm+".json")).read_text())==document(asset,arm), (folder,arm))
        audit(path, asset, arm, eligible(entries,states,arm))
        metrics = summary(path, year, asset, expected_bars=bars)
        if arm=="reference":
            ref = metrics
            if not unseen:
                prior = next(r for r in read(ENTRY/"controls.csv")
                             if r["asset"]==asset and int(r["year"])==year and r["arm"]=="default")
                require(all(D(prior[k])==v for k,v in ref.items()), (folder,"reference changed"))
        n = metrics["trades"]
        # This is an equal-count expectation, not a resimulation of the account.
        edge = metrics["net"]-ref["net"]*n/ref["trades"] if ref["trades"] else None
        rows.append(dict(sample="unseen" if unseen else "seen", asset=asset, year=year,
                         arm=arm, bars=bars, **metrics,
                         net_per_trade=f'{metrics["net"]/n:.4f}' if n else "",
                         vs_equal_count=f"{edge:.4f}" if edge is not None else ""))
    print("Checked",asset,year,flush=True)
    return rows


def comparison_chart(rows):
    from charts import label, panel
    items = []
    grid = {(r["asset"], int(r["year"]), r["arm"]): r for r in rows if r["sample"]=="unseen"}
    titles = ("Reference", "Trend", "Volume", "Both", "Both at 20 bp")
    for j,title in enumerate(titles):
        items.append(label(226+j*155,105,title,16,"#213344","middle"))
    for i,(asset,year) in enumerate(HOLDOUT):
        y = 120+i*71
        items.append(label(26,y+35,f"{asset} {year}",16))
        for j,arm in enumerate(ARMS):
            row = grid[asset,year,arm]
            x = 226+j*155
            gain = D(row["net"])>0
            bg,ink = ("#d4f1e8","#085444") if gain else ("#f7eae3","#83361e")
            items.append(f'<rect x="{x-73}" y="{y}" width="146" height="64" rx="5" fill="{bg}"/>')
            value = f'{D(row["net_per_trade"]):+.2f}' if row["net_per_trade"] else "n/a"
            items.append(label(x,y+26,value,18,ink,"middle"))
            items.append(label(x,y+47,f'{row["trades"]} trades',13,"#405064","middle"))
    return panel("Unseen years  /  net USDT per completed trade",
                 "Each cell is a separate engine run. All fills cost 10 bp except the last column. Positive values are green.",
                 566,items)


def report(root):
    records = []
    omissions = []
    for a,y in HOLDOUT+SEEN:
        records.extend(check_block(root,a,y))
        if (a,y) in HOLDOUT:
            for day in (root/a/str(y)/"omitted.txt").read_text().splitlines():
                omissions.append(dict(asset=a,utc_date=day))
    save(root/"confirmation.csv", records)
    save(root/"omitted.csv", omissions)
    (root/"confirmation.svg").write_text(comparison_chart(records), encoding="utf-8")
    def unseen(arm):
        return [r for r in records if r["sample"]=="unseen" and r["arm"]==arm]
    print("Combined rule meets promotion criteria:", promote(unseen("reference"), unseen("both")))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out",type=Path,required=True)
    parser.add_argument("--cache",type=Path,default=Path("archive-cache"))
    parser.add_argument("--jobs",type=int,default=2)
    parser.add_argument("--sample",action="store_true",help="Use the existing ./session-catalog")
    parser.add_argument("--brake",action="store_true",help="Include the optional brake on the sample only")
    args = parser.parse_args()
    require(not args.brake or args.sample, "Brake is a separate sample check")
    root = args.out.resolve()
    root.mkdir(parents=True)
    if args.sample:
        trial(root, "BTC", "both", sample=True, with_brake=args.brake)
        return
    args.cache.mkdir(parents=True,exist_ok=True)
    with ThreadPoolExecutor(args.jobs) as pool:
        for asset,year in HOLDOUT+SEEN:
            catalog(root,args.cache,asset,year)
            folder = root/asset/str(year)
            futures = [pool.submit(trial,folder,asset,arm) for arm in ARMS]
            for item in futures:
                item.result()
    report(root)
    for name in ("confirmation.csv","omitted.csv","confirmation.svg"):
        require((root/name).read_text()==(ENTRY/name).read_text(), name+" changed")


if __name__=="__main__":
    main()
