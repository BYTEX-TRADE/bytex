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
    ("BINANCE", "ETHUSDT", "ETH", 2, 4, 0.001, 0.001,
     "f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5"),
    ("BINANCE", "SOLUSDT", "SOL", 2, 3, 0.001, 0.001,
     "da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54"),
    ("BINANCE", "LINKUSDT", "LINK", 3, 2, 0.001, 0.001,
     "e57822fe3b52f03bcfcec267c0ea9dc95101da4cf5d0f33bf6ab865b55fa03fb"),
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
