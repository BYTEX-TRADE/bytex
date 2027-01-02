"""Rebuild the six-hour comparison from the checked event table."""
from charts import label, panel
from research import read
from study import ENTRY


def figure(rows):
    x = lambda value: 555+value*4.6
    items = []
    for bp in range(-60,81,20):
        color = "#34485b" if bp==0 else "#dae5ef"
        items.append(f'<path d="M{x(bp)} 130 V514" stroke="{color}"/>')
        items.append(label(x(bp),116,f"{bp:+}" if bp else "0",13,"#415972","middle"))
    for j,(name,ink) in enumerate((("2022–23  Development","#116881"),("2024–25  Held out","#a44b27"))):
        items.append(label(26+258*j,88,name,15,ink))
    for i,(group,title) in enumerate((("all","All failed recoveries"),("rising","Higher prior low"),
                                      ("other","Flat or lower prior low"),("early","Insufficient history"))):
        y = 170+i*96
        items.append(label(26,y,title,16))
        for j,(sample,ink) in enumerate((("dev","#116881"),("test","#a44b27"))):
            r = next(v for v in rows if v["event"]=="failure" and v["structure"]==group
                     and v["horizon"]=="360" and v["sample"]==sample)
            lo,mid,hi = [x(float(r[k])) for k in ("down_bp_lo","down_bp","down_bp_hi")]
            cy = y-15+30*j
            items.append(f'<path d="M{lo:.1f} {cy} H{hi:.1f}" stroke="{ink}" stroke-width="3"/>')
            items.append(f'<circle cx="{mid:.1f}" cy="{cy}" r="6" fill="{ink}"/>')
            items.append(label(hi+11,cy+5,f"{float(r['down_bp']):+.2f}",14,ink))
    items.append(label(26,545,"Negative values indicate a rebound. Each interval crosses zero. The samples differ in both asset and year.",14))
    return panel("Six hours after failure  /  Does the decline continue?",
                 "Positive = further decline in basis points. Dots show gross means. Lines show 95% month-bootstrap intervals.",
                 570,items)


if __name__=="__main__":
    print(figure(read(ENTRY/"structure-events.csv")),end="")
