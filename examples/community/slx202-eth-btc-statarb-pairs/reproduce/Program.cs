// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Data;
using Slx202.EthBtcPairs;

if (args is ["funding"])
{
    MarketArchive archive = new("./catalog");
    foreach (string symbol in new[] { "ETHUSDT", "BTCUSDT" })
    {
        MarketKey id = MarketKey.Parse($"bx-market:v2/BINANCE/{symbol}-PERP");
        var instrument = archive.Instrument(id) ?? throw new InvalidOperationException($"Missing {id}.");
        if (instrument.TakerFee != 0.0005m || instrument.MakerFee != 0.0002m ||
            instrument.Multiplier.Value != 1m || instrument.SizeIncrement.Value != 0.001m ||
            instrument.PriceIncrement.Value != (symbol == "ETHUSDT" ? 0.01m : 0.1m))
        {
            throw new InvalidDataException($"Check changed instrument metadata for {id}.");
        }

        FundingRateUpdate[] rates = File.ReadLines($"{symbol}-8h.csv").Skip(1).Select(line =>
        {
            string[] fields = line.Split(',');
            UnixNanos t = UnixNanos.FromMilliseconds(long.Parse(fields[0], CultureInfo.InvariantCulture));
            return new FundingRateUpdate(id, decimal.Parse(fields[1], CultureInfo.InvariantCulture), null, t, t);
        }).ToArray();
        if (rates.Length != 2193 || (await archive.FundingRatesAsync(id)).Count != 0)
        {
            throw new InvalidDataException("Expected 2193 updates and a fresh catalog.");
        }

        await archive.WriteFundingRatesAsync(rates);
        if (!rates.SequenceEqual(await archive.FundingRatesAsync(id)))
        {
            throw new InvalidDataException($"Funding readback failed for {id}.");
        }

        Console.WriteLine($"{id} matched {rates.Length} Parquet funding updates.");
    }

    return;
}

if (args is ["verify", var path])
{
    BacktestRunConfig run = JsonSerializer.Deserialize<BacktestRunConfig>(File.ReadAllBytes(path), BytexJson.Strict)!;
    await Replay.Verify(run);
    return;
}

throw new ArgumentException("Use funding or verify <backtest.json>.");
