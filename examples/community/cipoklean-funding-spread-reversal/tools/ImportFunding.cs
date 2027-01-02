using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

if (args.Length != 3)
{
    Console.Error.WriteLine("usage: dotnet run --project tools/ImportFunding.csproj -- <catalog-path> <funding.csv> <market-key>");
    return 2;
}

string catalogPath = args[0];
string csvPath = args[1];
MarketKey marketKey = MarketKey.Parse(args[2]);

string[] lines = await File.ReadAllLinesAsync(csvPath);
if (lines.Length == 0 || lines[0] != "timestamp_ms,rate,interval_hours")
{
    throw new FormatException("expected header timestamp_ms,rate,interval_hours");
}

List<FundingRateUpdate> rates = new(lines.Length - 1);
long previous = -1;
foreach (string line in lines.Skip(1).Where(line => line.Length != 0))
{
    string[] fields = line.Split(',');
    if (fields.Length != 3)
    {
        throw new FormatException($"expected three CSV fields in {line}");
    }

    long timestampMs = long.Parse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture);
    decimal rate = decimal.Parse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture);
    int intervalHours = int.Parse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture);
    if (intervalHours <= 0)
    {
        throw new FormatException($"funding interval must be positive in {line}");
    }

    if (timestampMs <= previous)
    {
        throw new FormatException("funding rows must be strictly ordered by timestamp");
    }

    previous = timestampMs;
    UnixNanos eventTime = UnixNanos.FromMilliseconds(timestampMs);
    UnixNanos nextFundingTime = UnixNanos.FromMilliseconds(checked(timestampMs + intervalHours * 3_600_000L));
    rates.Add(new FundingRateUpdate(marketKey, rate, nextFundingTime, eventTime, eventTime));
}

MarketArchive archive = new(catalogPath);
await archive.WriteFundingRatesAsync(rates);
Console.WriteLine($"Imported {rates.Count} funding rates for {marketKey.Value} into {catalogPath}");
return 0;
