using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;

namespace Bytex.Data;

/// <summary>
/// JSON round-tripping of instrument definitions with a type discriminator.
/// </summary>
public static class InstrumentJson
{
    private sealed record Definition(byte Precision, ushort IsoCode, string Name, CurrencyType Type);

    // Registry contents are process-local. Only the shipped definitions are
    // safe to elide from the persisted format, including on the writing host.
    private static readonly Dictionary<string, Currency> Standard = typeof(Currencies)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.FieldType == typeof(Currency))
        .Select(f => (Currency)f.GetValue(null)!)
        .ToDictionary(c => c.Code, StringComparer.Ordinal);

    private sealed class Dto
    {
        public string Kind { get; set; } = string.Empty;

        public string Id { get; set; } = string.Empty;

        public string? RawSymbol { get; set; }

        public AssetClass AssetClass { get; set; }

        public InstrumentClass InstrumentClass { get; set; }

        public string QuoteCurrency { get; set; } = string.Empty;

        public Dictionary<string, Definition>? CurrencyDefinitions { get; set; }

        public string? BaseCurrency { get; set; }

        public string? SettlementCurrency { get; set; }

        public bool IsInverse { get; set; }

        public byte PricePrecision { get; set; }

        public byte SizePrecision { get; set; }

        public string PriceIncrement { get; set; } = "0";

        public string SizeIncrement { get; set; } = "0";

        public string? Multiplier { get; set; }

        public string? LotSize { get; set; }

        public string? MaxQuantity { get; set; }

        public string? MinQuantity { get; set; }

        public string? MaxNotional { get; set; }

        public string? MinNotional { get; set; }

        public string? MaxPrice { get; set; }

        public string? MinPrice { get; set; }

        public decimal MarginInit { get; set; }

        public decimal MarginMaint { get; set; }

        /// <summary>
        /// Absent from every instrument written before the marker existed, which reads back as
        /// <see cref="Bytex.Core.Model.Instruments.MarginSource.Unrecorded"/> - the honest answer for a catalog entry
        /// whose provenance was never recorded, and what lets a stored run explain a disagreement with a fresh one.
        /// </summary>
        public MarginSource MarginSource { get; set; }

        /// <summary>Absent for a venue that publishes its maximum leverage only to a key holder.</summary>
        public decimal? MaxLeverage { get; set; }

        public decimal MakerFee { get; set; }

        public decimal TakerFee { get; set; }

        public long EventTime { get; set; }

        public long CreatedTime { get; set; }

        public Dictionary<string, string>? Info { get; set; }

        // Type-specific
        public string? Underlying { get; set; }

        public long? Activation { get; set; }

        public long? Expiration { get; set; }

        public string? Isin { get; set; }

        public string? Exchange { get; set; }

        public OptionKind? OptionKind { get; set; }

        public string? StrikePrice { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new(BytexJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        Dto dto = new()
        {
            Kind = instrument.GetType().Name,
            Id = instrument.Id.Value,
            RawSymbol = instrument.RawSymbol.Value,
            AssetClass = instrument.AssetClass,
            InstrumentClass = instrument.InstrumentClass,
            QuoteCurrency = instrument.QuoteCurrency.Code,
            BaseCurrency = instrument.BaseCurrency?.Code,
            SettlementCurrency = instrument.SettlementCurrency.Code,
            IsInverse = instrument.IsInverse,
            PricePrecision = instrument.PricePrecision,
            SizePrecision = instrument.SizePrecision,
            PriceIncrement = instrument.PriceIncrement.ToString(),
            SizeIncrement = instrument.SizeIncrement.ToString(),
            Multiplier = instrument.Multiplier.ToString(),
            LotSize = instrument.LotSize.ToString(),
            MaxQuantity = instrument.MaxQuantity?.ToString(),
            MinQuantity = instrument.MinQuantity?.ToString(),
            MaxNotional = instrument.MaxNotional?.ToString(),
            MinNotional = instrument.MinNotional?.ToString(),
            MaxPrice = instrument.MaxPrice?.ToString(),
            MinPrice = instrument.MinPrice?.ToString(),
            MarginInit = instrument.MarginInit,
            MarginMaint = instrument.MarginMaint,
            MarginSource = instrument.MarginSource,
            MaxLeverage = instrument.MaxLeverage,
            MakerFee = instrument.MakerFee,
            TakerFee = instrument.TakerFee,
            EventTime = instrument.EventTime.Value,
            CreatedTime = instrument.CreatedTime.Value,
            Info = instrument.Info.Count == 0 ? null : new Dictionary<string, string>(instrument.Info),
        };

        switch (instrument)
        {
            case CryptoFuture f:
                dto.Underlying = f.Underlying.Code;
                dto.Activation = f.Activation.Value;
                dto.Expiration = f.Expiration.Value;
                break;
            case Equity e:
                dto.Isin = e.Isin;
                break;
            case FuturesContract fc:
                dto.Underlying = fc.Underlying;
                dto.Activation = fc.Activation.Value;
                dto.Expiration = fc.Expiration.Value;
                dto.Exchange = fc.Exchange;
                break;
            case OptionContract oc:
                dto.Underlying = oc.Underlying;
                dto.Activation = oc.Activation.Value;
                dto.Expiration = oc.Expiration.Value;
                dto.Exchange = oc.Exchange;
                dto.OptionKind = oc.Kind;
                dto.StrikePrice = oc.StrikePrice.ToString();
                break;
        }

        Dictionary<string, Currency> currencies = new(StringComparer.Ordinal);
        void Include(Currency? currency)
        {
            if (currency is null)
            {
                return;
            }

            if (currencies.TryGetValue(currency.Code, out Currency? prior) && !currency.IsSameDefinition(prior))
            {
                throw new FormatException($"Conflicting definitions for {currency.Code}.");
            }

            currencies[currency.Code] = currency;
        }

        Include(instrument.QuoteCurrency);
        Include(instrument.BaseCurrency);
        Include(instrument.SettlementCurrency);
        Include(instrument.MinNotional?.Currency);
        Include(instrument.MaxNotional?.Currency);
        Include((instrument as CryptoFuture)?.Underlying);
        foreach (Currency value in currencies.Values)
        {
            if (!value.IsSameDefinition(Standard.GetValueOrDefault(value.Code)))
            {
                dto.CurrencyDefinitions ??= new(StringComparer.Ordinal);
                dto.CurrencyDefinitions.Add(value.Code, new Definition(value.Precision, value.IsoCode, value.Name, value.Type));
            }
        }

        return JsonSerializer.Serialize(dto, Options);
    }

    public static Instrument Deserialize(string json) => Decode(json, BytexJson.Strict);

    internal static Instrument ReadStored(string json) => Decode(json, Options);

    private static Instrument Decode(string json, JsonSerializerOptions options)
    {
        Dto dto = JsonSerializer.Deserialize<Dto>(json, options) ?? throw new FormatException("Invalid instrument JSON.");
        if (!Enum.IsDefined(dto.AssetClass))
        {
            throw new FormatException($"Invalid assetClass '{dto.AssetClass}'.");
        }

        if (!Enum.IsDefined(dto.InstrumentClass))
        {
            throw new FormatException($"Invalid instrumentClass '{dto.InstrumentClass}'.");
        }

        if (!Enum.IsDefined(dto.MarginSource))
        {
            throw new FormatException($"Invalid marginSource '{dto.MarginSource}'.");
        }

        if (dto.CurrencyDefinitions is not null)
        {
            foreach ((string code, Definition? definition) in dto.CurrencyDefinitions)
            {
                if (string.IsNullOrWhiteSpace(code) || definition is null || string.IsNullOrWhiteSpace(definition.Name)
                    || !Enum.IsDefined(definition.Type) || definition.Precision > Currency.MaxPrecision)
                {
                    throw new FormatException($"Invalid currency definition for '{code}'.");
                }
            }
        }
        Currency Resolve(string code)
        {
            if (dto.CurrencyDefinitions is not null && dto.CurrencyDefinitions.TryGetValue(code, out Definition? definition))
            {
                if (definition is null || string.IsNullOrWhiteSpace(definition.Name) || !Enum.IsDefined(definition.Type))
                {
                    throw new FormatException($"Invalid currency definition for {code}.");
                }

                return new Currency(code, definition.Precision, definition.IsoCode, definition.Name, definition.Type);
            }

            return Currency.FromCode(code);
        }

        Money? Limit(string? text)
        {
            if (text is null)
            {
                return null;
            }

            string[] parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || dto.CurrencyDefinitions?.ContainsKey(parts[1]) != true)
            {
                return Money.Parse(text);
            }

            decimal amount = decimal.Parse(parts[0], NumberStyles.Number, CultureInfo.InvariantCulture);
            return new Money(amount, Resolve(parts[1]));
        }

        InstrumentSpec spec = new()
        {
            Id = MarketKey.Parse(dto.Id),
            RawSymbol = dto.RawSymbol is null ? null : new Symbol(dto.RawSymbol),
            AssetClass = dto.AssetClass,
            InstrumentClass = dto.InstrumentClass,
            QuoteCurrency = Resolve(dto.QuoteCurrency),
            BaseCurrency = dto.BaseCurrency is null ? null : Resolve(dto.BaseCurrency),
            SettlementCurrency = dto.SettlementCurrency is null ? null : Resolve(dto.SettlementCurrency),
            IsInverse = dto.IsInverse,
            PricePrecision = dto.PricePrecision,
            SizePrecision = dto.SizePrecision,
            PriceIncrement = Price.Parse(dto.PriceIncrement),
            SizeIncrement = Quantity.Parse(dto.SizeIncrement),
            Multiplier = dto.Multiplier is null ? null : Quantity.Parse(dto.Multiplier),
            LotSize = dto.LotSize is null ? null : Quantity.Parse(dto.LotSize),
            MaxQuantity = dto.MaxQuantity is null ? null : Quantity.Parse(dto.MaxQuantity),
            MinQuantity = dto.MinQuantity is null ? null : Quantity.Parse(dto.MinQuantity),
            MaxNotional = Limit(dto.MaxNotional),
            MinNotional = Limit(dto.MinNotional),
            MaxPrice = dto.MaxPrice is null ? null : Price.Parse(dto.MaxPrice),
            MinPrice = dto.MinPrice is null ? null : Price.Parse(dto.MinPrice),
            MarginInit = dto.MarginInit,
            MarginMaint = dto.MarginMaint,
            MarginSource = dto.MarginSource,
            MaxLeverage = dto.MaxLeverage,
            MakerFee = dto.MakerFee,
            TakerFee = dto.TakerFee,
            EventTime = new UnixNanos(dto.EventTime),
            CreatedTime = new UnixNanos(dto.CreatedTime),
            Info = dto.Info,
        };

        return dto.Kind switch
        {
            nameof(CurrencyPair) => new CurrencyPair(spec),
            nameof(CryptoPerpetual) => new CryptoPerpetual(spec),
            nameof(CryptoFuture) => new CryptoFuture(spec, Resolve(dto.Underlying ?? dto.BaseCurrency ?? dto.QuoteCurrency), new UnixNanos(dto.Activation ?? 0), new UnixNanos(dto.Expiration ?? 0)),
            nameof(Equity) => new Equity(spec, dto.Isin),
            nameof(FuturesContract) => new FuturesContract(spec, dto.Underlying ?? string.Empty, new UnixNanos(dto.Activation ?? 0), new UnixNanos(dto.Expiration ?? 0), dto.Exchange),
            nameof(OptionContract) => new OptionContract(spec, dto.Underlying ?? string.Empty, dto.OptionKind ?? OptionKind.Call, Price.Parse(dto.StrikePrice ?? "0"), new UnixNanos(dto.Activation ?? 0), new UnixNanos(dto.Expiration ?? 0), dto.Exchange),
            _ => throw new FormatException($"Unknown instrument kind '{dto.Kind}'."),
        };
    }
}
