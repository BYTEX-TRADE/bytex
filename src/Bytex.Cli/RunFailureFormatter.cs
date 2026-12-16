using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Okx;
using Bytex.Live;
using Bytex.Live.Network;
using Microsoft.Extensions.Logging;

namespace Bytex.Cli;

/// <summary>
/// Turns expected startup and runtime failures from <c>bytex run</c> into single-line diagnostics on standard error
/// and keeps console logger exception stack traces hidden unless Debug or Trace logging is requested.
/// </summary>
internal static class RunFailureFormatter
{
    private const string MissingCredentialPrefix = "Missing credential: set the configuration value or the ";
    private const string MissingCredentialSuffix = " environment variable.";

    public static bool IsVerboseLevel(string level) =>
        Enum.TryParse(level, true, out LogLevel parsed) && parsed <= LogLevel.Debug;

    public static ILoggerFactory WrapLogging(ILoggerFactory inner, bool verbose) =>
        verbose ? inner : new CompactExceptionLoggerFactory(inner);

    public static void WriteError(Exception exception, TradingNodeConfig? nodeConfig, bool verbose, bool cancelled)
    {
        Exception root = exception is AggregateException agg && agg.InnerExceptions.Count == 1
            ? agg.InnerExceptions[0]
            : exception;

        if (TryFormatExpected(root, nodeConfig, cancelled, out string? line))
        {
            Console.Error.WriteLine(line);
            if (verbose)
            {
                Console.Error.WriteLine(root);
            }

            return;
        }

        if (verbose)
        {
            Console.Error.WriteLine(root);
            return;
        }

        Console.Error.WriteLine($"Unexpected failure ({root.GetType().Name}): {root.Message} (re-run with --log-level Debug for stack trace)");
    }

    private static bool TryFormatExpected(Exception e, TradingNodeConfig? nodeConfig, bool cancelled, out string? message)
    {
        switch (e)
        {
            case OperationCanceledException when cancelled:
                message = "Trading node stopped before startup completed.";
                return true;

            case FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException:
                message = e.Message;
                return true;

            case JsonException:
                message = e.Message;
                return true;

            case InvalidOperationException when e.Message.StartsWith(MissingCredentialPrefix, StringComparison.Ordinal):
                message = FormatMissingCredential(e.Message);
                return true;

            case InvalidOperationException:
                message = e.Message;
                return true;

            case ArgumentException:
                message = e.Message.Split(" (Parameter", StringSplitOptions.None)[0];
                return true;

            case VenueHttpException http:
                message = FormatHttpRefusal(http, nodeConfig);
                return true;

            case BybitApiException bybit:
                message = $"BYBIT refused request ({bybit.Code.ToString(CultureInfo.InvariantCulture)}): {bybit.Message}";
                return true;

            case OkxApiException okx:
                message = $"OKX refused request ({okx.Code}): {okx.Message}";
                return true;

            case BitgetApiException bitget:
                message = $"BITGET refused request ({bitget.Code}): {bitget.Message}";
                return true;

            case GateApiException gate:
                message = gate.Label.Length > 0 ? $"GATE refused request ({gate.Label}): {gate.Message}" : $"GATE refused request: {gate.Message}";
                return true;

            case KrakenApiException kraken:
                message = $"KRAKEN refused request ({kraken.Code}): {kraken.Message}";
                return true;

            case KucoinApiException kucoin:
                message = $"KUCOIN refused request ({kucoin.Code}): {kucoin.Message}";
                return true;

            case HyperliquidApiException hyperliquid:
                message = $"HYPERLIQUID refused request ({hyperliquid.HttpStatus.ToString(CultureInfo.InvariantCulture)}): {hyperliquid.Detail}";
                return true;

            case HttpRequestException or SocketException or TimeoutException or AuthenticationException or WebSocketException:
                message = $"Connection failed: {e.Message}";
                return true;

            default:
                message = null;
                return false;
        }
    }

    private static string FormatMissingCredential(string raw)
    {
        int start = MissingCredentialPrefix.Length;
        int end = raw.IndexOf(MissingCredentialSuffix, start, StringComparison.Ordinal);
        if (end <= start)
        {
            return raw;
        }

        string variable = raw[start..end];
        int underscore = variable.IndexOf('_', StringComparison.Ordinal);
        string venue = underscore > 0 ? variable[..underscore] : "CREDENTIAL";
        return $"{venue}: missing credential {variable}";
    }

    private static string FormatHttpRefusal(VenueHttpException http, TradingNodeConfig? nodeConfig)
    {
        (string request, string? rawUrl) = ExtractRequest(http.Message);
        string venue = ResolveVenue(http, rawUrl, nodeConfig);
        string status = ((int)http.StatusCode).ToString(CultureInfo.InvariantCulture);
        string? reason = ExtractBodyReason(http.Body);
        return string.IsNullOrEmpty(reason)
            ? $"{venue} refused {request} with {status}"
            : $"{venue} refused {request} with {status}: {reason}";
    }

    private static (string Request, string? RawUrl) ExtractRequest(string message)
    {
        int returnedAt = message.IndexOf(" returned ", StringComparison.Ordinal);
        if (returnedAt <= 0)
        {
            return ("request", null);
        }

        string prefix = message[..returnedAt].Trim();
        int space = prefix.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0 || space >= prefix.Length - 1)
        {
            return (prefix, null);
        }

        string method = prefix[..space];
        string url = prefix[(space + 1)..];
        string path = StripHostAndQuery(url);
        return ($"{method} {path}", url);
    }

    private static string StripHostAndQuery(string url)
    {
        string withoutQuery = url;
        int query = withoutQuery.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0)
        {
            withoutQuery = withoutQuery[..query];
        }

        if (Uri.TryCreate(withoutQuery, UriKind.Absolute, out Uri? uri))
        {
            return uri.AbsolutePath;
        }

        return withoutQuery;
    }

    private static string ResolveVenue(VenueHttpException http, string? rawUrl, TradingNodeConfig? nodeConfig)
    {
        if (nodeConfig is not null)
        {
            if (rawUrl is not null && Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri))
            {
                string authority = uri.GetLeftPart(UriPartial.Authority);
                foreach (ClientEntry entry in nodeConfig.DataClients.Concat(nodeConfig.ExecutionClients))
                {
                    if (!string.Equals(entry.Factory, "SANDBOX", StringComparison.OrdinalIgnoreCase)
                        && entry.Config is JsonElement el
                        && el.ValueKind == JsonValueKind.Object
                        && el.TryGetProperty("baseUrlHttp", out JsonElement baseUrl)
                        && baseUrl.ValueKind == JsonValueKind.String
                        && baseUrl.GetString() is { } configured
                        && configured.StartsWith(authority, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry.Factory.ToUpperInvariant();
                    }
                }
            }

            if (http.StackTrace is { } trace)
            {
                const string marker = "Bytex.Adapters.";
                int idx = trace.IndexOf(marker, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    int start = idx + marker.Length;
                    int dot = trace.IndexOf('.', start);
                    if (dot > start)
                    {
                        return trace[start..dot].ToUpperInvariant();
                    }
                }
            }

            List<string> venues = nodeConfig.DataClients.Concat(nodeConfig.ExecutionClients)
                .Select(c => c.Factory.ToUpperInvariant())
                .Where(f => f != "SANDBOX")
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (venues.Count == 1)
            {
                return venues[0];
            }
        }

        return "Venue";
    }

    private static string? ExtractBodyReason(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (string field in new[] { "msg", "message", "retMsg", "error", "reason", "detail" })
                {
                    if (doc.RootElement.TryGetProperty(field, out JsonElement val) && val.ValueKind == JsonValueKind.String)
                    {
                        string? text = val.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            return LogText.Truncate(text.Trim(), 200);
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return LogText.Truncate(body.Trim(), 200);
    }

    private sealed class CompactExceptionLoggerFactory(ILoggerFactory inner) : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

        public ILogger CreateLogger(string categoryName) => new CompactExceptionLogger(inner.CreateLogger(categoryName));

        public void Dispose() => inner.Dispose();
    }

    private sealed class CompactExceptionLogger(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is null)
            {
                inner.Log(logLevel, eventId, state, null, formatter);
                return;
            }

            inner.Log(logLevel, eventId, state, null, (s, _) =>
            {
                string message = formatter(s, null);
                return string.IsNullOrEmpty(exception.Message) ? message : $"{message}: {exception.Message}";
            });
        }
    }
}
