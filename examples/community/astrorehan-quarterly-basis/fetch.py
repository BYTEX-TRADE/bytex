"""Create normalized daily CSVs for spot and individual quarterly contracts."""
import calendar
import csv
import hashlib
import io
import json
from datetime import date, timedelta
from pathlib import Path
import time
from urllib.request import urlopen
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent
DEST = ROOT / 'obj'
MANIFEST = set((ROOT / "hashes.txt").read_text().splitlines())
DAY = timedelta(days=1)


def contracts():
    for year in range(2021, 2027):
        for month in (3, 6, 9, 12):
            friday = date(year, month, calendar.monthrange(year, month)[1])
            friday -= (friday.weekday() - 4) % 7 * DAY
            if date(2021, 4, 1) <= friday < date(2026, 10, 1):
                yield friday


def read(url):
    for attempt in range(3):
        try:
            with urlopen(url, timeout=20) as res:
                return res.read()
        except OSError:
            if attempt == 2:
                raise
            time.sleep(1 + attempt)


def collect(symbol, expiry=None):
    start = expiry - 85*DAY if expiry else date(2021, 3, 1)
    end = expiry - 2*DAY if expiry else date(2026, 10, 1)
    rows = {}
    if expiry:
        months = sorted({(start + i*DAY).strftime('%Y-%m') for i in range((end-start).days)})
        for month in months:
            fn = f'{symbol}-1d-{month}.zip'
            raw = read(f'https://data.binance.vision/data/futures/um/monthly/klines/{symbol}/1d/{fn}')
            with ZipFile(io.BytesIO(raw)) as z:
                for r in csv.reader(io.StringIO(z.read(fn[:-3]+'csv').decode())):
                    if r and r[0].isdigit():
                        rows[int(r[0])] = r[1:6]
            time.sleep(.12)
    else:
        for k in range(0, (end-start).days, 1000):
            t = ((start + DAY*k) - date(1970,1,1)).days * 86400000
            last = (end - date(1970,1,1)).days * 86400000 - 1
            batch = json.loads(read(f'https://data-api.binance.vision/api/v3/klines?symbol={symbol}&interval=1d&startTime={t}&endTime={last}&limit=1000'))
            for r in batch:
                rows[r[0]] = r[1:6]
    normalized = []
    for i in range((end-start).days):
        day = start + DAY*i
        ts = (day-date(1970,1,1)).days*86400000
        if ts not in rows:
            raise ValueError(f'{symbol} missing {day}')
        normalized.append([day + DAY, *rows[ts]])
    path = DEST / (symbol + '.part')
    with path.open('w', newline='') as f:
        csv.writer(f, lineterminator='\n').writerows(normalized)
    record = f"{symbol} {len(normalized)} {hashlib.sha256(path.read_bytes()).hexdigest()}"
    if record not in MANIFEST:
        raise ValueError(f"Unrecognized data revision: {record}")
    path.replace(DEST / (symbol + '.csv'))
    print(record, flush=True)


if __name__ == '__main__':
    DEST.mkdir(exist_ok=True)
    for asset in ('BTC', 'ETH'):
        collect(asset + 'USDT')
        for expiry in contracts():
            collect(asset + 'USDT_' + expiry.strftime('%y%m%d'), expiry)
