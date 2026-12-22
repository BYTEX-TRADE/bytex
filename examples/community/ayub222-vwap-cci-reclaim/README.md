# ayub222 — VWAP/CCI/ADX Reclaim

Strategi community dari **ayub222** untuk Bytex: reclaim VWAP dengan konfirmasi momentum CCI dan filter kekuatan tren ADX.

## Aturan strategi

- **VWAP**: harga reclaim (kembali naik) di atas VWAP sebagai pemicu arah long.
- **CCI**: konfirmasi momentum saat CCI naik melewati ambang.
- **ADX**: filter kekuatan tren agar sinyal pada kondisi lemah/sideways dilewati.

## Berkas

- `strategy.json` — definisi dan parameter strategi.
- `backtest.json` — konfigurasi backtest.
- `result.json` — ringkasan hasil run.

## Hasil backtest

| Metrik | Nilai |
| --- | --- |
| Data | Sintetis, 5.000 bar |
| Orders | 69 |
| Positions | 23 |
| Win rate | 21,7% |
| PnL | -0,39% |
| Build | Sukses (.NET 10) |

## Interpretasi

Hasilnya negatif dan didominasi biaya (fee dominated): 69 orders untuk 23 positions membuat biaya transaksi menggerus hasil, dan win rate 21,7% tidak cukup untuk menutup biaya pada konfigurasi ini. Ini laporan jujur atas run tersebut, bukan klaim profitabilitas.

Catatan: data bersifat sintetis, jadi hasil ini tidak mewakili performa pasar nyata dan tidak boleh dipakai sebagai dasar keputusan trading.

Laporan run: https://github.com/BYTEX-TRADE/bytex/issues/3303
