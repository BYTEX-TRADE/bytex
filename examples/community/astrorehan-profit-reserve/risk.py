"""Build a monthly view and measure drawdown on two different clocks."""
from collections import deque
import csv
from datetime import datetime, timedelta
from decimal import Decimal as D
from statistics import median
from scenarios import EX

obj = EX / "obj"
paths = {}


def profile(case):
    monthly = {}
    peaks = deque()
    high, worst, rolling, bottom = D(0), D(0), D(0), None
    with (obj / case / "profit-reserve/equity_USDT.csv").open() as stream:
        for row in csv.DictReader(stream):
            stamp = datetime.fromisoformat(row["Timestamp"])
            equity = D(row["Equity"])
            while peaks and (stamp - peaks[0][0]).total_seconds() > 30 * 86400:
                peaks.popleft()
            while peaks and equity >= peaks[-1][1]:
                peaks.pop()
            peaks.append((stamp, equity))
            high = max(high, equity)
            draw = 100 * (high - equity) / high
            recent = 100 * (peaks[0][1] - equity) / peaks[0][1]
            if recent > rolling:
                rolling, bottom = recent, row["Timestamp"]
            worst = max(worst, draw)
            month = (stamp - timedelta(microseconds=1)).strftime("%Y-%m")
            monthly[month] = equity / 100000, max(draw, monthly.get(month, (0, 0))[1])
    print(case, f"full {worst:.4f}%, trailing 30 days {rolling:.4f}%", bottom)
    return monthly


for case in ("unreserved", "btc", "btc60", "btc80", "mix40"):
    paths[case] = profile(case)

with (obj / "rolling.csv").open() as f:
    trials = list(csv.DictReader(f))
assert len(trials) == 1260
for lag in (1, 6, 12):
    for fraction in (0, 20, 40, 60, 80):
        rows = [r for r in trials if int(r["lag_hours"]) == lag and int(r["reserve_pct"]) == fraction]
        draws = {r["start"]: D(r["max_dd_pct"]) for r in rows}
        values = {r["start"]: D(r["ending_usdt"]) for r in rows}
        assert len(draws) == 84
        if fraction == 0:
            base, control = draws, values
        print(lag, fraction, "median drawdown", median(draws.values()), "median cash", median(values.values()),
              "lower DD", sum(v < base[t] for t, v in draws.items()),
              "ties", sum(v == base[t] for t, v in draws.items()),
              "higher cash", sum(v > control[t] for t, v in values.items()))

# Show month-end equity and the deepest hourly drawdown within each month.
names = [("unreserved", "No reserve", "#75618f"), ("btc", "40% reserve", "#006e68"),
         ("btc60", "60% reserve", "#af500c")]
svg = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 920 486" font-family="sans-serif" font-size="14">',
       '<title>BTC cash account growth and hourly drawdown by reserve fraction</title>',
       '<rect width="920" height="486" fill="#fff"/>']


def label(x, y, value, color="#263446", align="start"):
    svg.append(f'<text x="{x}" y="{y}" fill="{color}" text-anchor="{align}">{value}</text>')


months = list(paths["btc"])
for i, (_, name, color) in enumerate(names):
    label(76 + i * 175, 28, name, color)
for index, top, height, scale, ticks, title in [
    (0, 67, 176, 20, 5, "Account value at each month end, multiples of starting cash"),
    (1, 308, 130, 40, 10, "Deepest hourly drawdown each month, relative to the all-time peak")]:
    label(76, top - 12, title)
    for tick in range(0, scale + 1, ticks):
        y = top + height * (1 - tick / scale if index == 0 else tick / scale)
        label(61, y + 5, str(tick) + ("×" if index == 0 else "%"), align="end")
        svg.append(f'<path d="M76 {y}H884" stroke="#dce4e9"/>')
    for case, _, color in names:
        points = []
        for i, month in enumerate(months):
            v = paths[case][month][index] / scale
            assert 0 <= v <= 1
            x = 76 + 808 * i / (len(months) - 1)
            y = top + height * float(1 - v if index == 0 else v)
            points.append(f"{x:.1f},{y:.1f}")
        svg.append(f'<polyline points="{" ".join(points)}" fill="none" stroke="{color}" stroke-width="2.2"/>')
for i, month in enumerate(months):
    if month.endswith("-01"):
        label(76 + 808 * i / (len(months) - 1), 466, month[:4], align="middle")
(obj / "paths.svg").write_text("\n".join(svg) + "\n</svg>\n")
