using System.CommandLine;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace ExitPilot.Tools;

/// <summary>Writes prices and funding rates into a Bytex catalog: once for the wallet and once for each exchange.</summary>
internal static class Catalogs
{
    private const long Minute = 60;

    public static Command Command()
    {
        Option<string> data = Options.Data();
        Option<string> catalog = Options.Catalog();
        Command command = new("load", "Load the downloaded prices and funding rates of the main run into a Bytex catalog.") { data, catalog };
        command.SetAction((parse, ct) => RunAsync(parse.GetValue(data)!, parse.GetValue(catalog)!, ct));
        return command;
    }

    /// <summary>A candle as Bytex stores it. It carries the time at which it ended, because nobody knows a candle before that.</summary>
    public static Bar ToBar(Instrument instrument, Candle candle)
    {
        UnixNanos end = UnixNanos.FromSeconds(candle.Start + Minute);
        return new Bar(
            Markets.Minutes(instrument.Id),
            instrument.MakePrice(candle.Open),
            instrument.MakePrice(candle.High),
            instrument.MakePrice(candle.Low),
            instrument.MakePrice(candle.Close),
            instrument.MakeQuantity(candle.Volume),
            end,
            end);
    }

    /// <summary>Writes the four markets. An old catalog in the same folder is refused, so that nothing is held twice.</summary>
    public static async Task WriteAsync(
        string folder,
        IEnumerable<IReadOnlyList<Candle>> spot,
        IEnumerable<IReadOnlyList<Candle>> perpetual,
        IReadOnlyList<(long Milliseconds, decimal Rate)> funding,
        CancellationToken ct)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new InvalidOperationException($"{folder} is not empty. Delete it first or name another folder.");
        }

        MarketArchive archive = new(folder);
        CurrencyPair wallet = Markets.Spot();
        IReadOnlyList<CryptoPerpetual> exchanges = [.. Markets.Exchanges.Select(Markets.Perpetual)];
        await archive.WriteInstrumentsAsync([wallet, .. exchanges], ct).ConfigureAwait(false);
        foreach (IReadOnlyList<Candle> part in spot)
        {
            await archive.WriteBarsAsync(part.Select(c => ToBar(wallet, c)), ct).ConfigureAwait(false);
        }

        foreach (IReadOnlyList<Candle> part in perpetual)
        {
            foreach (CryptoPerpetual exchange in exchanges)
            {
                await archive.WriteBarsAsync(part.Select(c => ToBar(exchange, c)), ct).ConfigureAwait(false);
            }
        }

        foreach (CryptoPerpetual exchange in exchanges)
        {
            await archive.WriteFundingRatesAsync(
                funding.Select(f => new FundingRateUpdate(exchange.Id, f.Rate, null, UnixNanos.FromMilliseconds(f.Milliseconds), UnixNanos.FromMilliseconds(f.Milliseconds))),
                ct).ConfigureAwait(false);
        }
    }

    private static async Task<int> RunAsync(string data, string catalog, CancellationToken ct)
    {
        List<string> spot = [];
        List<string> perpetual = [];
        List<string> funding = [];
        foreach ((string file, _, string sha256) in Downloads.Files("main"))
        {
            string path = Path.Combine(data, file);
            if (!File.Exists(path) || Downloads.Hash(path) != sha256)
            {
                throw new InvalidDataException($"{path} is missing or has another checksum. Run the download command first.");
            }

            (file.StartsWith("minute/spot", StringComparison.Ordinal) ? spot : file.StartsWith("minute/perp", StringComparison.Ordinal) ? perpetual : funding).Add(path);
        }

        long candles = 0;
        IReadOnlyList<Candle> Read(string path)
        {
            List<Candle> part = [.. Prices.Candles(path)];
            candles += part.Count;
            return part;
        }

        List<(long, decimal)> rates = [.. funding.SelectMany(Prices.Funding)];
        await WriteAsync(catalog, spot.Select(Read), perpetual.Select(Read), rates, ct).ConfigureAwait(false);
        Console.WriteLine($"{catalog}: {candles} one-minute candles read from {spot.Count + perpetual.Count} files and {rates.Count} funding rates, written for {Markets.Wallet} and {string.Join(", ", Markets.Exchanges)}.");
        return 0;
    }
}
