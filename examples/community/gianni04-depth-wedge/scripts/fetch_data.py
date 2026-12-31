#!/usr/bin/env python3
"""Downloads, verifies and aggregates the market data of DepthWedge. Python 3.10+, standard library only.

Run from the repository root:
    python examples/community/gianni04-depth-wedge/scripts/fetch_data.py --vault is|oos|all [--limit-rate 3M]

is = first day of every month of 2023, oos = first day of every month of 2024-2026. Raw files (about 160 MB per
day) go to <data-dir>/raw/<vault>/, 30 s aggregates to <data-dir>/agg/<vault>/, funding to <data-dir>/funding_<vault>.csv.
A file that is already there is reused after its SHA-256 has been checked against DATA_MANIFEST.json; an interrupted
download resumes from its .part file. Nothing is printed about prices or returns.
"""
import argparse, gzip, json, os, sys, time, urllib.error, urllib.request

from aggregate import aggregate, below_normal, content_sha256, guard, raw_path, sha256, url
from funding import write_funding

HERE = os.path.dirname(os.path.abspath(__file__))
MANIFEST = os.path.join(HERE, "..", "DATA_MANIFEST.json")
KINDS = ("trades", "book_snapshot_25")
YEARS = {"is": (2023,), "oos": (2024, 2025, 2026)}

ABOUT = {
    "instrument": "OKX BTC-USDT-SWAP",
    "licence": "Tardis.dev publishes the first day of every month for download without an API key. The raw files are "
               "not redistributed here: every user downloads them from Tardis. Funding comes from OKX's public files.",
    "sampleDays": {"is": "2023-01-01 .. 2023-12-01, first of month (12 days)",
                   "oos": "2024-01-01 .. 2026-12-01, first of month (36 days)"},
    "aggregationRules": [
        "Grid point T covers (T-30s, T] on the exchange timestamp; T = D 00:00:30 .. D+1 00:00:00 (2880 per day).",
        "Book: the last book_snapshot_25 row of the interval, 25 levels per side.",
        "Trades: one record per (aggressor side, exact price) and interval, ordered by first occurrence, "
        "id T-<epoch second of T>-<n>.",
        "Sizes are converted from contracts to BTC (x0.01). Prices and sizes are decimal strings. Nothing is "
        "forward-filled.",
        "Derived files are checked by the SHA-256 of their decompressed content (contentSha256).",
    ],
}


def sample_days(vault):
    return [f"{y}-{m:02d}-01" for y in YEARS[vault] for m in range(1, 13)]


def parse_rate(text):
    if not text:
        return 0
    factor = {"k": 1 << 10, "m": 1 << 20, "g": 1 << 30}.get(text[-1].lower())
    value = int(text[:-1]) * factor if factor else int(text)
    if value <= 0:
        raise argparse.ArgumentTypeError("--limit-rate must be positive")
    return value


class Manifest:
    def __init__(self, path):
        self.path = path
        data = {}
        if os.path.exists(path):
            with open(path, encoding="utf-8") as f:
                data = json.load(f)
        self.files = {e["path"]: e for e in data.get("files", [])}
        self.derived = {e["path"]: e for e in data.get("derived", [])}

    def check(self, table, entry, key):
        """Stops on a mismatch with a committed hash; records the entry. Returns True when a hash was committed."""
        known = table.get(entry["path"])
        if known and known[key] != entry[key]:
            sys.exit(f"SHA-256 mismatch for {entry['path']}: manifest {known[key]}, file {entry[key]}. "
                     "The file is kept; delete it to download it again.")
        table[entry["path"]] = entry
        return known is not None

    def save(self):
        order = lambda table: [table[k] for k in sorted(table)]
        with open(self.path + ".tmp", "w", encoding="utf-8", newline="\n") as f:
            json.dump({**ABOUT, "files": order(self.files), "derived": order(self.derived)}, f, indent=1)
            f.write("\n")
        os.replace(self.path + ".tmp", self.path)


def relative(data_dir, path):
    return os.path.relpath(path, data_dir).replace(os.sep, "/")


def fetch(link, target, rate, attempts=6):
    """Resumable download to target; .part keeps what has arrived."""
    part = target + ".part"
    os.makedirs(os.path.dirname(target), exist_ok=True)
    for attempt in range(1, attempts + 1):
        have = os.path.getsize(part) if os.path.exists(part) else 0
        headers = {"User-Agent": "Mozilla/5.0"}
        if api_key := os.environ.get("TARDIS_API_KEY"):  # same variable as TardisDataClient.EnvApiKey
            headers["Authorization"] = f"Bearer {api_key}"
        if have:
            headers["Range"] = f"bytes={have}-"
        try:
            with urllib.request.urlopen(urllib.request.Request(link, headers=headers), timeout=20) as reply:
                resumed = have and reply.status == 206
                length = reply.headers.get("Content-Length")
                total = None if length is None else int(length) + (have if resumed else 0)
                began, received = time.monotonic(), 0
                with open(part, "ab" if resumed else "wb") as out:
                    while block := reply.read(1 << 16):
                        out.write(block)
                        received += len(block)
                        if rate:
                            time.sleep(max(0.0, received / rate - (time.monotonic() - began)))
            if total is not None and os.path.getsize(part) != total:
                raise OSError("connection closed early")
            break
        except urllib.error.HTTPError as error:
            if error.code == 416 and have:  # nothing left to fetch; the hash and gzip checks decide
                break
            if error.code < 500 and error.code != 429 or attempt == attempts:
                raise
            asked = error.headers.get("Retry-After") or error.headers.get("x-ratelimit-reset-after") or ""
            wait = int(asked) if asked.isdigit() else 60
            if wait > 600:
                sys.exit(f"{link}: the server answered {error.code} and asks to wait {wait / 86400:.1f} days. This is its "
                         "download limit: run again after that. Finished files are kept.")
            print(f"  server answered {error.code}, waiting {wait} s as asked (attempt {attempt} of {attempts})", flush=True)
            time.sleep(wait)
        except OSError:
            if attempt == attempts:
                raise
            print(f"  no answer from the server, attempt {attempt} of {attempts}", flush=True)
        time.sleep(5 * attempt)
    try:
        with gzip.open(part, "rb") as f:
            while f.read(1 << 20):
                pass
    except (OSError, EOFError) as error:
        os.remove(part)
        sys.exit(f"{link}: the download is not a complete gzip file ({error}); run again")
    os.replace(part, target)


def raw_file(args, manifest, vault, date, kind):
    target = raw_path(args.data_dir, vault, date, kind)
    if not os.path.exists(target):
        print(f"download {vault} {date} {kind}", flush=True)
        fetch(url(date, kind), target, args.limit_rate)
    entry = {"path": relative(args.data_dir, target), "vault": vault, "url": url(date, kind),
             "bytes": os.path.getsize(target), "sha256": sha256(target)}
    if not manifest.check(manifest.files, entry, "sha256"):
        print(f"  {entry['path']}: no committed hash in DATA_MANIFEST.json yet (gzip integrity only)")
    return entry["sha256"]


def outputs(data_dir, vault, date):
    folder = os.path.join(data_dir, "agg", vault)
    return (os.path.join(folder, f"book_{date}.csv.gz"), os.path.join(folder, f"trades_{date}.csv.gz"),
            os.path.join(folder, f"summary_{date}.json"))


def aggregate_day(args, manifest, vault, date, raw_hashes):
    book, trades, summary_path = outputs(args.data_dir, vault, date)
    summary = None
    if all(map(os.path.exists, (book, trades, summary_path))):
        with open(summary_path, encoding="utf-8") as f:
            summary = json.load(f)
        if {k: v["sha256"] for k, v in summary["raw"].items()} != raw_hashes:
            summary = None
    if summary is None:
        summary = aggregate(args.data_dir, date, vault)
        print(f"aggregated {vault} {date}: {summary['intervals_with_book']} books, "
              f"{summary['trade_records']} trade records, {summary['seconds']} s", flush=True)
    for path, count in ((book, summary["intervals_with_book"]), (trades, summary["trade_records"])):
        manifest.check(manifest.derived, {"path": relative(args.data_dir, path), "vault": vault,
                                          "contentSha256": content_sha256(path), "rows": count}, "contentSha256")


def run_vault(args, manifest, vault):
    days = [d for d in sample_days(vault) if not args.days or d in args.days]
    if not days:
        return
    for date in days:
        guard(date, vault)
        hashes = {kind: raw_file(args, manifest, vault, date, kind) for kind in KINDS}
        if not args.download_only:
            aggregate_day(args, manifest, vault, date, hashes)

    def archive(path, link):
        manifest.check(manifest.files, {"path": relative(args.data_dir, path), "vault": vault, "url": link,
                                        "bytes": os.path.getsize(path), "sha256": sha256(path)}, "sha256")

    target, events = write_funding(args.data_dir, vault, days, archive)
    if days == sample_days(vault):  # a partial --days run writes a partial funding file: nothing to compare
        manifest.check(manifest.derived, {"path": relative(args.data_dir, target), "vault": vault,
                                          "contentSha256": sha256(target), "rows": events},
                       "contentSha256")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--vault", required=True, choices=["is", "oos", "all"])
    parser.add_argument("--data-dir", default=os.path.join("data", "l2"))
    parser.add_argument("--limit-rate", type=parse_rate, default=0, help="bytes per second, e.g. 500k or 3M")
    parser.add_argument("--days", nargs="+", help="only these sample days (YYYY-MM-DD)")
    parser.add_argument("--download-only", action="store_true", help="download and hash, do not aggregate")
    parser.add_argument("--write-manifest", action="store_true",
                        help="add the hashes of the processed files to DATA_MANIFEST.json")
    parser.add_argument("--manifest", default=MANIFEST)
    args = parser.parse_args(argv)
    vaults = ["is", "oos"] if args.vault == "all" else [args.vault]
    unknown = set(args.days or []) - {d for v in vaults for d in sample_days(v)}
    if unknown:
        parser.error(f"not sample days of vault {args.vault}: {sorted(unknown)}")
    below_normal()
    manifest = Manifest(args.manifest)
    for vault in vaults:
        run_vault(args, manifest, vault)
        if args.write_manifest:
            manifest.save()
            print(f"manifest written: {os.path.normpath(args.manifest)}")


if __name__ == "__main__":
    main()
