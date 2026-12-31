using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Bytex.Backtest;

/// <summary>Execution inputs for a historical run. Archive custody and the bars consumed have separate digests.</summary>
internal static class HistoricalConfiguration
{
    internal static string Hash(BacktestRunConfig run, IReadOnlyDictionary<MarketKey, Instrument> instruments)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(instruments);
        if (run.RuntimeModules.Count != 0)
        {
            throw new InvalidOperationException("Historical configuration requires self-contained strategy inputs.");
        }

        // Preserve the actual dispatch order of streams and strategies. Instrument lookup is by key.
        var runtime = run.Engine.TradingRuntime;
        var markets = run.Data.Select(d => d.MarketKey ?? d.CandleSeries?.MarketKey ??
            throw new InvalidOperationException("Missing historical market key.")).Distinct().OrderBy(k => k.Value, StringComparer.Ordinal);
        var configuration = new
        {
            Format = "bytex-historical-configuration-v1",
            run.Start,
            run.End,
            run.ClosePositionsAtEnd,
            run.Engine.StopOnRuntimeModuleFault,
            runtime.Cache,
            runtime.LoadState,
            runtime.SaveState,
            MarketDataService = runtime.MarketDataService with { LogCommands = false },
            OrderPolicy = runtime.OrderPolicy with { LogDenials = false },
            OrderCoordinator = runtime.OrderCoordinator with { LogEvents = false },
            Venues = run.Venues.Select(VenueSettings).ToArray(),
            Data = run.Data.Select(d => new
            {
                DataKind = d.DataKind.ToLowerInvariant(),
                MarketKey = d.MarketKey ?? d.CandleSeries?.MarketKey,
                d.CandleSeries,
                d.Start,
                d.End,
            }),
            Instruments = markets.Select(key => instruments.TryGetValue(key, out Instrument? instrument) && instrument.Id == key
                ? Economics(instrument) : throw new InvalidOperationException("Missing or mismatched historical instrument.")),
            Strategies = run.Strategies.Select(StrategySettings),
        };

        JsonElement element = JsonSerializer.SerializeToElement(configuration, BytexJson.Options);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonical(writer, element);
        }
        return Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan));
    }

    private static BacktestVenueConfig VenueSettings(BacktestVenueConfig venue)
    {
        // Keep all execution knobs, including the actual per-venue FillModelSeed. Parse balances
        // exactly as ToVenueConfig does so decimal formatting does not distinguish equal amounts.
        return venue with
        {
            StartingBalances = venue.StartingBalances.Select(Money.Parse)
                .GroupBy(balance => balance.Currency)
                .OrderBy(group => group.Key.Code, StringComparer.Ordinal)
                .Select(group => new Money(group.Sum(balance => balance.Amount), group.Key).ToString()).ToArray(),
            Fees = venue.Fees is { } fees ? fees with { Note = null, Mode = fees.Mode.ToLowerInvariant() } : null,
            MarginModel = venue.MarginModel is { } margin ? margin with { Kind = margin.NormalizedKind() } : null,
            Modules = venue.Modules.Select(module =>
                module.Name.Equals(SimulationCapabilities.RolloverInterest, StringComparison.OrdinalIgnoreCase)
                    ? module with { Name = SimulationCapabilities.RolloverInterest } : module).ToArray(),
            FeeModel = venue.FeeModel is { } model ? model with
            {
                Kind = model.NormalizedKind() switch
                {
                    "makertaker" => FeeModelConfig.MakerTaker,
                    "percontract" => FeeModelConfig.PerContract,
                    var kind => kind,
                },
                Amount = model.Amount is null ? null : Money.Parse(model.Amount).ToString(),
                MakerAmount = model.MakerAmount is null ? null : Money.Parse(model.MakerAmount).ToString(),
            } : null,
        };
    }

    private static object Economics(Instrument instrument)
    {
        static object? Unit(Currency? currency) => currency is null ? null : new { currency.Code, currency.Precision };
        // Contract dates define what is traded. EventTime and CreatedTime only date the archived definition.
        object? terms = instrument switch
        {
            CurrencyPair or CryptoPerpetual => null,
            Equity equity => new { Family = "equity", equity.Isin },
            CryptoFuture crypto => new
            {
                Family = "cryptoFuture", Underlying = Unit(crypto.Underlying), crypto.Activation, crypto.Expiration,
            },
            FuturesContract future => new
            {
                Family = "future", future.Underlying, future.Exchange, future.Activation, future.Expiration,
            },
            OptionContract option => new
            {
                Family = "option", option.Underlying, option.Exchange, option.Activation, option.Expiration,
                option.Kind, StrikePrice = option.StrikePrice.Value,
            },
            _ => throw new InvalidOperationException("Unsupported historical instrument family."),
        };
        return new
        {
            instrument.Id,
            instrument.AssetClass,
            instrument.InstrumentClass,
            Terms = terms,
            instrument.IsInverse,
            Base = Unit(instrument.BaseCurrency),
            Quote = Unit(instrument.QuoteCurrency),
            Settlement = Unit(instrument.SettlementCurrency),
            instrument.PricePrecision,
            instrument.SizePrecision,
            PriceIncrement = instrument.PriceIncrement.Value,
            SizeIncrement = instrument.SizeIncrement.Value,
            Multiplier = instrument.Multiplier.Value,
            LotSize = instrument.LotSize.Value,
            MaxQuantity = instrument.MaxQuantity?.Value,
            MinQuantity = instrument.MinQuantity?.Value,
            instrument.MaxNotional,
            instrument.MinNotional,
            MaxPrice = instrument.MaxPrice?.Value,
            MinPrice = instrument.MinPrice?.Value,
            instrument.MarginInit,
            instrument.MarginMaint,
            instrument.MaxLeverage,
            instrument.MakerFee,
            instrument.TakerFee,
        };
    }

    private static object StrategySettings(StrategyDefinition strategy)
    {
        StrategyConfig config = strategy.Config ?? new StrategyConfig();
        if (config.GetType() != typeof(StrategyConfig) || strategy.Payload.ValueKind == JsonValueKind.Undefined ||
            (strategy.Payload.ValueKind == JsonValueKind.Object &&
             strategy.Payload.EnumerateObject().Any(p => p.Name.Equals("documentPath", StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidOperationException("A historical strategy must carry its behavior inline.");
        }

        bool document = strategy.ProviderId == "bytex.document";
        if (document && strategy.Payload.ValueKind == JsonValueKind.Object && strategy.Payload.TryGetProperty("document", out _))
        {
            // Mirror DocumentStrategyProvider.ParsePayload: explicit node settings
            // take precedence and Boolean options combine according to their defaults.
            StrategyConfig embedded = strategy.Payload.Deserialize<StrategyConfig>(BytexJson.Options)!;
            config = config with
            {
                OmsType = config.OmsType != Core.Model.OmsType.Unspecified ? config.OmsType : embedded.OmsType,
                ExternalOrderClaims = config.ExternalOrderClaims.Count > 0 ? config.ExternalOrderClaims : embedded.ExternalOrderClaims,
                ManageContingentOrders = config.ManageContingentOrders || embedded.ManageContingentOrders,
                ManageGtdExpiry = config.ManageGtdExpiry || embedded.ManageGtdExpiry,
                UseHyphensInClientOrderIds = config.UseHyphensInClientOrderIds && embedded.UseHyphensInClientOrderIds,
            };
        }

        return new
        {
            strategy.ProviderId,
            // Other providers can use Name to select executable code, as bytex.importable does.
            Implementation = document ? null : strategy.Name,
            config.OmsType,
            config.ExternalOrderClaims,
            config.ManageContingentOrders,
            config.ManageGtdExpiry,
            config.UseHyphensInClientOrderIds,
            Payload = document ? DocumentSettings(strategy.Payload) : strategy.Payload,
        };
    }

    // Only the document provider defines which names are presentation. A parameter named
    // "name" or a node ID used in an edge remains significant, as does every opaque plugin field.
    private static JsonElement DocumentSettings(JsonElement payload)
    {
        var root = JsonNode.Parse(payload.GetRawText(), new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject
            ?? throw new InvalidOperationException("Expected an inline strategy document.");
        if (root["warmupHistory"] is not null)
        {
            throw new InvalidOperationException("Historical warm-up must come from the selected input streams.");
        }
        JsonObject document = root;
        if (root.TryGetPropertyValue("document", out JsonNode? inline))
        {
            document = inline?.AsObject() ?? throw new InvalidOperationException("Empty inline strategy document.");
            Remove(root, "strategyId", "runtimeModuleId", "orderIdTag", "logEvents", "logCommands",
                "emitDecisionEvents", "decisionHistory", "warmupHistory", "omsType", "externalOrderClaims",
                "manageContingentOrders", "manageGtdExpiry", "useHyphensInClientOrderIds");
            if (root["parameterOverrides"] is JsonObject overrides)
            {
                NormalizeDecimals(overrides, overrides.Select(p => p.Key).ToArray());
            }
        }

        Remove(document, "id", "name", "description", "metadata", "layout");
        if (document["fees"] is JsonObject fees)
        {
            fees.Remove("note");
            NormalizeDecimals(fees, "maker", "taker", "perFill");
        }
        if (document["account"] is JsonObject account) { NormalizeDecimals(account, "leverage"); }
        foreach (JsonObject parameter in Items(document, "parameters"))
        {
            Remove(parameter, "label", "description");
            if (parameter["type"]?.GetValue<string>() is null or "decimal" or "int")
            {
                NormalizeDecimals(parameter, "value", "min", "max", "step");
            }
        }
        foreach (JsonObject node in Items(document, "nodes")) { node.Remove("label"); }
        foreach (JsonObject phase in Items(document, "phases")) { phase.Remove("name"); }
        // An otherwise empty wrapper describes the bare document.
        return JsonSerializer.SerializeToElement(root.Count == 1 ? document : root);

        static IEnumerable<JsonObject> Items(JsonObject obj, string name) =>
            obj[name]?.AsArray().OfType<JsonObject>() ?? [];

        static void Remove(JsonObject obj, params string[] names)
        {
            foreach (string name in names) { obj.Remove(name); }
        }

        static void NormalizeDecimals(JsonObject obj, params string[] names)
        {
            foreach (string name in names)
            {
                if (obj[name] is JsonValue value && value.TryGetValue<string>(out string? text) &&
                    decimal.TryParse(text, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out decimal amount))
                {
                    obj[name] = amount;
                }
            }
        }
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                string? previous = null;
                foreach (JsonProperty property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (property.Name == previous) { throw new InvalidDataException("Duplicate historical setting."); }
                    previous = property.Name;
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in value.EnumerateArray()) { WriteCanonical(writer, item); }
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(Number(value.GetRawText()));
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    // Factor an exact JSON number into integer digits and a decimal exponent. This also handles
    // plugin parameters beyond decimal precision without rounding distinct values to the same hash.
    private static string Number(string raw)
    {
        int suffix = raw.IndexOfAny(['e', 'E']);
        long exponent = 0;
        if (suffix >= 0)
        {
            exponent = long.Parse(raw.AsSpan(suffix + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            raw = raw[..suffix];
        }
        int point = raw.IndexOf('.');
        if (point >= 0)
        {
            exponent = checked(exponent - (raw.Length - point - 1));
            raw = raw.Remove(point, 1);
        }
        bool negative = raw[0] == '-';
        string digits = raw[(negative ? 1 : 0)..].TrimStart('0');
        if (digits.Length == 0) { return "0"; }
        string significant = digits.TrimEnd('0');
        exponent = checked(exponent + (digits.Length - significant.Length));
        return (negative ? "-" : "") + significant + "e" + exponent.ToString(CultureInfo.InvariantCulture);
    }
}
