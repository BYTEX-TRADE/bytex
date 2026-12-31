using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest;

/// <summary>
/// Historical reads project the arrival stamp onto exchange time. Only actual dispatches enter
/// the fingerprint. The caller supplies complete timestamp groups across all configured streams.
/// </summary>
internal sealed class HistoricalInputs(IReadOnlyDictionary<MarketKey, Instrument> instruments) : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<MarketKey, (string Market, string Unit)> _markets = [];
    private readonly Dictionary<CandleSeries, string> _series = [];
    private readonly Dictionary<MarketKey, int> _marketOrder = [];
    private readonly Dictionary<(MarketKey, long, PriceType), int> _seriesOrder = [];
    private readonly SortedDictionary<string, byte[]> _sameClose = new(StringComparer.Ordinal);
    private bool _orderLocked;
    private readonly IncrementalHash _candles = Begin("bytex-candles-v1\n"u8);
    private readonly IncrementalHash _all = Begin("bytex-historical-inputs-v1\n"u8);
    private Position? _last;
    private long? _warmupThrough;
    private bool _mixed;
    private string? _digest;

    internal long Count { get; private set; }

    // Resolve document references before sorting any streams. Undeclared inputs follow the
    // declared ones in native identity order, independently of archive or loader enumeration.
    internal void SetDocumentOrder(IEnumerable<MarketKey> markets, IEnumerable<CandleSeries> series)
    {
        if (_orderLocked)
        {
            throw new InvalidOperationException("Historical dispatch order is already fixed.");
        }

        _orderLocked = true;
        foreach (var market in markets)
        {
            _marketOrder.TryAdd(market, _marketOrder.Count);
        }

        foreach (var candle in series)
        {
            if (candle.IsProvider)
            {
                _seriesOrder.TryAdd((candle.MarketKey, Interval(candle), candle.Spec.PriceType), _seriesOrder.Count);
            }
        }
    }

    internal IData Normalize(IData item) => item switch
    {
        Bar bar => bar with { CreatedTime = bar.EventTime },
        QuoteTick quote => quote with { CreatedTime = quote.EventTime },
        TradeTick trade => trade with { CreatedTime = trade.EventTime },
        FundingRateUpdate rate => rate with { CreatedTime = rate.EventTime },
        OrderBookDelta delta => delta with { CreatedTime = delta.EventTime },
        OrderBookDepth depth => depth with
        {
            CreatedTime = depth.EventTime,
            Bids = Array.AsReadOnly(depth.Bids.ToArray()),
            Asks = Array.AsReadOnly(depth.Asks.ToArray())
        },
        _ => throw new InvalidDataException("Unsupported historical archive event.")
    };

    internal static long Interval(CandleSeries series)
    {
        SamplingRule rule = series.Spec;
        if (!series.IsProvider || rule.Step <= 0 || !Enum.IsDefined(rule.PriceType))
        {
            throw new InvalidDataException("Historical candles require a confirmed provider series and a positive fixed step.");
        }

        // IntervalNanos uses unchecked arithmetic. A wrapped interval must never select a different open.
        long unit = rule.Aggregation switch
        {
            SamplingMethod.Millisecond => UnixNanos.NanosPerMillisecond,
            SamplingMethod.Second => UnixNanos.NanosPerSecond,
            SamplingMethod.Minute => UnixNanos.NanosPerMinute,
            SamplingMethod.Hour => UnixNanos.NanosPerHour,
            SamplingMethod.Day => UnixNanos.NanosPerDay,
            SamplingMethod.Week => 7 * UnixNanos.NanosPerDay,
            _ => throw new InvalidDataException("Historical candle interval is not a fixed UTC duration.")
        };
        if (rule.Step > long.MaxValue / unit)
        {
            throw new InvalidDataException("Historical candle interval overflows nanoseconds.");
        }

        return checked(rule.Step * unit);
    }

    internal static long OpenTime(Bar bar)
    {
        if (bar.IsRevision)
        {
            throw new InvalidDataException("A provisional candle is not a historical close.");
        }

        long step = Interval(bar.CandleSeries);
        long close = bar.EventTime.Value;
        if (close < step || close % step != 0)
        {
            throw new InvalidDataException("Historical candle open is outside the nonnegative UTC interval grid.");
        }

        return close - step;
    }

    // Lab inserts funding before bars, then quotes and trades per market, then depth.
    // Books share one priority so sequence wins over snapshot versus delta representation.
    private enum Kind { Warmup, Funding, Candle, Tick, Book }
    private enum Part { None, Quote, Trade, Clear, Update, Depth }
    private readonly record struct Position(long Time, Kind Stream, string Series, int Rank,
        ulong Sequence = 0, Part Portion = Part.None)
        : IComparable<Position>
    {
        public int CompareTo(Position other)
        {
            int order = Time.CompareTo(other.Time);
            if (order != 0)
            {
                return order;
            }

            order = ((int)Stream).CompareTo((int)other.Stream);
            if (order != 0)
            {
                return order;
            }

            order = Rank.CompareTo(other.Rank);
            if (order != 0)
            {
                return order;
            }

            order = string.CompareOrdinal(Series, other.Series);
            if (order != 0)
            {
                return order;
            }

            order = Sequence.CompareTo(other.Sequence);
            return order != 0 ? order : ((int)Portion).CompareTo((int)other.Portion);
        }

        internal void RequireAfter(Position previous)
        {
            if (CompareTo(previous) <= 0)
            {
                throw new InvalidDataException("Duplicate, ambiguous or out-of-order historical event.");
            }

            if (Stream != Kind.Book || previous.Stream != Kind.Book || Time != previous.Time || Series != previous.Series)
            {
                return;
            }

            // OrderId identifies an order, not an update ordinal. The only same-sequence pair
            // with a defined order is an explicit reset followed by one delta in that group.
            if (previous.Sequence == 0 || (Sequence == previous.Sequence &&
                !(previous.Portion == Part.Clear && Portion == Part.Update)))
            {
                throw new InvalidDataException("Historical book updates lack an unambiguous exchange sequence.");
            }
        }
    }

    internal IReadOnlyList<IData> Order(IEnumerable<IData> normalized) => Order(normalized, warmup: false);

    // Each strategy applies its own primary-last warm-up rule. Shared receipts use the
    // canonical union of the candles consumed by all strategies.
    internal IReadOnlyList<IData> OrderWarmup(IEnumerable<IData> normalized) => Order(normalized, warmup: true);

    private IReadOnlyList<IData> Order(IEnumerable<IData> normalized, bool warmup)
    {
        _orderLocked = true;
        var rows = normalized.Select(item =>
        {
            if (warmup && item is not Bar)
            {
                throw new InvalidDataException("Warm-up requires candles.");
            }

            var key = Identify(item);
            return (Item: item, Position: warmup ? key with { Stream = Kind.Warmup, Rank = 0 } : key);
        }).ToArray();
        Array.Sort(rows, static (a, b) => a.Position.CompareTo(b.Position));
        var result = new IData[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            if (i != 0)
            {
                rows[i].Position.RequireAfter(rows[i - 1].Position);
            }

            result[i] = rows[i].Item;
        }
        return result;
    }

    private Position Identify(IData item)
    {
        if (item is null) { throw new InvalidDataException("A historical event cannot be null."); }
        if (item.EventTime != item.CreatedTime || item.EventTime.Value < 0 || item.MarketKey is not { } key)
        {
            throw new InvalidDataException("Historical event must be normalized to a nonnegative market event time.");
        }

        var (market, unit) = Market(key);
        long time = item.EventTime.Value;
        int rank = _marketOrder.GetValueOrDefault(key, int.MaxValue);
        switch (item)
        {
            case Bar bar:
                long open = OpenTime(bar);
                if (bar.Low.Value <= 0 || bar.Low > bar.Open || bar.Low > bar.Close ||
                    bar.High < bar.Open || bar.High < bar.Close || bar.Volume.Value < 0)
                {
                    throw new InvalidDataException("Invalid historical candle price range or volume.");
                }

                if (!_series.TryGetValue(bar.CandleSeries, out var identity))
                {
                    string basis = bar.CandleSeries.Spec.PriceType.ToString().ToUpperInvariant();
                    identity = string.Create(CultureInfo.InvariantCulture, $"{market}|{time - open}|{basis}|{unit}");
                    _series.Add(bar.CandleSeries, identity);
                }
                int seriesRank = _seriesOrder.GetValueOrDefault((key, time - open, bar.CandleSeries.Spec.PriceType), int.MaxValue);
                return new(time, Kind.Candle, identity, seriesRank);
            case FundingRateUpdate funding when funding.NextFundingTime is not { Value: < 0 }:
                return new(time, Kind.Funding, market, rank);
            case QuoteTick quote when quote.Bid > quote.Ask:
                throw new InvalidDataException("A historical quote cannot have a bid above its ask.");
            case QuoteTick quote when quote.Bid.Value > 0 && quote.Ask.Value > 0:
                return new(time, Kind.Tick, market, rank, Portion: Part.Quote);
            case TradeTick trade when trade.Price.Value > 0 && trade.Size.IsPositive &&
                Enum.IsDefined(trade.Aggressor) && !string.IsNullOrWhiteSpace(trade.TradeId.Value):
                return new(time, Kind.Tick, market, rank, Portion: Part.Trade);
            case OrderBookDepth depth when depth.Bids.All(level => level.Price.Value > 0m) &&
                                          depth.Asks.All(level => level.Price.Value > 0m):
                // Depth can arrive in either order. Empty levels do not contribute to the touch.
                decimal bestBid = depth.Bids.Max(level => level.Size.IsPositive ? level.Price.Value : (decimal?)null) ?? 0m;
                if (depth.Asks.Any(level => level.Size.IsPositive && level.Price.Value < bestBid))
                {
                    throw new InvalidDataException("Historical depth cannot have an executable bid above its ask.");
                }
                return new(time, Kind.Book, market, rank, depth.Sequence, Part.Depth);
            case OrderBookDelta delta when delta.Action == BookAction.Clear:
                return new(time, Kind.Book, market, rank, delta.Sequence, Part.Clear);
            case OrderBookDelta delta when Enum.IsDefined(delta.Action) && Enum.IsDefined(delta.Order.Side) &&
                (delta.Action == BookAction.Delete || delta.Order.Price.Value > 0m):
                return new(time, Kind.Book, market, rank, delta.Sequence, Part.Update);
            default:
                throw new InvalidDataException("Invalid or unsupported historical event.");
        }
    }

    private (string Market, string Unit) Market(MarketKey key)
    {
        if (_markets.TryGetValue(key, out var known))
        {
            return known;
        }

        if (!instruments.TryGetValue(key, out var instrument) || instrument.Id != key)
        {
            throw new InvalidDataException("Missing or mismatched historical instrument.");
        }

        string venue = instrument.Venue.Value;
        string symbol = instrument.RawSymbol.Value;
        string settlement = instrument.SettlementCurrency.Code;
        string? asset = instrument.BaseCurrency?.Code;
        bool inverse = instrument.IsInverse;
        (string family, string? unit) = instrument switch
        {
            CurrencyPair => ("SPOT", asset),
            CryptoPerpetual => (inverse ? "INVERSE-PERPETUAL" : "LINEAR-PERPETUAL", inverse ? "CONTRACT" : asset),
            CryptoFuture future => (inverse ? "INVERSE-FUTURE" : "LINEAR-FUTURE", inverse ? "CONTRACT" : future.Underlying.Code),
            Equity => ("EQUITY", "SHARE"),
            FuturesContract => ("FUTURE", "CONTRACT"),
            OptionContract => ("OPTION", "CONTRACT"),
            _ => throw new InvalidDataException("Unsupported historical instrument family.")
        };
        if (Invalid(venue) || Invalid(symbol) || Invalid(settlement) || unit is null || Invalid(unit))
        {
            throw new InvalidDataException("Ambiguous historical market identity.");
        }

        string name = $"{venue}|{symbol}|{family}|{settlement}";
        if (_markets.Values.Any(existing => existing.Market == name))
        {
            throw new InvalidDataException("More than one market maps to the same historical identity.");
        }

        return _markets[key] = (name, unit);
    }

    private static bool Invalid(string? field) => string.IsNullOrEmpty(field) ||
        field.Any(c => !(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '.' or '_' or '-'));

    // Keep both streams until the first non-candle. A late funding or book update must bind
    // every earlier candle as well, even across a warmup or chunk boundary.
    internal void ObserveWarmup(Bar bar) => Record(bar, warmup: true);

    internal void Observe(IData item) => Record(item, warmup: false);

    private void Record(IData item, bool warmup)
    {
        if (_digest is not null)
        {
            throw new InvalidOperationException("Historical input fingerprint is complete.");
        }

        _orderLocked = true;
        Position position = Identify(item);
        // A pre-roll close at Start precedes an opening quote at Start. It may never
        // overlap an active candle, appear again in the main window, or follow a dispatch.
        if (warmup)
        {
            if (_last is { Stream: not Kind.Warmup })
            {
                throw new InvalidDataException("Historical warm-up must finish before ordinary dispatch.");
            }

            position = position with { Stream = Kind.Warmup };
        }
        else if (_warmupThrough is { } through && (item is Bar active ? OpenTime(active) : position.Time) < through)
        {
            throw new InvalidDataException("Historical warm-up extends into the trading window.");
        }
        if (_last is { } last && !(item is Bar && last.Time == position.Time && last.Stream == position.Stream))
        {
            position.RequireAfter(last);
            if (_sameClose.Count != 0)
            {
                FlushClose();
            }
        }

        if (item is Bar bar)
        {
            string row = string.Create(CultureInfo.InvariantCulture,
                $"{position.Series}|{OpenTime(bar)}|{Number(bar.Open.Value)}|{Number(bar.High.Value)}|{Number(bar.Low.Value)}|{Number(bar.Close.Value)}|{Number(bar.Volume.Value)}\n");
            byte[] bytes = Utf8.GetBytes(row);
            if (!_sameClose.TryAdd(position.Series, bytes))
            {
                throw new InvalidDataException("Duplicate historical candle slot.");
            }

            if (!warmup)
            {
                _all.AppendData("CANDLE|"u8);
                _all.AppendData(bytes);
            }
        }
        else
        {
            string unit = _markets[item.MarketKey!.Value].Unit;
            _all.AppendData(Utf8.GetBytes(EventRow(item, position, unit)));
            _mixed = true;
        }

        if (warmup)
        {
            _warmupThrough = position.Time;
        }

        _last = position;
        Count++;
    }

    // Candle v1 sorts equal closes by ordinal native identity regardless of callback order.
    // Only the current close is buffered. Active mixed rows were hashed at dispatch above.
    private void FlushClose()
    {
        foreach (var bytes in _sameClose.Values)
        {
            if (!_mixed)
            {
                _candles.AppendData(bytes);
            }

            if (_last is { Stream: Kind.Warmup })
            {
                _all.AppendData("WARMUP-CANDLE|"u8);
                _all.AppendData(bytes);
            }
        }
        _sameClose.Clear();
    }

    // Numeric price/size precision can affect derived values such as QuoteTick.Mid. Bind it
    // explicitly for these streams. Trade IDs are opaque and can contain row delimiters.
    private static string EventRow(IData item, Position position, string unit)
    {
        var culture = CultureInfo.InvariantCulture;
        string prefix = string.Create(culture, $"{position.Series}|{unit}|{position.Time}");
        switch (item)
        {
            case FundingRateUpdate funding:
                string next = funding.NextFundingTime?.Value.ToString(culture) ?? "NONE";
                return $"FUNDING|{prefix}|{Number(funding.Rate)}|{next}\n";
            case QuoteTick q:
                return $"QUOTE|{prefix}|{PriceText(q.Bid)}|{PriceText(q.Ask)}|{SizeText(q.BidSize)}|{SizeText(q.AskSize)}\n";
            case TradeTick t:
                string id = Convert.ToBase64String(Utf8.GetBytes(t.TradeId.Value));
                return string.Create(culture, $"TRADE|{prefix}|{id}|{(int)t.Aggressor}|{PriceText(t.Price)}|{SizeText(t.Size)}\n");
            case OrderBookDelta d:
                BookOrder order = d.Order;
                return string.Create(culture,
                    $"DELTA|{prefix}|{d.Sequence}|{(byte)d.Flags}|{(int)d.Action}|{(int)order.Side}|{order.OrderId}|{PriceText(order.Price)}|{SizeText(order.Size)}\n");
            case OrderBookDepth depth:
                var row = new StringBuilder();
                row.Append(culture, $"DEPTH|{prefix}|{depth.Sequence}|{(byte)depth.Flags}");
                AppendLevels(row, depth.Bids);
                AppendLevels(row, depth.Asks);
                return row.Append('\n').ToString();
            default:
                throw new InvalidDataException("Unsupported historical event.");
        }
    }

    private static void AppendLevels(StringBuilder row, IReadOnlyList<BookLevel> levels)
    {
        row.Append(CultureInfo.InvariantCulture, $"|{levels.Count}");
        foreach (var level in levels)
        {
            row.Append(CultureInfo.InvariantCulture, $"|{PriceText(level.Price)}|{SizeText(level.Size)}|{level.Count}");
        }
    }

    private static string PriceText(Price price) => string.Create(CultureInfo.InvariantCulture, $"{Number(price.Value)}|{price.Precision}");
    private static string SizeText(Quantity size) => string.Create(CultureInfo.InvariantCulture, $"{Number(size.Value)}|{size.Precision}");
    private static string Number(decimal value) => value == 0 ? "0" :
        value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static IncrementalHash Begin(ReadOnlySpan<byte> header)
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        return hash;
    }

    internal string Finish()
    {
        if (_digest is not null)
        {
            return _digest;
        }

        FlushClose();
        return _digest = Convert.ToHexString((_mixed ? _all : _candles).GetHashAndReset());
    }

    public void Dispose()
    {
        _candles.Dispose();
        _all.Dispose();
    }
}
