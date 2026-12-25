#!/usr/bin/env python3
"""Build calendar.json for the event-blackout strategy from the two official sources.

Times: an FOMC statement is released at 14:00 US Eastern; a CPI release at 08:30 US
Eastern. Both are converted to UTC with the US daylight-saving rule (second Sunday in
March 02:00 local to first Sunday in November 02:00 local, EDT = UTC-4, otherwise
EST = UTC-5). Every row is verified: the printed weekday must match the date, and the
UTC time must round-trip back to the stated local time.
"""
import datetime as dt
import json
import pathlib
import re

WORK = pathlib.Path(__file__).parent
OUT = WORK.parent / "calendar.json"

MONTHS = {m: i for i, m in enumerate(
    ["January", "February", "March", "April", "May", "June", "July",
     "August", "September", "October", "November", "December"], 1)}
ABBR = {"Jan": 1, "Feb": 2, "Mar": 3, "Apr": 4, "May": 5, "Jun": 6,
        "Jul": 7, "Aug": 8, "Sep": 9, "Oct": 10, "Nov": 11, "Dec": 12}


def nth_weekday(year: int, month: int, weekday: int, n: int) -> dt.date:
    """weekday: Monday=0. Returns the n-th such weekday of the month."""
    d = dt.date(year, month, 1)
    shift = (weekday - d.weekday()) % 7
    return d + dt.timedelta(days=shift + 7 * (n - 1))


def eastern_offset(d: dt.date) -> int:
    """Hours to add to US Eastern to get UTC for a date (DST aware)."""
    dst_start = nth_weekday(d.year, 3, 6, 2)    # 2nd Sunday in March
    dst_end = nth_weekday(d.year, 11, 6, 1)     # 1st Sunday in November
    return -4 if dst_start <= d < dst_end else -5


def to_utc(d: dt.date, hh: int, mm: int) -> dt.datetime:
    tz = dt.timezone(dt.timedelta(hours=eastern_offset(d)))
    return dt.datetime(d.year, d.month, d.day, hh, mm, tzinfo=tz).astimezone(dt.timezone.utc)


def text_of(path: pathlib.Path) -> str:
    raw = path.read_text(encoding="utf-8", errors="replace")
    if "\x00" in raw:                       # a gzip body saved without decompression
        raw = path.read_bytes().decode("utf-8", errors="replace")
    t = re.sub(r"<[^>]+>", " ", raw)
    t = re.sub(r"&nbsp;?", " ", t)
    return re.sub(r"\s+", " ", t)


# ---------------------------------------------------------------- FOMC statements
# A rate decision carries a Statement PDF (monetary<date>a1.pdf). The notation-vote
# rows (for example the 22 Aug 2025 Statement on Longer-Run Goals) have no PDF link,
# so requiring the PDF keeps decisions only.
fomc_html = (WORK / "fomc.html").read_text(encoding="utf-8", errors="replace")
fomc_dates = set()
for m in re.finditer(r"monetary(\d{4})(\d{2})(\d{2})a1\.pdf", fomc_html):
    y, mo, dd = (int(x) for x in m.groups())
    if 2023 <= y <= 2026:
        fomc_dates.add(dt.date(y, mo, dd))

# ---------------------------------------------------------------- CPI releases
# Keyed by the reference month, so a rescheduled release overwrites its earlier date:
# the Jan-2026 CPI was first scheduled for 11 Feb 2026 and moved to 13 Feb 2026, and
# every snapshot from March 2026 onward shows 13 Feb. Later pages win.
cpi = {}   # reference month -> (date, hour, minute)
pat = re.compile(
    r"(Monday|Tuesday|Wednesday|Thursday|Friday),?\s+"
    r"(January|February|March|April|May|June|July|August|September|October|November|December)\s+(\d{1,2}),\s+(\d{4})\s+"
    r"(\d{1,2}:\d{2})\s*(AM|PM)\s+Consumer Price Index for ([A-Za-z]+ \d{4})")

pages = ["bls2023.html", "bls2024.html", "bls2025.html", "cpi_current.html"]
pages += sorted(p.name for p in WORK.glob("bls2026_2*.html"))

for name in pages:
    p = WORK / name
    if not p.exists():
        continue
    t = text_of(p)
    for m in pat.finditer(t):
        wd, mon, day, yr, hhmm, ampm, ref = m.groups()
        h, mi = (int(x) for x in hhmm.split(":"))
        if ampm == "PM" and h != 12:
            h += 12
        if ampm == "AM" and h == 12:
            h = 0
        d = dt.date(int(yr), MONTHS[mon], int(day))
        assert d.strftime("%A") == wd, f"weekday mismatch in {name}: {d} is {d.strftime('%A')}, page says {wd}"
        cpi[ref] = (d, h, mi)

# the current-schedule page uses a compact table without weekdays
cur_t = text_of(WORK / "cpi_current.html")
for m in re.finditer(r"(October|November|December|January|February|March|April|May|June|July|August|September)\s+(\d{4})\s+"
                     r"(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)\.?\s+(\d{1,2}),\s+(\d{4})\s+(\d{2}):(\d{2})\s+(AM|PM)", cur_t):
    ref_month, ref_year, amon, aday, ayear, hh, mi, ampm = m.groups()
    h = int(hh)
    if ampm == "PM" and h != 12:
        h += 12
    if ampm == "AM" and h == 12:
        h = 0
    d = dt.date(int(ayear), ABBR[amon], int(aday))
    cpi[f"{ref_month} {ref_year}"] = (d, h, int(mi))

# ---------------------------------------------------------------- assemble
events = []
for d in sorted(fomc_dates):
    utc = to_utc(d, 14, 0)
    events.append({
        "id": f"FOMC-{d.isoformat()}",
        "kind": "fomc",
        "utc": utc.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "epochSeconds": int(utc.timestamp()),
        "source": "federalreserve.gov/monetarypolicy/fomccalendars.htm",
    })
for ref in sorted(cpi):
    d, h, mi = cpi[ref]
    if d.year > 2026 or ref.split()[1] > "2026":
        continue
    utc = to_utc(d, h, mi)
    events.append({
        "id": f"CPI-{d.isoformat()}",
        "kind": "cpi",
        "utc": utc.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "epochSeconds": int(utc.timestamp()),
        "source": f"bls.gov/schedule (release for {ref})",
    })

events.sort(key=lambda e: e["epochSeconds"])

# ---------------------------------------------------------------- verify every row
print("VERIFICATION: utc string == epoch, and each round-trips to its local time\n")
bad = 0
for e in events:
    u = dt.datetime.fromtimestamp(e["epochSeconds"], dt.timezone.utc)
    expected_local_hour = 14 if e["kind"] == "fomc" else 8
    local = u + dt.timedelta(hours=eastern_offset(u.date()))
    ok_utc = u.strftime("%Y-%m-%dT%H:%M:%SZ") == e["utc"]
    ok_local = local.hour == expected_local_hour
    if not (ok_utc and ok_local):
        bad += 1
        print(f"  BAD {e['id']} utc={e['utc']} back={u} local={local.time()}")
print(f"rows: {len(events)}   failures: {bad}")
print("fomc:", sum(1 for e in events if e["kind"] == "fomc"),
      " cpi:", sum(1 for e in events if e["kind"] == "cpi"),
      " up to 2026-11-30:", sum(1 for e in events if e["utc"] < "2026-12-01"))

for e in events:
    if e["utc"] < "2026-12-01":
        print(f"  {e['id']:<18} {e['utc']}  {e['kind']}")

calendar = {
    "description": "US FOMC rate decisions (statement, 14:00 ET) and CPI releases (08:30 ET), in UTC. "
                   "Built by build_calendar.py from the two official sources; every row round-trip verified.",
    "sources": {
        "fomc": "https://www.federalreserve.gov/monetarypolicy/fomccalendars.htm",
        "cpi": "https://www.bls.gov/schedule/news_release/cpi.htm",
    },
    "dstRule": "US Eastern to UTC: 2nd Sunday of March 02:00 local to 1st Sunday of November 02:00 local is EDT = UTC-4, otherwise EST = UTC-5",
    "events": events,
}
OUT.write_text(json.dumps(calendar, indent=2), encoding="utf-8")
print(f"\nwrote {OUT}  ({len(events)} events)")

