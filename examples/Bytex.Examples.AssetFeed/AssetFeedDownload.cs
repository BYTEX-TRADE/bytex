using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Bytex.Examples.AssetFeed;

/// <summary>
/// Fetches the last days (seven unless asked otherwise) of one asset from <c>get_chart_data</c>: once for mentions and once for the sentiment
/// index.
/// </summary>
public static class AssetFeedDownload
{
    // API reference: https://assetfeed.com/market-data/api?utm_source=github&utm_medium=pr&utm_campaign=integrations&utm_content=bytex
    private const string Endpoint = "https://api.assetfeed.com/api/v2/get_chart_data";

    public const int DefaultDays = 7;

    public static async Task<DailySeries> FetchAsync(
        HttpClient http, string apiKey, string assetClass, string identifier, int days = DefaultDays,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetClass);
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);

        Dictionary<DateOnly, decimal?> mentions =
            await FetchKindAsync(http, apiKey, assetClass, identifier, "mentions", days, cancellationToken).ConfigureAwait(false);

        Dictionary<DateOnly, decimal?> mood;
        try
        {
            mood = await FetchKindAsync(http, apiKey, assetClass, identifier, "index", days, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            // The API's answer for an asset that has no data of this kind. The mentions are still worth having.
            mood = [];
        }

        DailyPoint[] points =
        [
            .. mentions.Keys.Union(mood.Keys).Order()
                .Select(day => new DailyPoint(day, mentions.GetValueOrDefault(day), mood.GetValueOrDefault(day))),
        ];

        return new DailySeries(assetClass, identifier, points);
    }

    private static async Task<Dictionary<DateOnly, decimal?>> FetchKindAsync(
        HttpClient http, string apiKey, string assetClass, string identifier, string kind, int days,
        CancellationToken cancellationToken)
    {
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{Endpoint}?class={Uri.EscapeDataString(assetClass)}&identifier={Uri.EscapeDataString(identifier)}&kind={kind}&days={days}");

        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"AssetFeed refused {kind} of {assetClass} '{identifier}' (HTTP {(int)response.StatusCode}): {Reason(response.StatusCode, body)}"),
                inner: null,
                response.StatusCode);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);

            Dictionary<DateOnly, decimal?> values = [];
            foreach (JsonElement point in document.RootElement.GetProperty("data").GetProperty("series").EnumerateArray())
            {
                DateOnly day = DateOnly.ParseExact(point.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                JsonElement value = point.GetProperty("value");
                values[day] = value.ValueKind == JsonValueKind.Null ? null : value.GetDecimal();
            }

            return values;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            throw new InvalidDataException($"AssetFeed sent an unreadable answer for {kind} of {assetClass} '{identifier}'.", ex);
        }
    }

    /// <summary>The server's own explanation when it sends one, otherwise what the status usually means.</summary>
    private static string Reason(HttpStatusCode status, string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            JsonElement holder = root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object ? error : root;
            if (holder.TryGetProperty("message", out JsonElement message) && message.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not the API's JSON (a proxy page, an empty body): fall back to the status.
        }

        return status switch
        {
            HttpStatusCode.Unauthorized => "the API key was not accepted.",
            HttpStatusCode.TooManyRequests => "this key has no requests left for now.",
            _ => "the request was not accepted.",
        };
    }
}
