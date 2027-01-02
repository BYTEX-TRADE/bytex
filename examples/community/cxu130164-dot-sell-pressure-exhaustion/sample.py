"""Create two synthetic hourly tapes with identical prices and a one-lot volume contrast."""
import csv
from decimal import Decimal as D
from hashlib import sha256
import io
from pathlib import Path
from random import Random
import sys


START_MS = 1_735_689_600_000  # 2025-01-01 00:00 UTC, an arbitrary simulation epoch
SEED = 20270106
LOT = D('0.00001')
INSTRUMENT = '''{
  "kind": "CurrencyPair", "id": "bx-market:v2/SIM/BTCUSDT",
  "assetClass": "crypto", "instrumentClass": "spot", "baseCurrency": "BTC", "quoteCurrency": "USDT",
  "pricePrecision": 2, "sizePrecision": 8, "priceIncrement": "0.01", "sizeIncrement": "0.00001000",
  "minQuantity": "0.00001000", "minNotional": "5 USDT", "makerFee": 0.001, "takerFee": 0.001
}
'''


def tape():
    # Construct a boundary, not a representative BTC market. Rows are open, high, low, close, volume.
    yield from [(50000, 50100, 49400, 49500, 100)] * 2
    yield from [(49500, 49600, 49400, 49500, 100)] * 4
    yield from [(50000, 50100, 49525, 49625, 150)] * 2
    yield from [(49625, 49725, 49525, 49625, 100)] * 3
    yield 49625, 50100, 49525, 50000, 100
    yield 50000, 50100, 49300, 49400, 10   # Thin opening, close below the frozen floor.
    yield 49100, 49200, 49000, 49100, 100  # Next opening gaps down.
    yield from [(49100, 49100, 49100, 49100, 100)] * 12

    # A separate unfitted walk, independent of the policy and its outcomes. Integer cents and basis points.
    rng = Random(SEED)
    price = 4_910_000
    for _ in range(1440):
        close = (price * (10000 + rng.randint(-150, 150)) + 5000) // 10000
        high = max(price, close) + price * rng.randint(0, 50) // 10000
        low = min(price, close) - price * rng.randint(0, 50) // 10000
        yield D(price) / 100, D(high) / 100, D(low) / 100, D(close) / 100, rng.randint(100, 500)
        price = close
    # Leave enough time for any open trade to reach its ordinary time stop.
    final = D(price) / 100
    yield from [(final, final, final, final, 100)] * 24


def paired(move_lot):
    for hour, (op, high, low, close, volume) in enumerate(tape(), 1):
        if move_lot and hour in (8, 9):
            volume += -LOT if hour == 8 else LOT
        yield op, high, low, close, volume


def csv_bytes(bars, first_hour=1):
    stream = io.StringIO()
    out = csv.writer(stream, lineterminator='\n')
    out.writerow(('timestamp', 'open', 'high', 'low', 'close', 'volume'))
    for hour, (op, high, low, close, volume) in enumerate(bars, first_hour):
        out.writerow((START_MS + hour * 3_600_000, f'{op:.2f}', f'{high:.2f}', f'{low:.2f}',
                      f'{close:.2f}', f'{volume:.8f}'))
    return stream.getvalue().encode('ascii')


def quick_inputs():
    return {'base': csv_bytes(paired(False)), 'shifted': csv_bytes(paired(True))}


def write(directory, raw):
    directory.mkdir(parents=True, exist_ok=True)
    (directory / 'instrument.json').write_bytes(INSTRUMENT.encode('ascii'))
    path = directory / 'bars.csv'
    path.write_bytes(raw)
    print(path, raw.count(b'\n') - 1, 'bars; CSV SHA-256', sha256(raw).hexdigest())


if __name__ == '__main__':
    if len(sys.argv) != 2:
        raise SystemExit('Usage: python sample.py OUTPUT_DIRECTORY')
    root = Path(sys.argv[1])
    for name, raw in quick_inputs().items():
        write(root / name, raw)
