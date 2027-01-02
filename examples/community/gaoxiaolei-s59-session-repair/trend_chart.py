"""Render a signed net-per-trade chart directly from the two published samples."""
from decimal import Decimal as D
from trend import ENTRY, RULES, SAMPLES, read


def chart(rows):
    metrics = {}
    for sample,blocks in SAMPLES.items():
        for rule in RULES:
            for arm in ("brake","uncapped_target"):
                group = [r for r in rows if (r["asset"],int(r["year"])) in blocks
                         and r["rule"]==rule and r["arm"]==arm]
                assert len(group)==len(blocks)
                metrics[sample,rule,arm] = sum(D(r["net"]) for r in group)/sum(int(r["trades"]) for r in group)
    span = max(abs(float(n)) for n in metrics.values())
    out = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 940 500" role="img" aria-labelledby="title desc">',
           '<title id="title">Net USDT per trade with the account brake</title>',
           '<desc id="desc">Bars left of zero are losses. Both variants keep a 2% stop and a 48-hour time exit.</desc>',
           '<rect width="940" height="500" rx="16" fill="#f6f8fb"/>',
           '<g font-family="system-ui, sans-serif" fill="#152941" font-size="15">']

    def label(x,y,text,size=15,weight=400,anchor="start"):
        out.append(f'<text x="{x}" y="{y}" font-size="{size}" font-weight="{weight}" text-anchor="{anchor}">{text}</text>')

    label(28,40,"Average net USDT per trade",26,700)
    label(28,69,"Same position limits, equity brake, 2% stop and 192-bar timeout. Costs included.",16)
    for i,(color,text) in enumerate((("#315b9c","4% profit target"),("#08796c","No profit target (exploratory)"))):
        x = 30+225*i
        out.append(f'<rect x="{x}" y="91" width="15" height="15" rx="3" fill="{color}"/>')
        label(x+24,104,text)
    for j,(sample,title) in enumerate((("dev","Development  ·  2022–23"),("test","Holdout  ·  2024–25"))):
        zero = 365+380*j
        label(zero,148,title,17,650,"middle")
        out.append(f'<path d="M{zero} 172V437" stroke="#9aaabc"/>')
        label(zero,169,"0",12,400,"middle")
        for i,(rule,title) in enumerate(zip(RULES,("Compression","Pullback","Alignment"))):
            y = 190+92*i
            if j==0:
                label(28,y+20,title,16,600)
            for k,(arm,color) in enumerate((("brake","#315b9c"),("uncapped_target","#08796c"))):
                val = metrics[sample,rule,arm]
                dx = float(val)*112/span
                top = y+26*k
                out.append(f'<rect x="{zero+min(dx,0):.2f}" y="{top}" width="{abs(dx):.2f}" height="18" fill="{color}"/>')
                label(round(zero+dx+(7 if dx>=0 else -7)),top+14,f"{val:+.2f}",14,550,"start" if dx>=0 else "end")
    label(28,472,"Pooled by trade across separate annual accounts. Historical simulation only.",14)
    return "\n".join(out+["</g></svg>"])


if __name__=="__main__":
    print(chart(read(ENTRY/"trend-runs.csv")))
