"""Summarize actual positions, including the effect of a few large winners."""
import argparse
from decimal import Decimal as D
from pathlib import Path
from statistics import median

from regime import DEV, TEST, OUTPUT, describe, intervals, pnl
from research import read, save
from study import ENTRY, require


def annual(root,sample,blocks,year,arm):
    positions,normalized = [],[]
    for a,y in blocks:
        if y!=year:
            continue
        path = root/sample/a/str(y)/("daily-"+arm)/"session-repair"
        group = read(path/"positions.csv")
        orders = [r for r in read(path/"orders.csv") if r["Side"]=="Buy"]
        require(len(orders)==len(group),path)
        for p,order in zip(group,orders):
            require(order["CreatedTime"]==p["TsOpened"],order)
            amount = D(order["ExecutedQuoteNotional"].split()[0])
            normalized.append(pnl(p)*10000/amount)
        positions.extend(group)
    values = list(map(pnl,positions))
    return dict(sample=sample,year=year,arm=arm,trades=len(values),net=sum(values),
                mean_bp=round(sum(normalized)/len(values),5) if values else "",
                median_bp=round(median(normalized),5) if values else "",
                **describe(positions))


def chart(rows):
    years = [r for r in rows if r["arm"]=="base" and r["sample"]=="dev"]
    out = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 900 392" role="img" aria-labelledby="title desc">',
           '<title id="title">Why the original alignment result changed</title>',
           '<desc id="desc">In 2023 the trades reaching the time exit earned more. Total stop losses also grew.</desc>',
           '<rect width="900" height="392" rx="14" fill="#f5f8fb"/>',
           '<g font-family="system-ui, sans-serif" font-size="15" fill="#172e46">']

    def label(x,y,txt,size=15,bold=400,anchor="start"):
        out.append(f'<text x="{x}" y="{y}" font-size="{size}" font-weight="{bold}" text-anchor="{anchor}">{txt}</text>')

    label(30,42,"Where the change in P&amp;L came from",26,700)
    label(30,72,"No profit target  ·  2% stop  ·  account brake  ·  BTC, ETH and SOL combined",16)
    label(220,120,"Stop exits",16,650,"middle")
    label(525,120,"Time exits",16,650,"middle")
    label(864,120,"Net USDT",16,650,"end")
    zero = 355
    out.append(f'<path d="M{zero} 130V316" stroke="#6f8299"/>')
    for i,row in enumerate(years):
        y = 150+94*i
        label(30,y+24,row["year"],20,700)
        label(30,y+52,f'{row["trades"]} trades',13)
        for field,color in (("stop_net","#b14336"),("timeout_net","#067561")):
            val = D(row[field])
            width = float(abs(val))*0.021
            x = zero-width if val<0 else zero
            out.append(f'<rect x="{x:.2f}" y="{y}" width="{width:.2f}" height="36" fill="{color}"/>')
            xpos = zero-13 if val<0 else zero+13
            out.append(f'<text x="{xpos}" y="{y+24}" fill="white" font-size="16" font-weight="600" text-anchor="{"end" if val<0 else "start"}">{val:+,.0f}</text>')
        label(zero-12,y+59,f'{row["stops"]} stops',14,400,"end")
        label(zero+12,y+59,f'{int(row["trades"])-int(row["stops"])} time exits',14)
        label(864,y+25,f'{D(row["net"]):+,.2f}',21,700,"end")
    label(30,361,"Amounts include modeled costs. Each asset-year starts separately. Bar labels are rounded to whole USDT.",14)
    return "\n".join(out+["</g></svg>",""])



def fixed_horizon(root,sample,blocks):
    """Diagnostic marks only. These do not execute stops, orders or position sizing."""
    trend,other = [],[]
    positive = 0
    for asset,year in blocks:
        rows = read(root/sample/asset/str(year)/"signals.csv")
        marked = [(r["entry"][:7],D(r["net_bp"])) for r in rows
                  if r["state"]=="trend" and r["net_bp"]]
        positive += sum(v for _,v in marked)>0
        trend.extend(marked)
        other.extend((r["entry"][:7],D(r["net_bp"])) for r in rows
                     if r["state"]=="other" and r["net_bp"])
    level,difference = intervals({"trend":trend,"ready":other},{y for _,y in blocks})
    values = sorted(v for _,v in trend)
    print(sample,"48h trend marks in bp",len(values),"positive blocks",positive,
          "mean",round(sum(values)/len(values),3),"median",median(values),
          "ex top 3 mean",round(sum(values[:-3])/(len(values)-3),3),
          "interval",level,"paired vs other",difference)



def concentration(root):
    trades = []
    for asset,year in TEST:
        path = root/"test"/asset/str(year)/"daily-trend"/"session-repair"
        for row in read(path/"positions.csv"):
            trades.append((pnl(row),asset,year,row["TsOpened"]))
    trades.sort(reverse=True)
    print("Three largest holdout wins",trades[:3])
    for asset in sorted({a for a,_ in TEST}):
        print("Excluding",asset,sum(net for net,a,_,_ in trades if a!=asset))


def main():
    p = argparse.ArgumentParser()
    p.add_argument("root",type=Path)
    args = p.parse_args()
    concentration(args.root)
    for sample,blocks in (("dev",DEV),("test",TEST)):
        fixed_horizon(args.root,sample,blocks)
    rows = [annual(args.root,sample,blocks,year,arm) for sample,blocks in (("dev",DEV),("test",TEST))
            for year in sorted({y for _,y in blocks}) for arm in OUTPUT]
    save(args.root/"annual.csv",rows)
    (args.root/"exits.svg").write_text(chart(rows))
    for local,expected in (("annual.csv","regime-annual.csv"),("exits.svg","regime-exits.svg")):
        if (ENTRY/expected).exists():
            require((ENTRY/expected).read_text()==(args.root/local).read_text(),expected)
    print("Verified annual attribution and exit chart")


if __name__=="__main__":
    main()
