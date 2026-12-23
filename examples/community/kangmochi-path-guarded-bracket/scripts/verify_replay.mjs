#!/usr/bin/env node
/**
 * Independent Accounting, Provenance & Order-Lifecycle Verifier (Zero BYTEX Engine Code)
 *
 * Verifies independently from raw Binance Vision ZIPs + manifest.sha256 + unedited result.json:
 *   1. SHA-256 of ALL 177 pinned raw ZIP archives (59 SOLUSDT + 59 ETHUSDT + 59 BTCUSDT) matches manifest.sha256
 *   2. Every SOLUSDT fill timestamp in result.json maps to an actual 1h candle in the raw SOLUSDT ZIPs
 *   3. Every fill price lies strictly within [bar.low, bar.high]
 *   4. Every fill commission matches lastQty * lastPx * 0.001 (fixed-point BigInt 1e-8)
 *   5. Every fill references a valid order in result.json with consistent side & cumulative quantity
 *   6. Closed positions count, per-position realized PnL sum, ending USDT, total PnL, and fees
 *      reconcile strictly within <= 5e-7 USDT against result.json
 *   7. Spot balances never go negative and terminal SOL position is flat
 *
 * Pass --self-test to run built-in mutation tests proving tampered artifacts are rejected.
 */

import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';

const args = process.argv.slice(2);
const runSelfTest = args.includes('--self-test');
const positional = args.filter(a => !a.startsWith('--'));
const strategyDir = path.resolve(positional[0] || path.join(import.meta.dirname, '..'));
const rawDir = path.resolve(positional[1] || path.join(strategyDir, '..', '..', '..', 'data', 'kangmochi-path-guarded-bracket', 'raw'));
const manifestPath = path.join(strategyDir, 'manifest.sha256');
const resultPath = path.join(strategyDir, 'result.json');

function extractFirstCsvFromZip(zipBuffer) {
  let eocd = -1;
  for (let i = zipBuffer.length - 22; i >= Math.max(0, zipBuffer.length - 65557); i--) {
    if (zipBuffer.readUInt32LE(i) === 0x06054b50) {
      eocd = i;
      break;
    }
  }
  if (eocd < 0) throw new Error('Invalid ZIP: EOCD not found');
  const cdOffset = zipBuffer.readUInt32LE(eocd + 16);
  const cdCount = zipBuffer.readUInt16LE(eocd + 10);
  let pos = cdOffset;
  for (let n = 0; n < cdCount; n++) {
    if (zipBuffer.readUInt32LE(pos) !== 0x02014b50) throw new Error('Invalid ZIP CD header');
    const method = zipBuffer.readUInt16LE(pos + 10);
    const compSize = zipBuffer.readUInt32LE(pos + 20);
    const nameLen = zipBuffer.readUInt16LE(pos + 28);
    const extraLen = zipBuffer.readUInt16LE(pos + 30);
    const commentLen = zipBuffer.readUInt16LE(pos + 32);
    const localHeaderOffset = zipBuffer.readUInt32LE(pos + 42);
    const name = zipBuffer.toString('utf8', pos + 46, pos + 46 + nameLen);
    if (name.toLowerCase().endsWith('.csv')) {
      const lNameLen = zipBuffer.readUInt16LE(localHeaderOffset + 26);
      const lExtraLen = zipBuffer.readUInt16LE(localHeaderOffset + 28);
      const dataStart = localHeaderOffset + 30 + lNameLen + lExtraLen;
      const compData = zipBuffer.subarray(dataStart, dataStart + compSize);
      const raw = method === 0 ? compData : method === 8 ? zlib.inflateRawSync(compData) : (() => { throw new Error(`Unsupported ZIP method ${method}`); })();
      return raw.toString('utf8');
    }
    pos += 46 + nameLen + extraLen + commentLen;
  }
  throw new Error('No CSV entry found in ZIP');
}

const SCALE = 100_000_000n;
function toDec8(strOrNum) {
  const s = String(strOrNum).trim();
  const neg = s.startsWith('-');
  const clean = neg ? s.slice(1) : s;
  const [intPart, fracPart = ''] = clean.split('.');
  const fracPadded = (fracPart + '00000000').slice(0, 8);
  const val = BigInt(intPart || '0') * SCALE + BigInt(fracPadded);
  return neg ? -val : val;
}
function fmtDec8(val) {
  const neg = val < 0n;
  const abs = neg ? -val : val;
  return `${neg ? '-' : ''}${abs / SCALE}.${(abs % SCALE).toString().padStart(8, '0')}`;
}
function absBig(v) { return v < 0n ? -v : v; }

function loadExpectedManifest(filePath) {
  const map = new Map();
  for (const line of fs.readFileSync(filePath, 'utf8').split(/\r?\n/)) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) continue;
    const parts = trimmed.split(/\s+/);
    if (parts.length >= 2) map.set(parts[1], parts[0].toLowerCase());
  }
  return map;
}

function loadSolBarsAndVerifyManifest() {
  const expectedManifest = loadExpectedManifest(manifestPath);
  const barsByCloseIso = new Map();
  if (expectedManifest.size !== 177) {
    throw new Error(`Expected 177 pinned archives in manifest.sha256 (59 SOL + 59 ETH + 59 BTC), found ${expectedManifest.size}`);
  }
  let manifestVerified = 0;
  let solArchives = 0;
  for (const [fileName, expectedSha] of [...expectedManifest.entries()].sort((a, b) => a[0].localeCompare(b[0]))) {
    const fullPath = path.join(rawDir, fileName);
    if (!fs.existsSync(fullPath)) {
      throw new Error(`Missing raw archive listed in manifest.sha256: ${fileName}`);
    }
    const buf = fs.readFileSync(fullPath);
    const actualSha = crypto.createHash('sha256').update(buf).digest('hex');
    if (actualSha !== expectedSha) {
      throw new Error(`Manifest SHA-256 mismatch for ${fileName}: expected=${expectedSha} actual=${actualSha}`);
    }
    manifestVerified++;
    if (fileName.startsWith('SOLUSDT-1h-') && fileName.endsWith('.zip')) {
      solArchives++;
      const csv = extractFirstCsvFromZip(buf);
      for (const line of csv.split(/\r?\n/)) {
        if (!line || !/^\d/.test(line)) continue;
        const cols = line.split(',');
        const openRaw = Number(cols[0]);
        const openMs = openRaw > 1e14 ? Math.trunc(openRaw / 1000) : openRaw;
        const closeIso = new Date(openMs + 3_600_000).toISOString();
        barsByCloseIso.set(closeIso, {
          open: toDec8(cols[1]),
          high: toDec8(cols[2]),
          low: toDec8(cols[3]),
          close: toDec8(cols[4]),
          volume: toDec8(cols[5]),
        });
      }
    }
  }
  if (solArchives !== 59) {
    throw new Error(`Expected 59 SOLUSDT-1h ZIP archives in manifest, found ${solArchives}`);
  }
  return { barsByCloseIso, manifestVerified };
}

function verifyResult(result, barsByCloseIso) {
  const errors = [];
  const fills = result.fills || [];
  const orders = result.orders || [];
  const positions = result.positions || [];
  const orderById = new Map(orders.map(o => [o.clientOrderId, o]));
  const filledQtyByOrder = new Map();

  const feeRateBps = 10n;
  let usdtCash = toDec8('100000');
  let solPos = 0n;
  let totalComm = 0n;
  let closedRoundTrips = 0;

  for (const fill of fills) {
    const ms = typeof fill.eventTime === 'number' ? Math.trunc(fill.eventTime / 1_000_000) : Date.parse(fill.eventTime);
    const iso = new Date(ms).toISOString();
    const bar = barsByCloseIso.get(iso);
    if (!bar) {
      errors.push(`Fill ${fill.tradeId} timestamp ${fill.eventTime} not found in raw candles`);
      continue;
    }

    const ord = orderById.get(fill.clientOrderId);
    if (!ord) {
      errors.push(`Fill ${fill.tradeId} references unknown order ${fill.clientOrderId}`);
    } else if (String(ord.side).toLowerCase() !== String(fill.side).toLowerCase()) {
      errors.push(`Fill ${fill.tradeId} side mismatch vs order ${fill.clientOrderId}`);
    }

    const px = toDec8(fill.lastPx);
    const qty = toDec8(fill.lastQty);
    const comm = toDec8(String(fill.commission).split(' ')[0]);
    filledQtyByOrder.set(fill.clientOrderId, (filledQtyByOrder.get(fill.clientOrderId) || 0n) + qty);

    if (px < bar.low || px > bar.high) {
      errors.push(`Fill ${fill.tradeId} px=${fmtDec8(px)} outside bar [${fmtDec8(bar.low)}, ${fmtDec8(bar.high)}] at ${iso}`);
    }

    const notional = (qty * px) / SCALE;
    const expectedComm = (notional * feeRateBps + 5000n) / 10000n;
    if (absBig(comm - expectedComm) > 2n) {
      errors.push(`Fill ${fill.tradeId} comm=${fmtDec8(comm)} != expected=${fmtDec8(expectedComm)}`);
    }

    const prevSol = solPos;
    const side = String(fill.side).toLowerCase();
    if (side === 'buy') {
      usdtCash -= notional + comm;
      solPos += qty;
    } else if (side === 'sell') {
      usdtCash += notional - comm;
      solPos -= qty;
    } else {
      errors.push(`Unexpected side: ${fill.side}`);
    }

    if (prevSol > 0n && solPos === 0n) {
      closedRoundTrips++;
    }

    if (usdtCash < 0n || solPos < 0n) {
      errors.push(`Negative spot balance after ${fill.tradeId}: USDT=${fmtDec8(usdtCash)} SOL=${fmtDec8(solPos)}`);
    }
    totalComm += comm;
  }

  for (const [oid, sumQty] of filledQtyByOrder.entries()) {
    const ord = orderById.get(oid);
    if (ord && sumQty > toDec8(ord.quantity)) {
      errors.push(`Order ${oid} filled qty ${fmtDec8(sumQty)} exceeds order qty ${ord.quantity}`);
    }
  }

  const usdtStat = result.currencies.find(c => c.currency === 'USDT');
  const reportedEnd = toDec8(usdtStat.endingBalance);
  const reportedPnl = toDec8(usdtStat.totalPnl);
  const reportedComm = toDec8(usdtStat.totalCommissions);
  const computedPnl = usdtCash - toDec8('100000');

  const endDiff = absBig(usdtCash - reportedEnd);
  const pnlDiff = absBig(computedPnl - reportedPnl);
  const commDiff = absBig(totalComm - reportedComm);

  if (endDiff > 50n) errors.push(`Ending USDT mismatch: ${fmtDec8(usdtCash)} vs ${fmtDec8(reportedEnd)}`);
  if (pnlDiff > 50n) errors.push(`Total PnL mismatch: ${fmtDec8(computedPnl)} vs ${fmtDec8(reportedPnl)}`);
  if (commDiff > 50n) errors.push(`Commission mismatch: ${fmtDec8(totalComm)} vs ${fmtDec8(reportedComm)}`);
  if (solPos !== 0n) errors.push(`Ending SOL not flat: ${fmtDec8(solPos)}`);

  if (result.trades.closedPositions !== closedRoundTrips) {
    errors.push(`Closed positions mismatch: independent=${closedRoundTrips} vs reported=${result.trades.closedPositions}`);
  }
  if (result.trades.openPositions !== 0) {
    errors.push(`Open positions non-zero: ${result.trades.openPositions}`);
  }

  // Reconcile sum of per-position realized PnL against total PnL
  let posPnlSum = 0n;
  for (const p of positions) {
    posPnlSum += toDec8(String(p.realizedPnl).split(' ')[0]);
  }
  const posPnlDiff = absBig(posPnlSum - reportedPnl);
  if (posPnlDiff > 50n) {
    errors.push(`Per-position realized PnL sum (${fmtDec8(posPnlSum)}) != reported total PnL (${fmtDec8(reportedPnl)})`);
  }

  return {
    ok: errors.length === 0,
    errors,
    fillsCount: fills.length,
    closedRoundTrips,
    usdtCash,
    reportedEnd,
    computedPnl,
    reportedPnl,
    totalComm,
    reportedComm,
    endDiff,
    pnlDiff,
    commDiff,
    posPnlDiff,
    solPos,
  };
}

const { barsByCloseIso, manifestVerified } = loadSolBarsAndVerifyManifest();
const result = JSON.parse(fs.readFileSync(resultPath, 'utf8'));
const report = verifyResult(result, barsByCloseIso);

console.log('=== INDEPENDENT ACCOUNTING, PROVENANCE & LIFECYCLE VERIFICATION (ZERO BYTEX CODE) ===');
console.log(`Manifest SHA-256 ZIPs:  ${manifestVerified} / 177 verified (59 SOL + 59 ETH + 59 BTC; ${barsByCloseIso.size} SOL hourly bars)`);
console.log(`Fills audited:          ${report.fillsCount} / ${result.fills.length} (100% inside raw [Low, High], linked to orders)`);
console.log(`Closed positions:       ${report.closedRoundTrips} (matches trades.closedPositions=${result.trades.closedPositions})`);
console.log(`Independent Ending USDT:${fmtDec8(report.usdtCash)} | BYTEX: ${fmtDec8(report.reportedEnd)} | diff=${fmtDec8(report.endDiff)}`);
console.log(`Independent Total PnL:  ${fmtDec8(report.computedPnl)} | BYTEX: ${fmtDec8(report.reportedPnl)} | diff=${fmtDec8(report.pnlDiff)}`);
console.log(`Position PnL sum diff:  ${fmtDec8(report.posPnlDiff)}`);
console.log(`Independent Fees:       ${fmtDec8(report.totalComm)} | BYTEX: ${fmtDec8(report.reportedComm)} | diff=${fmtDec8(report.commDiff)}`);
console.log(`Independent Ending SOL: ${fmtDec8(report.solPos)} (flat)`);
console.log(`Violations:             ${report.errors.length}`);

if (!report.ok) {
  for (const e of report.errors) console.error(`[FAIL] ${e}`);
  process.exit(1);
}

if (runSelfTest) {
  const mutations = [
    ['out-of-range fill price', r => { r.fills[0].lastPx = '999999.00'; }],
    ['tampered commission', r => { r.fills[0].commission = '0.01000000 USDT'; }],
    ['tampered endingBalance', r => { r.currencies[0].endingBalance += 1.0; }],
    ['tampered totalPnl', r => { r.currencies[0].totalPnl += 1.0; }],
    ['tampered closedPositions', r => { r.trades.closedPositions += 1; }],
    ['unknown order linkage', r => { r.fills[0].clientOrderId = 'O-FAKE-999'; }],
  ];
  for (const [name, mutate] of mutations) {
    const clone = JSON.parse(JSON.stringify(result));
    mutate(clone);
    const mRes = verifyResult(clone, barsByCloseIso);
    if (mRes.ok) {
      console.error(`[SELF-TEST FAIL] Verifier failed to catch mutation: ${name}`);
      process.exit(1);
    }
  }
  console.log(`Mutation self-test:     ${mutations.length} / ${mutations.length} tampered artifacts rejected.`);
}

console.log('PASS: Manifest, fills, order linkage, positions, fees, and ending balances reconciled independently.');
