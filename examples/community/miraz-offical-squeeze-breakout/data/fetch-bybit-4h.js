// Fetches closed 4-hour BTC/USDT spot candles from Bybit's public market-data API (no key needed).
// Usage: node fetch-bybit-4h.js  (writes bybit-btcusdt-4h.csv into the current directory)
// Tested with Node.js 24 on 2026-12-28. Bybit returns candles newest first; the script walks
// backwards with the `end` parameter, keeps only closed bars, sorts them ascending and deduplicates.
const fs = require("fs");
(async () => {
  const interval = "240";
  const pages = 4;
  let end = Date.now();
  const all = [];
  for (let p = 0; p < pages; p++) {
    const u = `https://api.bybit.com/v5/market/kline?category=spot&symbol=BTCUSDT&interval=${interval}&limit=1000&end=${end}`;
    const r = await fetch(u);
    const j = await r.json();
    if (j.retCode !== 0) { console.error("err", j); process.exit(1); }
    const list = j.result.list;
    all.push(...list);
    const oldest = BigInt(list[list.length - 1][0]);
    end = Number(oldest - 1n);
    if (list.length < 1000) break;
  }
  const now = Date.now();
  const stepMs = 240 * 3600 * 1000;
  const rows = all.map(x => ({ t: Number(x[0]), o: x[1], h: x[2], l: x[3], c: x[4], v: x[5] }))
    .filter(x => x.t + stepMs <= now)
    .sort((a, b) => a.t - b.t);
  const uniq = [];
  for (const r of rows) { if (!uniq.length || uniq[uniq.length - 1].t !== r.t) uniq.push(r); }
  const out = ["timestamp,open,high,low,close,volume", ...uniq.map(r => [r.t, r.o, r.h, r.l, r.c, r.v].join(","))].join("\n") + "\n";
  fs.writeFileSync("bybit-btcusdt-4h.csv", out);
  console.error("bars", uniq.length, "from", new Date(uniq[0].t).toISOString(), "to", new Date(uniq[uniq.length - 1].t).toISOString());
})();
