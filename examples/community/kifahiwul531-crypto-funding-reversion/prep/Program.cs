using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Bytex.Community.FundingReversion.Prep;
using Bytex.Core.Model.Data;
using Bytex.Data;

try
{
    if (args is ["--compare", string first, string second])
    {
        ReportComparison.Compare(first, second);
    }
    else if (args is [string directory] && directory != "--compare")
    {
        await Prepare(directory);
    }
    else
    {
        Console.Error.WriteLine("Usage: Prepare <working-directory> | --compare <first-result> <second-result>");
        return 2;
    }

    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
    or HttpRequestException or TaskCanceledException or FormatException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static async Task Prepare(string directory)
{
    string root = Path.GetFullPath(directory);
    string raw = Directory.CreateDirectory(Path.Combine(root, "raw")).FullName;
    string catalog = Path.Combine(root, "catalog");
    using var client = new HttpClient { BaseAddress = new Uri("https://data.binance.vision/data/futures/um/monthly/") };
    using var manifest = new StreamReader(typeof(Binance2025).Assembly.GetManifestResourceStream("SHA256SUMS")!);
    var hashes = manifest.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToDictionary(line => line[66..], line => line[..64], StringComparer.Ordinal);

    List<Bar> bars = [];
    List<FundingRateUpdate> funding = [];
    for (int month = 1; month <= 12; month++)
    {
        string suffix = month.ToString("00", CultureInfo.InvariantCulture);
        using var klines = await Download($"klines/BTCUSDT/1h/BTCUSDT-1h-2025-{suffix}.zip");
        using var rates = await Download($"fundingRate/BTCUSDT/BTCUSDT-fundingRate-2025-{suffix}.zip");
        using var prices = new StreamReader(klines.Entries.Single().Open());
        using var settlements = new StreamReader(rates.Entries.Single().Open());
        bars.AddRange(Binance2025.Bars(prices, month));
        funding.AddRange(Binance2025.Funding(settlements, month));
    }

    // MarketArchive appends. Publish a fresh catalog only after checking every row, or verify a previous run in place.
    bool existing = Directory.Exists(catalog);
    string path = existing ? catalog : Path.Combine(root, $"building-{Guid.NewGuid():N}");
    var archive = new MarketArchive(path);
    if (!existing)
    {
        await archive.WriteInstrumentsAsync([Binance2025.Contract]);
        await archive.WriteBarsAsync(bars);
        await archive.WriteFundingRatesAsync(funding);
    }

    if (archive.Instrument(Binance2025.Contract.Id) is not { } stored ||
        InstrumentJson.Serialize(stored) != InstrumentJson.Serialize(Binance2025.Contract) ||
        !(await archive.BarsAsync(Binance2025.Series)).SequenceEqual(bars) ||
        !(await archive.FundingRatesAsync(Binance2025.Contract.Id)).SequenceEqual(funding))
    {
        throw new InvalidDataException($"Catalog differs from the pinned inputs. Inspect '{path}' before rebuilding.");
    }

    if (!existing)
    {
        Directory.Move(path, catalog);
    }

    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"Verified {bars.Count} hourly bars and {funding.Count} funding rates in {catalog}"));

    async Task<ZipArchive> Download(string relativePath)
    {
        string name = Path.GetFileName(relativePath);
        string path = Path.Combine(raw, name);
        bool cached = File.Exists(path);
        byte[] bytes = cached ? await File.ReadAllBytesAsync(path) : await Fetch(relativePath);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (digest != hashes[name])
        {
            throw new InvalidDataException($"SHA-256 mismatch for {name}. Expected {hashes[name]}, received {digest}.");
        }

        if (!cached)
        {
            string temporary = path + ".partial";
            await File.WriteAllBytesAsync(temporary, bytes);
            File.Move(temporary, path);
        }

        Console.WriteLine($"{digest}  {name}");
        return new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
    }

    async Task<byte[]> Fetch(string relativePath)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await client.GetByteArrayAsync(relativePath);
            }
            catch (Exception ex) when (attempt < 6 && ex is HttpRequestException or TaskCanceledException)
            {
                Console.Error.WriteLine($"Retrying {relativePath} after {ex.Message}");
                await Task.Delay(attempt * 1000);
            }
        }
    }
}
