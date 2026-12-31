"""Verify the pinned generated quotes and import them as native BYTEX L1 data."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

source = Path(sys.argv[1]) / "quotes.csv"
expected = "ada53c9c44494d8c7af9d617bb2dbec0c7b3c23beee5d542b828f52484ca7ce1"
if hashlib.sha256(source.read_bytes()).hexdigest() != expected:
    raise ValueError("Generate the published session before importing.")
if Path("catalog").exists():
    raise SystemExit("Use a fresh catalog.")
cli = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "catalog"]
spec = {
    "kind": "CryptoPerpetual", "assetClass": "crypto", "instrumentClass": "swap",
    "id": "bx-market:v2/SIM/ETHUSDT-PERP", "rawSymbol": "ETHUSDT-PERP",
    "baseCurrency": "ETH", "quoteCurrency": "USDT", "settlementCurrency": "USDT",
    "pricePrecision": 2, "priceIncrement": "0.01", "sizePrecision": 3, "sizeIncrement": "0.001",
    "minQuantity": "0.001", "minNotional": "5 USDT", "marginInit": 0.1, "marginMaint": 0.05,
    "makerFee": 0.0001, "takerFee": 0.0004,
}
with TemporaryDirectory() as tmp:
    file = Path(tmp) / "perp.json"
    file.write_text(json.dumps(spec), encoding="ascii")
    subprocess.run([*cli, "add-instrument", "--path", "./catalog", "--file", file], check=True)
subprocess.run([*cli, "import-csv", "--kind", "quotes", "--instrument", spec["id"], "--file", source,
                "--path", "./catalog", "--timestamp-format", "unix_ms"], check=True)
