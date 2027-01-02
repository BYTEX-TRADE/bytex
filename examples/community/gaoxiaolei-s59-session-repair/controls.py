"""Reproduce the execution controls from the repository root."""
import argparse
import csv
from datetime import datetime, timezone
import json
import itertools
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal as D
from pathlib import Path

from research import atr_signals, buys, BASE, ASSETS, YEARS, strategy, run, read, save, summary, prepare
from study import ENTRY, require


def covers(high, close, side_bp=D(10)):
    return (high-close)*10000 >= close*(2*side_bp+5)


def portable(asset="BTC", fees=True, rest=True):
    doc = strategy(asset, BASE, "veto")
    doc["description"] = "First confirmed recovery only. Check volatility, room to the session high and post-loss cooldown."
    edges, nodes = doc["edges"], doc["nodes"]
    edges.remove({"from":"safe:out", "to":"enter:trigger"})

    def wire(a, b):
        edges.append({"from":a, "to":b})

    nodes.append({"id":"admit", "type":"cond.all"})
    wire("safe:out", "admit:a")
    if fees:
        doc["parameters"].append({"name":"roomPct", "type":"decimal", "label":"Minimum room (%)",
                                  "value":"0.25", "min":"0", "max":"10", "step":"0.01"})
        nodes.extend([
            {"id":"room", "type":"ind.distance", "params":{"unit":"percent"}},
            {"id":"affordable", "type":"cond.compare",
             "params":{"op":"gte", "value":{"$param":"roomPct"}}}])
        wire("day:high", "room:value")
        wire("bars:close", "room:reference")
        wire("room:value", "affordable:a")
        wire("affordable:out", "admit:b")
    if rest:
        nodes.append({"id":"rest", "type":"risk.cooldown",
                      "params":{"bars":1440, "afterAnyClose":False}})
        wire("rest:ok", "admit:c" if fees else "admit:b")
    wire("admit:out", "enter:trigger")
    return doc


def limit_bid(asset):
    """Keep the no-rest signals fixed. Bid one nominal round-trip fee below the close."""
    doc = portable(asset, rest=False)
    order = next(n for n in doc["nodes"] if n["id"]=="enter")["params"]
    order.update(orderType="limit", offset={"unit":"percent", "value":"0.2"}, cancelAfterBars=30)
    return doc


def trial(folder, asset, arm, plugins=None, catalog=None):
    cfg = json.loads((ENTRY/"backtest.json").read_text().replace("BTCUSDT", asset+"USDT"))
    cfg["data"][0]["catalogPath"] = str(catalog or folder/"catalog")
    require(arm in (*ARMS, "limit"), arm)
    doc = limit_bid(asset) if arm=="limit" else portable(asset, fees=arm!="no_room", rest=arm!="no_rest")
    if arm == "brake":
        doc = brake(doc)
    if arm == "stress":
        cfg["venues"][0]["feeModel"] = {"kind":"percent", "rate":0.002}
    destination = folder/(arm+".json")
    destination.write_text(json.dumps(doc))
    cfg["strategies"][0]["payload"]["documentPath"] = str(destination)
    config = folder/(arm+"-config.json")
    config.write_text(json.dumps(cfg))
    prefix = ["--plugins", plugins] if arm == "brake" else []
    run(*prefix, "backtest", "--config", config, "--output", folder/arm)
    print(asset, folder.name, arm, flush=True)


def brake(doc):
    """Wire the closed-equity brake after normal engine sizing, before order submission."""
    doc["requires"] = [{"prefix":"sessionrepair", "package":"SessionBrake", "minVersion":"1.0"}]
    sizing = next(n for n in doc["nodes"] if n["id"]=="enter")["params"]["sizing"]
    doc["nodes"].extend([
        {"id":"cap", "type":"risk.sizing", "params":{"sizing":sizing}},
        {"id":"brake", "type":"sessionrepair.brake"},
        {"id":"approved", "type":"cond.all"}])
    doc["edges"].remove({"from":"admit:out", "to":"enter:trigger"})
    doc["edges"].extend({"from":a, "to":b} for a,b in [
        ("bars:close", "cap:entry"), ("cap:quantity", "brake:capped"),
        ("admit:out", "approved:a"), ("brake:allow", "approved:b"),
        ("approved:out", "enter:trigger"), ("brake:size", "enter:quantity")])
    return doc


ARMS = ("default", "no_room", "no_rest", "stress", "brake")


def candidates(path):
    """Independently scan completed candles, including gaps in the UTC calendar."""
    def bars():
        with path.open() as f:
            next(f)
            for t,o,h,lo,c,_ in csv.reader(f):
                yield int(t), D(o), D(h), D(lo), D(c)
    hits = set(atr_signals(bars()))
    previous = None
    for i,(stamp,_,h,_,close) in enumerate(bars()):
        day = (stamp-1)//86400000
        high = h if day != previous else max(h, high)
        previous = day
        if stamp in hits:
            yield i, day, stamp, close, covers(high, close)


def audit(path, asset, arm, entries, *, step=1, stress=False):
    orders = [o for o in read(path/"orders.csv") if o["Side"]=="Buy"]
    rate = D("0.002" if stress or arm=="stress" else "0.001")
    for fill in read(path/"fills.csv"):
        expected = D(fill["LastQty"])*D(fill["LastPx"])*rate
        fee = D(fill["Commission"].split()[0])
        require(abs(fee-expected)<=D("0.000000005"), (path, fill))
    trades = read(path/"positions.csv")
    actual = buys(path)
    require(len(trades)==len(orders), path)
    equity = peak = D(100000)
    cursor = streak = resume = cooldown = halved = paused = halted = 0
    for i,day,t,close,room in entries:
        if (not room and arm!="no_room") or (i<cooldown and arm!="no_rest"):
            continue
        scale = D(1)
        if arm=="brake":
            dd = 1-equity/peak
            if dd>=D(".01"):
                halted += 1
                continue
            if day<resume:
                paused += 1
                continue
            if dd>=D(".005"):
                scale = D(".5")
                halved += 1
        require(actual[cursor:cursor+1]==[t], (path, cursor, t, actual[cursor:cursor+1]))
        p = trades[cursor]
        cap = min({"BTC":D(".05"), "ETH":1, "SOL":20, "BNB":10, "LTC":20,
                   "XRP":2000, "ADA":2000}[asset], equity*D(".05")/close, 5000/close)
        size = (cap*scale).quantize(D(".000001"), rounding="ROUND_DOWN")
        require(D(orders[cursor]["Quantity"])==size, (path, cursor, size, orders[cursor]["Quantity"]))
        net = D(p["RealizedPnl"].split()[0])
        equity += net
        peak = max(peak, equity)
        exit_time = datetime.fromisoformat(p["TsClosed"][:19]).replace(tzinfo=timezone.utc)
        exit_ms = int(exit_time.timestamp())*1000
        if net < 0:
            # Stop exits precede this bar's evaluation. A time exit fills after it.
            cooldown = i+(exit_ms-t)//(60000*step)+1440//step+(p["ExitReason"]=="market")
        streak = streak+1 if net<0 else 0
        if streak==3:
            resume = (exit_ms-1)//86400000+3
            streak = 0
        cursor += 1
    require(cursor==len(actual), (path,cursor,len(actual)))
    return dict(halved=halved, paused=paused, halted=halted)


def compare_execution(folder, asset, year):
    """Use identical signals. Separate changed trades from missed trades."""
    from research import daily
    market = folder/"no_rest/session-repair"
    bid = folder/"limit/session-repair"
    require(buys(bid)==buys(market), (asset, year, "Different opportunities"))
    signals = [o for o in read(market/"orders.csv") if o["Side"]=="Buy"]
    orders = [o for o in read(bid/"orders.csv") if o["Side"]=="Buy"]
    tick = D(".0001" if asset=="SOL" else ".01")
    canceled = 0
    for ref,order in zip(signals,orders):
        limit = D(order["Price"])
        require(abs(limit-D(ref["SizingReferencePrice"])*D(".998"))<=tick, order)
        elapsed = datetime.fromisoformat(order["TsLast"][:19])-datetime.fromisoformat(order["CreatedTime"][:19])
        require(order["Type"]=="Limit" and 0 < elapsed.total_seconds() <= 1800, order)
        if order["Status"]=="Canceled":
            require(elapsed.total_seconds()==1800 and D(order["FilledQuantity"])==0, order)
            canceled += 1
        else:
            require(order["Status"]=="Filled" and D(order["AvgPx"])<=limit, order)
    left = daily(read(market/"positions.csv"))
    right = daily(read(bid/"positions.csv"))
    require(right.keys()<=left.keys() and len(right)+canceled==len(left)==len(orders), folder)
    missed = sum(left[k] for k in left.keys()-right.keys())
    change = sum(right[k]-left[k] for k in right)
    metrics = summary(bid, year, asset)
    require(metrics["net"]-sum(left.values())==change-missed, folder)
    return dict(asset=asset, year=year, attempts=len(orders), canceled=canceled, **metrics,
                market_net=sum(left.values()), shared_delta=change, missed_market_net=missed)


def execution(work):
    rows = [compare_execution(work/a/str(y),a,y) for a,y in itertools.product(ASSETS, YEARS)]
    save(work/"execution.csv", rows)


def report(work):
    baseline = {(r["asset"],int(r["year"])): r for r in read(ENTRY/"markets.csv") if r["variant"]=="plain"}
    rows = []
    for asset,year in itertools.product(ASSETS, YEARS):
        folder = work/asset/str(year)
        entries = list(candidates(folder/"minutes.csv"))
        base = baseline[asset, year]
        for arm in ARMS:
            path = folder/arm/"session-repair"
            s = summary(path, year, asset)
            checks = audit(path, asset, arm, entries)
            matched = s["net"]-D(base["net"])*s["trades"]/D(base["trades"])
            rows.append(dict(asset=asset, year=year, arm=arm, **s, **checks,
                             vs_equal_count=f"{matched:.2f}"))
        print("Audited", asset, year, flush=True)
    save(work/"controls.csv", rows)


def cost_chart(work):
    from charts import bars
    base = [r for r in read(ENTRY/"markets.csv") if r["variant"]=="plain"]
    updated = read(work/"controls.csv")
    columns = []
    for name, color, arm in (("Original", "#344964", "plain"), ("Default", "#087660", "default"),
                             ("Default + brake", "#92512f", "brake")):
        totals = [sum(D(r["fees"]) for r in base+updated
                      if r["asset"]==asset and r.get("arm", r.get("variant"))==arm) for asset in ASSETS]
        columns.append((name, color, totals))
    chart = bars("Commissions paid  /  USDT", "Sum of five independent runs per market, Jan 2022 to Nov 2026. All fills pay 10 bp.",
                 ASSETS, columns)
    (work/"costs.svg").write_text(chart, encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--cache", type=Path, default=Path("archive-cache"))
    parser.add_argument("--jobs", type=int, default=2)
    parser.add_argument("--sample", action="store_true", help="Run the brake on ./session-catalog")
    args = parser.parse_args()
    root = args.out.resolve()
    plugins = ENTRY/"Brake/bin/Release/net10.0"
    require((plugins/"SessionBrake.dll").exists(), "Build Brake first")
    require(portable()==json.loads((ENTRY/"strategy.json").read_text()), "Document mismatch")
    root.mkdir(parents=True)
    if args.sample:
        trial(root, "BTC", "brake", plugins, Path("session-catalog").resolve())
        return
    args.cache.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(args.jobs) as pool:
        for asset,year in itertools.product(ASSETS, YEARS):
            prepare(root, args.cache, asset, year)
            list(pool.map(lambda arm: trial(root/asset/str(year), asset, arm, plugins), (*ARMS, "limit")))
    report(root)
    execution(root)
    cost_chart(root)
    require((root/"costs.svg").read_text()==(ENTRY/"costs.svg").read_text(), "Chart changed")
    require((root/"execution.csv").read_text()==(ENTRY/"execution.csv").read_text(), "Execution changed")
    require((root/"controls.csv").read_text()==(ENTRY/"controls.csv").read_text(), "Controls changed")


if __name__=="__main__":
    main()
