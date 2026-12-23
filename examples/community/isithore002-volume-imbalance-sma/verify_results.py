"""Verify the actual paired results against the shipped engine reports."""
import argparse,csv,json,hashlib
from pathlib import Path
from decimal import Decimal as D
from datetime import datetime,timezone
p=argparse.ArgumentParser()
p.add_argument("--work",type=Path,required=True)
args=p.parse_args(); work=args.work.resolve(); package=Path(__file__).resolve().parent
def rows(path):
    with path.open(newline="",encoding="utf-8-sig") as f:return list(csv.DictReader(f))
def norm(path):
    result=json.loads(path.read_text(encoding="utf-8"),parse_float=D)
    for key in ("runStarted","runFinished","elapsedSeconds"):result.pop(key,None)
    return result
def time(s):return datetime.fromisoformat(s.replace("Z","+00:00"))
def stamp(t):return datetime.fromtimestamp(int(t["eventNs"])//1_000_000_000,timezone.utc)
tape=rows(work/"trades.csv")
assert hashlib.sha256((work/"trades.csv").read_bytes().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")).hexdigest()=="14a8b5f62dc50750701c658b4058f0c419e9362c858260ff135c145402d9d4d5"
dirs={v:work/"results"/f"{v}-1"/id for v,id in (("A","fixed-time-baseline"),("B","volume-imbalance"))}
fills={v:rows(d/"fills.csv") for v,d in dirs.items()}
timeline=sorted({stamp(t) for t in tape}|{time(f["EventTime"]) for fs in fills.values() for f in fs})
for v,d in dirs.items():
    r=norm(d/"result.json")
    assert r==norm(work/"results"/f"{v}-2"/d.name/"result.json")
    assert r==norm((package/"benchmark" if v=="A" else package)/"result.json")
    cash=D(1000);base=D(0);fees=D(0);peak=cash;dd=D(0);mark=None
    for at in timeline:
        for t in tape:
            if stamp(t)==at:mark=D(t["price"])
        for f in fills[v]:
            if time(f["EventTime"])==at:
                qty=D(f["LastQty"])*(1 if f["Side"]=="Buy" else -1)
                px=D(f["LastPx"]);fee=D(f["Commission"].split()[0]);assert fee==abs(qty)*px*D(".001")
                cash-=qty*px+fee;base+=qty;fees+=fee
                assert 0<=base<=D(".1")
        equity=cash+base*mark;peak=max(peak,equity);dd=max(dd,peak-equity)
    quote=next(c for c in r["currencies"] if c["currency"]=="USDT")
    assert quote["endingBalance"]==cash and base==0 and quote["totalCommissions"]==fees
    assert r["trades"]["openPositions"]==0
    assert all(o["Status"] in ("Filled","Canceled") for o in rows(d/"orders.csv"))
    print(v,"PASS", "cash",cash,"pnl",cash-D(1000),"fees",fees,"common drawdown",dd)
