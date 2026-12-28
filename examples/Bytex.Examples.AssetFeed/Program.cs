using System.Globalization;
using Bytex.Examples.AssetFeed;

int days = AssetFeedDownload.DefaultDays;
if (args is not ["download", var assetClass, var identifier, var path, .. var rest]
    || rest.Length > 1
    || (rest.Length == 1 && !int.TryParse(rest[0], CultureInfo.InvariantCulture, out days)))
{
    Console.Error.WriteLine("usage: download <crypto|stock|etf|forex|commodity> <identifier> <output.json> [days]");
    return 2;
}

string? apiKey = Environment.GetEnvironmentVariable("ASSETFEED_API_KEY");
if (string.IsNullOrWhiteSpace(apiKey))
{
    Console.Error.WriteLine("Set ASSETFEED_API_KEY to your AssetFeed API key.");
    return 2;
}

try
{
    using HttpClient http = new();
    DailySeries series = await AssetFeedDownload.FetchAsync(http, apiKey, assetClass, identifier, days).ConfigureAwait(false);
    await File.WriteAllTextAsync(path, series.ToJson()).ConfigureAwait(false);

    Console.WriteLine($"Wrote {series.Series.Count} days to {path}.");
    return 0;
}
catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
