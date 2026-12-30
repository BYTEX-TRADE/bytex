"""Aggregates one Tardis OKX BTC-USDT-SWAP day to a causal 30 s grid (used by fetch_data.py).

Grid point T covers (T-30s, T] on the exchange `timestamp`, T = D 00:00:30 .. D+1 00:00:00.
Book = last snapshot of the interval. Trades = one record per (side, exact price), ordered by
first occurrence. Sizes are converted from contracts to BTC (x0.01). Nothing is forward-filled.
"""
import ctypes, datetime as dt, gzip, hashlib, io, json, os, sys, time
from contextlib import contextmanager
from decimal import Decimal

STEP = 30_000_000
STEPS = 2880
CONTRACT = Decimal("0.01")
LEVELS = 25
BOUNDARY = dt.date(2024, 1, 1)


def below_normal():
    if os.name != "nt":
        return
    k = ctypes.windll.kernel32
    k.GetCurrentProcess.restype = ctypes.c_void_p
    k.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
    k.GetPriorityClass.argtypes = [ctypes.c_void_p]
    h = k.GetCurrentProcess()
    if not k.SetPriorityClass(h, 0x4000) or k.GetPriorityClass(h) != 0x4000:
        sys.exit("could not set BelowNormal priority")


def guard(date, vault):
    """Firewall: the is vault holds only dates before 2024-01-01, the oos vault only later ones."""
    d = dt.date.fromisoformat(date)
    if vault not in ("is", "oos") or (d < BOUNDARY) != (vault == "is"):
        sys.exit(f"firewall: date {date} is not allowed in vault {vault}")
    return d


def raw_path(data_dir, vault, date, kind):
    return os.path.join(data_dir, "raw", vault, f"{date}_{kind}.csv.gz")


def url(date, kind):
    y, m, d = date.split("-")
    return f"https://datasets.tardis.dev/v1/okex-swap/{kind}/{y}/{m}/{d}/BTC-USDT-SWAP.csv.gz"


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def lines(path):
    return io.BufferedReader(gzip.open(path, "rb"), 1 << 20)


def content_sha256(path):
    """SHA-256 of the decompressed text: gzip bytes depend on the zlib build, the content does not."""
    h = hashlib.sha256()
    with lines(path) as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


@contextmanager
def gzip_text(path):
    """A gzip writer with no file name and no time stamp in its header."""
    with open(path, "wb") as raw, gzip.GzipFile(filename="", mode="wb", fileobj=raw, compresslevel=6, mtime=0) as z, \
            io.TextIOWrapper(z, encoding="ascii", newline="") as text:
        yield text


def dec(d):
    return format(d.normalize(), "f")


def iso(us):
    return dt.datetime.fromtimestamp(us / 1e6, dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


def bucket(ts, day0):
    """Index 1..2880 of the grid point covering ts, or None when ts is outside (D, D+24h]."""
    i = (ts - day0 + STEP - 1) // STEP
    return i if 1 <= i <= STEPS else None


def check_book_header(h):
    want = ["exchange", "symbol", "timestamp", "local_timestamp"]
    for i in range(LEVELS):
        want += [f"asks[{i}].price", f"asks[{i}].amount", f"bids[{i}].price", f"bids[{i}].amount"]
    if h.rstrip(b"\r\n").decode().split(",") != want:
        sys.exit("unexpected book header")


def read_book(path, day0, st):
    best = {}
    prev = 0
    with lines(path) as f:
        check_book_header(f.readline())
        for line in f:
            st["rows_book"] += 1
            p = line.split(b",", 4)
            ts = int(p[2])
            if ts < prev:
                st["book_timestamp_regressions"] += 1
            prev = ts
            i = bucket(ts, day0)
            if i is None:
                st["book_rows_outside_day"] += 1
                continue
            old = best.get(i)
            if old is None or ts >= old[0]:
                best[i] = (ts, line)
            if st["first_book_us"] is None or ts < st["first_book_us"]:
                st["first_book_us"] = ts
            if st["last_book_us"] is None or ts > st["last_book_us"]:
                st["last_book_us"] = ts
    return best


def parse_book(line, st):
    f = line.rstrip(b"\r\n").decode().split(",")
    if len(f) != 4 + 4 * LEVELS or f[0] != "okex-swap" or f[1] != "BTC-USDT-SWAP":
        sys.exit("unexpected book row")
    asks, bids = [], []
    for out, offset in ((asks, 4), (bids, 6)):
        ended = False
        for lvl in range(LEVELS):
            price, amount = f[offset + 4 * lvl], f[offset + 4 * lvl + 1]
            if not price or not amount:
                ended = True
                continue
            if ended:
                sys.exit("hole inside a book side")
            px, sz = Decimal(price), Decimal(amount) * CONTRACT
            if sz <= 0 or px <= 0:
                st["book_nonpositive_levels"] += 1
            out.append((px, sz))
    if any(a[0] >= b[0] for a, b in zip(asks, asks[1:])) or any(a[0] <= b[0] for a, b in zip(bids, bids[1:])):
        st["book_unsorted_sides"] += 1
    if len(asks) < LEVELS or len(bids) < LEVELS:
        st["book_short_ladders"] += 1
    if asks and bids:
        if bids[0][0] > asks[0][0]:
            st["crossed_books"] += 1
        elif bids[0][0] == asks[0][0]:
            st["locked_books"] += 1
    return int(f[2]), int(f[3]), asks, bids


def read_trades(path, day0, st):
    buckets = {}
    prev = 0
    volume = outside = Decimal(0)
    with lines(path) as f:
        if f.readline().rstrip(b"\r\n") != b"exchange,symbol,timestamp,local_timestamp,id,side,price,amount":
            sys.exit("unexpected trades header")
        for line in f:
            st["rows_trades"] += 1
            p = line.rstrip(b"\r\n").split(b",")
            if len(p) != 8 or p[0] != b"okex-swap" or p[1] != b"BTC-USDT-SWAP":
                sys.exit("unexpected trade row")
            ts, local, side = int(p[2]), int(p[3]), p[5].decode()
            if ts < prev:
                st["trade_timestamp_regressions"] += 1
            prev = ts
            size = Decimal(p[7].decode()) * CONTRACT
            if day0 <= ts < day0 + STEPS * STEP:
                volume += size  # calendar day [D, D+1), comparable to an exchange daily candle
            i = bucket(ts, day0)
            if i is None:
                st["trade_rows_outside_day"] += 1
                outside += size
                continue
            if side not in ("buy", "sell"):
                st["trade_rows_unknown_side"] += 1
                continue
            price = Decimal(p[6].decode())
            rec = buckets.setdefault(i, {}).get((side, price))
            if rec is None:
                buckets[i][(side, price)] = [size, local]
            else:
                rec[0] += size
                rec[1] = max(rec[1], local)
            if st["first_trade_us"] is None or ts < st["first_trade_us"]:
                st["first_trade_us"] = ts
            if st["last_trade_us"] is None or ts > st["last_trade_us"]:
                st["last_trade_us"] = ts
    return buckets, volume, outside


def gap_ranges(present, day0):
    out, start = [], None
    for i in range(1, STEPS + 2):
        missing = i <= STEPS and i not in present
        if missing and start is None:
            start = i
        elif not missing and start is not None:
            out.append([iso(day0 + start * STEP), iso(day0 + (i - 1) * STEP)])
            start = None
    return out


def aggregate(data_dir, date, vault):
    """Writes book_ and trades_ CSVs plus summary_ JSON to <data_dir>/agg/<vault>; returns the summary."""
    d = guard(date, vault)
    began = time.time()
    day0 = int(dt.datetime(d.year, d.month, d.day, tzinfo=dt.timezone.utc).timestamp()) * 1_000_000
    out_dir = os.path.join(data_dir, "agg", vault)
    os.makedirs(out_dir, exist_ok=True)
    counters = ["rows_book", "rows_trades", "book_rows_outside_day", "trade_rows_outside_day",
                "trade_rows_unknown_side", "book_timestamp_regressions", "trade_timestamp_regressions",
                "book_nonpositive_levels", "book_unsorted_sides", "book_short_ladders", "crossed_books",
                "locked_books", "book_local_after_T", "trade_records_local_after_T"]
    st = dict.fromkeys(counters, 0)
    st.update(first_book_us=None, last_book_us=None, first_trade_us=None, last_trade_us=None)

    books = read_book(raw_path(data_dir, vault, date, "book_snapshot_25"), day0, st)
    trades, volume, outside = read_trades(raw_path(data_dir, vault, date, "trades"), day0, st)

    book_out = os.path.join(out_dir, f"book_{date}.csv.gz")
    with gzip_text(book_out + ".tmp") as o:
        head = ["t_us", "src_ts_us", "local_ts_us"]
        for i in range(LEVELS):
            head += [f"ap{i}", f"as{i}", f"bp{i}", f"bs{i}"]
        o.write(",".join(head) + "\n")
        for i in sorted(books):
            T = day0 + i * STEP
            ts, local, asks, bids = parse_book(books[i][1], st)
            st["book_local_after_T"] += local > T
            row = [str(T), str(ts), str(local)]
            for lvl in range(LEVELS):
                for side in (asks, bids):
                    row += [dec(side[lvl][0]), dec(side[lvl][1])] if lvl < len(side) else ["", ""]
            o.write(",".join(row) + "\n")

    trade_out = os.path.join(out_dir, f"trades_{date}.csv.gz")
    records = 0
    record_volume = Decimal(0)
    with gzip_text(trade_out + ".tmp") as o:
        o.write("t_us,id,side,price,size\n")
        for i in sorted(trades):
            T = day0 + i * STEP
            for n, ((side, price), (size, local)) in enumerate(trades[i].items()):
                o.write(f"{T},T-{T // 1_000_000}-{n},{side},{dec(price)},{dec(size)}\n")
                st["trade_records_local_after_T"] += local > T
                records += 1
                record_volume += size
    os.replace(book_out + ".tmp", book_out)
    os.replace(trade_out + ".tmp", trade_out)

    raw = {}
    for kind in ("book_snapshot_25", "trades"):
        p = raw_path(data_dir, vault, date, kind)
        raw[kind] = {"url": url(date, kind), "bytes": os.path.getsize(p), "sha256": sha256(p)}
    for k in ("first_book_us", "last_book_us", "first_trade_us", "last_trade_us"):
        st[k[:-3]] = None if st[k] is None else iso(st.pop(k))
    # Counts, gaps, timestamps and hashes only: nothing here may carry a price or a return (oos firewall).
    summary = dict(date=date, vault=vault, raw=raw, **st,
                   intervals_with_book=len(books), intervals_missing_book=STEPS - len(books),
                   book_gaps=gap_ranges(books, day0),
                   intervals_without_trades=STEPS - len(trades), trade_gaps=gap_ranges(trades, day0),
                   trade_records=records, seconds=round(time.time() - began, 1),
                   agg_bytes=os.path.getsize(book_out) + os.path.getsize(trade_out))
    if vault == "is":
        summary.update(volume_btc_calendar_day=dec(volume), volume_btc_records=dec(record_volume),
                       volume_btc_outside_grid=dec(outside))
    summary["content_sha256"] = {"book": content_sha256(book_out), "trades": content_sha256(trade_out)}
    with open(os.path.join(out_dir, f"summary_{date}.json"), "w") as o:
        json.dump(summary, o, indent=1)
    return summary
