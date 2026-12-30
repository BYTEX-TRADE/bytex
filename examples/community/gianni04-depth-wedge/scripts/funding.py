"""Realised 8 h funding of OKX BTC-USDT-SWAP for the first-of-month sample days (used by fetch_data.py).

Source: OKX's public monthly archive (one zip per instrument and UTC+8 calendar month). A month that OKX has not
archived yet (HTTP 404) is taken from the public REST endpoint funding-rate-history, field realizedRate, which only
reaches back about three months. A day D takes the events at D 00:00, 08:00 and 16:00 UTC.
"""
import csv, datetime as dt, io, json, os, sys, urllib.error, urllib.request, zipfile
from decimal import Decimal

HOUR = 3_600_000
INSTRUMENT = "BTC-USDT-SWAP"
AGENT = {"User-Agent": "Mozilla/5.0"}
ARCHIVE = "https://static.okx.com/cdn/okex/traderecords/swaprates/monthly/{y}{m}/BTC-USDT-SWAP-fundingrates-{y}-{m}.zip"
REST = "https://www.okx.com/api/v5/public/funding-rate-history?instId=BTC-USDT-SWAP&after={after}&limit=3"


def archive_url(date):
    y, m, _ = date.split("-")
    return ARCHIVE.format(y=y, m=m)


def day_events(date):
    d = dt.date.fromisoformat(date)
    start = int(dt.datetime(d.year, d.month, d.day, tzinfo=dt.timezone.utc).timestamp() * 1000)
    return [start + h * HOUR for h in (0, 8, 16)]


def archive_path(data_dir, vault, date):
    return os.path.join(data_dir, "funding_raw", vault, archive_url(date).rsplit("/", 1)[1])


def archive_rows(path):
    with zipfile.ZipFile(path) as z:
        text = z.read(z.namelist()[0]).decode("utf-8")
    rows = {}
    for r in csv.DictReader(io.StringIO(text)):
        if r["instrument_name"] != INSTRUMENT:
            sys.exit("unexpected instrument in funding file")
        rows[int(r["funding_time"])] = r["funding_rate"]
    return rows


def rest_rows(date):
    link = REST.format(after=day_events(date)[0] + 24 * HOUR)
    with urllib.request.urlopen(urllib.request.Request(link, headers=AGENT), timeout=60) as r:
        reply = json.load(r)
    if reply.get("code") != "0":
        sys.exit(f"OKX funding-rate-history refused the request for {date}: code {reply.get('code')}")
    return {int(x["fundingTime"]): x["realizedRate"] for x in reply["data"]}


def download_archive(data_dir, vault, date):
    """Path of the month's zip, or None when OKX has not published it."""
    path = archive_path(data_dir, vault, date)
    if os.path.exists(path):
        return path
    os.makedirs(os.path.dirname(path), exist_ok=True)
    try:
        with urllib.request.urlopen(urllib.request.Request(archive_url(date), headers=AGENT), timeout=60) as r:
            data = r.read(5_000_000)
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None
        raise
    with open(path + ".part", "wb") as f:
        f.write(data)
    os.replace(path + ".part", path)
    return path


def write_funding(data_dir, vault, dates, verify_file):
    """Writes <data_dir>/funding_<vault>.csv. verify_file(path, url) checks and records each archive.
    Prints counts only, never a rate. Returns (path, events)."""
    out = {}
    for date in dates:
        path = download_archive(data_dir, vault, date)
        if path is None:
            print(f"funding {date}: no monthly archive yet, using the REST history")
            rows = rest_rows(date)
        else:
            verify_file(path, archive_url(date))
            rows = archive_rows(path)
        for ts in day_events(date):
            if ts not in rows:
                sys.exit(f"funding missing for {date} at {ts}")
            out[ts] = format(Decimal(rows[ts]), "f")  # same value; OKX writes tiny rates as 1.2E-6
    target = os.path.join(data_dir, f"funding_{vault}.csv")
    with open(target, "w", newline="") as f:
        f.write("timestamp,rate\n")
        f.writelines(f"{ts},{out[ts]}\n" for ts in sorted(out))
    print(f"{target}: {len(out)} events")
    return target, len(out)
