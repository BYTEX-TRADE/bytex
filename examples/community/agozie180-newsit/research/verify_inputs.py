"""Reject changed vendor input rather than report historical numbers against a different dataset."""
from pathlib import Path
import hashlib,json
P=Path(__file__).resolve().parent;W=Path('.newsit-v3')
H={
 "BTC-USD_candles.csv":"b7cb39db35ccb51b4e86e80ca6e06572e1372eef75988d50469e8fda0d019990",
 "BTC-USD_historicalFunding.csv":"08a67402f01d6b6598c7c806ff836da80eb3cf5032686021aab46d4d5bf1b368",
 "ETH-USD_candles.csv":"6392dec4629ffeb9d7f77f07a61ba3c63de4b08f6442e0f4e78d18ff9937be84",
 "ETH-USD_historicalFunding.csv":"aea2b1b5fa1f9745d31ab56eae839688480440e293eed6d201b7b19bc65ecfe7",
 "execution-minutes.csv":"41fb3dce76eec93c26a9366b26ddeecf95e6e88c5ff4eaefedb305c773b2e725"}
for name,want in H.items():
 f=W/name
 if not f.is_file() or hashlib.sha256(f.read_bytes()).hexdigest()!=want:
  raise SystemExit('Missing or revised historical input: '+name+'; do not claim original figures. Original source manifest and hash are archived.')
 print('PASS',name,want)
