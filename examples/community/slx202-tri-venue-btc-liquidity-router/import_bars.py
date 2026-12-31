"""Create a fresh local BYTEX catalog from the pinned close-stamped CSV files."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

ROOT = Path(sys.argv[1])
if Path("catalog").exists():
    raise SystemExit("Use a fresh catalog directory.")
CLI = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "catalog"]

# venue, symbol, base, price and size precision, maker/taker rates, CSV SHA-256
MARKETS = [
    ("BINANCE", "BTCUSDT", "BTC", 2, 5, 0.001, 0.001,
     "c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0"),
    ("OKX", "BTC-USDT", "BTC", 1, 8, 0.0008, 0.001,
     "9f9330efa3ddf13ae6ac0a96e6de9de8f4d82e38ae81b4dea25e22368a6aafe6"),
    ("BYBIT", "BTCUSDT", "BTC", 2, 6, 0.001, 0.001,
     "e35442ac089526e321c3da9cfa83f0903844b59678a46c336014de8422e6e66b"),
]


def increment(precision):
    return "0." + "0" * (precision - 1) + "1"


with TemporaryDirectory() as tmp:
    for venue, symbol, base, price, size, maker, taker, digest in MARKETS:
        source = ROOT / f"{venue.lower()}-spot-{symbol}-4h-2024-2025.csv"
        if hashlib.sha256(source.read_bytes()).hexdigest() != digest:
            raise ValueError(f"Unexpected revision of {source}")
        market = f"bx-market:v2/{venue}/{symbol}"
        spec = {
            "kind": "CurrencyPair", "id": market, "rawSymbol": symbol, "assetClass": "crypto",
            "instrumentClass": "spot", "quoteCurrency": "USDT", "baseCurrency": base,
            "pricePrecision": price, "sizePrecision": size, "priceIncrement": increment(price),
            "sizeIncrement": increment(size), "minQuantity": increment(size), "minNotional": "5 USDT",
            "makerFee": maker, "takerFee": taker, "marginSource": "notMargined",
        }
        definition = Path(tmp) / "instrument.json"
        definition.write_text(json.dumps(spec), encoding="ascii")
        subprocess.run([*CLI, "add-instrument", "--path", "./catalog", "--file", definition], check=True)
        subprocess.run([*CLI, "import-csv", "--path", "./catalog", "--kind", "bars", "--file", source,
                        "--instrument", market, "--candle-series", f"bx-candle:v2/{venue}/{symbol}/hour/4/last/provider",
                        "--timestamp-format", "unix_ms"], check=True)
