// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Backtest;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Data;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is not (["fetch", _] or ["verify", _, _, _, _]))
{
    throw new ArgumentException("Use fetch <config> or verify <config> <first> <second> <submitted>.");
}

var run = JsonSerializer.Deserialize<BacktestRunConfig>(File.ReadAllText(args[1]), BytexJson.Strict)!;
var series = run.Data.Single(d => d.DataKind == "bars").CandleSeries!.Value;
var archive = new MarketArchive(run.Data.First().CatalogPath);
var first = run.Start!.Value;
var last = run.End!.Value;
if (args[0] == "fetch")
{
    if (Directory.EnumerateFileSystemEntries(archive.RootPath).Any())
    {
        throw new IOException("Use an empty working directory for the download.");
    }

    using var http = new HyperliquidHttp(new HyperliquidDataClientConfig { Testnet = false });
    var provider = new HyperliquidInstrumentProvider(http);
    await provider.LoadAsync(series.MarketKey, CancellationToken.None);
    var instrument = provider.Find(series.MarketKey) ?? throw new InvalidDataException("Missing BTC perpetual.");
    var bars = await HyperliquidHistory.FetchBarsAsync(http, instrument, series,
        first.ToDateTimeOffset(), last.ToDateTimeOffset().AddMilliseconds(-1));
    var funding = await HyperliquidHistory.FetchFundingRatesAsync(http, series.MarketKey,
        first.ToDateTimeOffset(), last.ToDateTimeOffset());
    CheckInputs(instrument, bars, funding);
    await archive.WriteInstrumentsAsync([instrument]);
    await archive.WriteBarsAsync(bars);
    await archive.WriteFundingRatesAsync(funding);
}
else
{
    CheckInputs(archive.Instrument(series.MarketKey) ?? throw new InvalidDataException("Missing BTC perpetual."),
        await archive.BarsAsync(series, first, last), await archive.FundingRatesAsync(series.MarketKey, first, last));
    await Audit.VerifyAsync(run, args[2], args[3], args[4]);
}

void CheckInputs(Instrument instrument, IReadOnlyList<Bar> bars, IReadOnlyList<FundingRateUpdate> funding)
{
    if (instrument is not CryptoPerpetual { IsInverse: false, SettlementCurrency.Code: "USDC",
        PriceIncrement.Value: 0.1m, SizeIncrement.Value: 0.00001m, MakerFee: 0.00015m, TakerFee: 0.00045m,
        MarginInit: 0.025m, MarginMaint: 0.0125m, Multiplier.Value: 1m, MaxLeverage: 40m })
    {
        throw new InvalidDataException("Different instrument snapshot.");
    }

    const long hour = UnixNanos.NanosPerHour;
    long hours = (last.Value - first.Value) / hour;
    Console.WriteLine($"{bars.Count} bars, {funding.Count} hourly rates");
    if (bars.Count != hours / 4 + 1 || bars.Where((b, i) => b.EventTime.Value != first.Value + i * 4 * hour
        || b.CreatedTime != b.EventTime || b.Low.Value <= 0m || b.Volume.Value <= 0m
        || b.High.Value < Math.Max(b.Open.Value, b.Close.Value)
        || b.Low.Value > Math.Min(b.Open.Value, b.Close.Value)).Any())
    {
        throw new InvalidDataException("Incomplete or invalid bars. Check the rolling candle retention window.");
    }

    if (funding.Count != hours || funding.Where((r, i) => r.EventTime.Value / hour != first.Value / hour + i
        || r.CreatedTime != r.EventTime).Any())
    {
        throw new InvalidDataException("Missing or duplicate funding settlements.");
    }

    CheckHash(bars.Select(b => $"{b.EventTime.ToMilliseconds()},{b.Open.Value:G29},{b.High.Value:G29},{b.Low.Value:G29},{b.Close.Value:G29},{b.Volume.Value:G29}"),
        "87dd3a58b6eaad5e10cee10ae2ec0974a023c6d896bfe29e5586624aff050005");
    CheckHash(funding.Select(f => $"{f.EventTime.ToMilliseconds()},{f.Rate:G29}"),
        "52c8c969a69446109649d8f140a40db48c58b0fe014723322fda04f1e6af7582");
}

static void CheckHash(IEnumerable<string> rows, string expected)
{
    var bytes = Encoding.ASCII.GetBytes(string.Join('\n', rows) + "\n");
    string actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
    Console.WriteLine(actual);
    if (actual != expected)
    {
        throw new InvalidDataException("Input hash mismatch.");
    }
}
