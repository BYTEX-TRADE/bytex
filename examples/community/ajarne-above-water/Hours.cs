#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

// Execution prices are independent of the daily signal. Load the hourly history after Data.cs.
// Build in a unique directory. A failed transfer cannot corrupt another run.
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const string Folder = "data/ajarne-above-water-hours";
const string Expected = "505e7cfd739fafaf89dbaae5a767095e3d5bec3dd3090aa422d18ab60d3ca679";
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (Directory.Exists(Folder))
{
    throw new IOException($"{Folder} already exists. Use the existing data or move it before rebuilding.");
}

JsonNode config = JsonNode.Parse(File.ReadAllText("examples/community/ajarne-above-water/backtest.json"))!;
JsonNode payload = config["strategies"]![0]!["payload"]!;
var members = payload["lists"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>().Split(' '));
MarketArchive catalog = new("data/ajarne-above-water");
string path = Folder + "." + Guid.NewGuid().ToString("N") + ".partial";
MarketArchive archive = new(path);
using HttpClient client = new(new SocketsHttpHandler { MaxConnectionsPerServer = 16 }) { Timeout = TimeSpan.FromMinutes(3) };
using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
int count = 0, index = 0;
foreach (JsonNode? item in payload["candles"]!.AsArray())
{
    CandleSeries daily = CandleSeries.Parse(item!.GetValue<string>());
    CandleSeries hourly = CandleSeries.Parse(item.GetValue<string>().Replace("/day/", "/hour/", StringComparison.Ordinal));
    Instrument market = catalog.Instrument(daily.MarketKey) ?? throw new InvalidOperationException("Run Data.cs first.");
    string coin = market.BaseCurrency!.Code;
    // Keep an extra month to work out of a name leaving the basket.
    string[] months = [.. members.Where(p => p.Value.Contains(coin))
        .SelectMany(p => new[] { p.Key, DateTime.ParseExact(p.Key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).ToString("yyyy-MM", CultureInfo.InvariantCulture) })
        .Where(m => members.ContainsKey(m)).Distinct().Order(StringComparer.Ordinal)];
    SortedDictionary<long, string[]> rows = [];
    foreach (string[] row in (await Task.WhenAll(months.Select(m => Read(coin, m)))).SelectMany(r => r))
    {
        rows[Millis(row)] = row;
    }

    List<Bar> bars = [];
    StringBuilder csv = new();
    foreach ((long ms, string[] f) in rows)
    {
        if (Number(f[5]) == 0m)
        {
            continue;
        }

        UnixNanos time = UnixNanos.FromMilliseconds(ms).AddNanos(UnixNanos.NanosPerHour);
        Bar bar = new(hourly, market.MakePrice(Number(f[1])), market.MakePrice(Number(f[2])), market.MakePrice(Number(f[3])),
            market.MakePrice(Number(f[4])), market.MakeQuantity(Number(f[5])), time, time);
        bars.Add(bar);
        csv.Append(CultureInfo.InvariantCulture, $"{coin} {ms} {bar.Open} {bar.High} {bar.Low} {bar.Close} {bar.Volume}\n");
    }

    hash.AppendData(Encoding.UTF8.GetBytes(csv.ToString()));
    await archive.WriteInstrumentsAsync([market]);
    await archive.WriteBarsAsync(bars);
    count += bars.Count;
    Console.Write($"\r{++index} markets, {count} hourly bars ");
}

string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
Console.WriteLine($"\nSHA-256 {actual}");
if (actual != Expected)
{
    throw new InvalidDataException($"Execution data differs from {Expected}. Inspect {path}.");
}

Directory.Move(path, Folder);

async Task<string[][]> Read(string coin, string month)
{
    string symbol = coin + "USDT";
    Uri address = new($"https://data.binance.vision/data/futures/um/monthly/klines/{symbol}/1h/{symbol}-1h-{month}.zip");
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            using HttpResponseMessage answer = await client.GetAsync(address);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                return [];
            }

            await using ZipArchive zip = new(await answer.EnsureSuccessStatusCode().Content.ReadAsStreamAsync());
            using StreamReader reader = new(await zip.Entries.Single().OpenAsync());
            return [.. (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => char.IsAsciiDigit(line[0])).Select(line => line.Split(','))];
        }
        catch (Exception e) when (attempt < 5 && e is HttpRequestException or IOException or OperationCanceledException)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt));
        }
    }
}

static long Millis(string[] row) => long.Parse(row[0], CultureInfo.InvariantCulture) / (row[0].Length > 13 ? 1_000 : 1);
static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
