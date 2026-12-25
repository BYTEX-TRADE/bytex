using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

// The JSON form is what persistence and the HTTP surface exchange. Design note 0002 requires decimals to be
// stored as strings, never as floating point; these tests protect that and the loss-free round trip of the
// model's value types, identifiers, market data and order events.
public class ModelJsonTests
{
    [Fact]
    public void An_identifier_works_as_a_dictionary_key()
    {
        // The defect this pins: the converters handled an identifier as a VALUE and not as a property name, so any
        // option keyed by one refused to deserialise with "MarketKey is not a supported dictionary key" - and the
        // shipped live example carried maxNotionalPerOrder, so the only live example crashed as shipped.
        Dictionary<MarketKey, decimal> byInstrument = new()
        {
            [MarketKey.Parse("bx-market:v2/BYBIT/BTCUSDT-PERP")] = 5_000m,
            [MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT")] = 250.5m,
        };

        string json = BytexJson.Serialize(byInstrument);
        Dictionary<MarketKey, decimal>? back = BytexJson.Deserialize<Dictionary<MarketKey, decimal>>(json);

        Assert.Contains("bx-market:v2/BYBIT/BTCUSDT-PERP", json, StringComparison.Ordinal);
        Assert.Equal(byInstrument, back);
    }

    [Fact]
    public void Every_string_identifier_works_as_a_dictionary_key()
    {
        // The same hole existed for every identifier the factory covers, so a configuration keyed by a strategy or a
        // venue would have failed the same way the instrument-keyed one did.
        Dictionary<StrategyId, int> byStrategy = new() { [new StrategyId("S-001")] = 1 };
        Dictionary<Venue, string> byVenue = new() { [new Venue("BYBIT")] = "linear" };

        Assert.Equal(byStrategy, BytexJson.Deserialize<Dictionary<StrategyId, int>>(BytexJson.Serialize(byStrategy)));
        Assert.Equal(byVenue, BytexJson.Deserialize<Dictionary<Venue, string>>(BytexJson.Serialize(byVenue)));
    }

    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");

    [Theory]
    [InlineData("100.50")]
    [InlineData("0.00000001")]
    [InlineData("-37.63")]
    [InlineData("50000")]
    public void Price_is_written_as_a_string_that_keeps_its_precision(string text)
    {
        Price price = Price.Parse(text);

        string json = BytexJson.Serialize(price);

        Assert.Equal("\"" + text + "\"", json);
        Assert.Equal(price, BytexJson.Deserialize<Price>(json));
    }

    [Fact]
    public void Quantity_is_written_as_a_string_that_keeps_its_precision()
    {
        Quantity quantity = Quantity.Parse("1.500000");

        string json = BytexJson.Serialize(quantity);

        Assert.Equal("\"1.500000\"", json);
        Assert.Equal(quantity, BytexJson.Deserialize<Quantity>(json));
    }

    [Fact]
    public void Price_and_quantity_also_accept_json_numbers()
    {
        Assert.Equal(new Price(100.5m, 1), BytexJson.Deserialize<Price>("100.5"));
        Assert.Equal(new Quantity(3m, 0), BytexJson.Deserialize<Quantity>("3"));
    }

    [Theory]
    [InlineData("1234.50", "USD", "\"1234.50 USD\"")]
    [InlineData("-0.00000001", "BTC", "\"-0.00000001 BTC\"")]
    [InlineData("1500", "JPY", "\"1500 JPY\"")]
    public void Money_is_written_as_amount_and_currency_code(string amount, string currency, string expectedJson)
    {
        Money money = new(D(amount), Currency.FromCode(currency));

        string json = BytexJson.Serialize(money);

        Assert.Equal(expectedJson, json);
        Assert.Equal(money, BytexJson.Deserialize<Money>(json));
    }

    [Fact]
    public void Currency_is_written_as_its_code_and_resolved_from_the_registry()
    {
        Assert.Equal("\"BTC\"", BytexJson.Serialize(Currencies.BTC));
        Assert.Same(Currencies.BTC, BytexJson.Deserialize<Currency>("\"BTC\""));
    }

    [Fact]
    public void Timestamps_are_written_as_integer_nanoseconds_and_read_from_numbers_or_iso_text()
    {
        UnixNanos ts = new(T0Nanos + 123_456_701L);

        Assert.Equal("1700000000123456701", BytexJson.Serialize(ts));
        Assert.Equal(ts, BytexJson.Deserialize<UnixNanos>("1700000000123456701"));
        Assert.Equal(T0, BytexJson.Deserialize<UnixNanos>("\"2023-11-14T22:13:20Z\""));
    }

    [Fact]
    public void Identifiers_are_written_as_plain_strings()
    {
        Assert.Equal("\"bx-market:v2/BINANCE/BTCUSDT\"", BytexJson.Serialize(_btc));
        Assert.Equal("\"BINANCE\"", BytexJson.Serialize(new Venue("BINANCE")));
        Assert.Equal("\"O-1\"", BytexJson.Serialize(new ClientOrderId("O-1")));
        Assert.Equal("\"BINANCE-001\"", BytexJson.Serialize(Account));

        Assert.Equal(_btc, BytexJson.Deserialize<MarketKey>("\"bx-market:v2/BINANCE/BTCUSDT\""));
        Assert.Equal(new TradeId("T-7"), BytexJson.Deserialize<TradeId>("\"T-7\""));
        Assert.Equal(Account, BytexJson.Deserialize<AccountId>("\"BINANCE-001\""));
        Assert.Equal("001", BytexJson.Deserialize<StrategyId>("\"EmaCross-001\"").Tag);
    }

    [Fact]
    public void Bar_type_and_specification_are_written_in_their_text_form()
    {
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/5/bid/computed");

        Assert.Equal("\"bx-candle:v2/BINANCE/BTCUSDT/minute/5/bid/computed\"", BytexJson.Serialize(candleSeries));
        Assert.Equal(candleSeries, BytexJson.Deserialize<CandleSeries>("\"bx-candle:v2/BINANCE/BTCUSDT/minute/5/bid/computed\""));
        Assert.Equal("\"bx-sampling:v2/minute/5/bid\"", BytexJson.Serialize(candleSeries.Spec));
        Assert.Equal(candleSeries.Spec, BytexJson.Deserialize<SamplingRule>("\"bx-sampling:v2/minute/5/bid\""));
    }

    [Theory]
    [InlineData(OrderSide.Buy, "\"buy\"")]
    [InlineData(OrderSide.Sell, "\"sell\"")]
    public void Enums_are_written_in_camel_case(OrderSide side, string expectedJson)
    {
        Assert.Equal(expectedJson, BytexJson.Serialize(side));
        Assert.Equal(side, BytexJson.Deserialize<OrderSide>(expectedJson));
    }

    [Fact]
    public void Multi_word_enums_are_camel_case_and_read_back_ignoring_case()
    {
        Assert.Equal("\"stopMarket\"", BytexJson.Serialize(OrderType.StopMarket));
        Assert.Equal("\"partiallyFilled\"", BytexJson.Serialize(OrderStatus.PartiallyFilled));
        Assert.Equal(OrderType.StopMarket, BytexJson.Deserialize<OrderType>("\"stopMarket\""));
        Assert.Equal(OrderType.StopMarket, BytexJson.Deserialize<OrderType>("\"StopMarket\""));
        Assert.Equal(TimeInForce.Gtd, BytexJson.Deserialize<TimeInForce>("4"));
    }

    [Fact]
    public void A_quote_tick_round_trips_with_prices_and_sizes_as_strings()
    {
        QuoteTick quote = new(_btc, Price.Parse("50000.10"), Price.Parse("50000.20"), Quantity.Parse("1.500000"), Quantity.Parse("0.250000"), T0, At(1));

        string json = BytexJson.Serialize(quote);

        Assert.Contains("\"marketKey\":\"bx-market:v2/BINANCE/BTCUSDT\"", json, StringComparison.Ordinal);
        Assert.Contains("\"bid\":\"50000.10\"", json, StringComparison.Ordinal);
        Assert.Contains("\"askSize\":\"0.250000\"", json, StringComparison.Ordinal);
        Assert.Contains("\"eventTime\":1700000000000000000", json, StringComparison.Ordinal);
        Assert.Equal(quote, BytexJson.Deserialize<QuoteTick>(json));
    }

    [Fact]
    public void A_trade_tick_round_trips()
    {
        TradeTick trade = new(_btc, Price.Parse("50000.10"), Quantity.Parse("0.250000"), AggressorSide.Seller, new TradeId("T-77"), T0, At(1));

        string json = BytexJson.Serialize(trade);

        Assert.Contains("\"aggressor\":\"seller\"", json, StringComparison.Ordinal);
        Assert.Contains("\"tradeId\":\"T-77\"", json, StringComparison.Ordinal);
        Assert.Equal(trade, BytexJson.Deserialize<TradeTick>(json));
    }

    [Fact]
    public void A_bar_round_trips()
    {
        Bar bar = new(
            CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider"),
            Price.Parse("100.00"), Price.Parse("100.50"), Price.Parse("99.50"), Price.Parse("100.25"), Quantity.Parse("12.500000"), T0, At(1));

        string json = BytexJson.Serialize(bar);

        Assert.Contains("\"candleSeries\":\"bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider\"", json, StringComparison.Ordinal);
        Assert.Contains("\"close\":\"100.25\"", json, StringComparison.Ordinal);
        Assert.Equal(bar, BytexJson.Deserialize<Bar>(json));
    }

    [Fact]
    public void An_order_filled_event_round_trips_with_exact_amounts()
    {
        OrderFilled fill = Fill(BtcUsdt(), OrderSide.Sell, "0.250000", "50000.10", "T-77", Usdt("6.25001250"), t: 3);

        string json = BytexJson.Serialize(fill);
        OrderFilled? back = BytexJson.Deserialize<OrderFilled>(json);

        Assert.Contains("\"commission\":\"6.25001250 USDT\"", json, StringComparison.Ordinal);
        Assert.Contains("\"lastPx\":\"50000.10\"", json, StringComparison.Ordinal);
        Assert.Contains("\"orderSide\":\"sell\"", json, StringComparison.Ordinal);
        Assert.Equal(fill, back);
    }

    [Fact]
    public void Absent_optional_values_are_omitted_and_read_back_as_null()
    {
        OrderAccepted accepted = new(ModuleHost, Strategy, _btc, new ClientOrderId("O-1"), null, null, Id(7), T0, T0);

        string json = BytexJson.Serialize(accepted);
        OrderAccepted? back = BytexJson.Deserialize<OrderAccepted>(json);

        Assert.DoesNotContain("venueOrderId", json, StringComparison.Ordinal);
        Assert.DoesNotContain("accountId", json, StringComparison.Ordinal);
        Assert.Equal(accepted, back);
    }

    [Fact]
    public void Indented_options_change_layout_only()
    {
        JsonSerializerOptions indented = BytexJson.Create(indented: true);
        Money money = new(12.34m, Currencies.USD);

        Assert.True(indented.WriteIndented);
        Assert.False(BytexJson.Options.WriteIndented);
        Assert.Equal(money, JsonSerializer.Deserialize<Money>(JsonSerializer.Serialize(money, indented), indented));
    }

    [Theory]
    [InlineData("0.1", "0.1")]
    [InlineData("1234567.891", "1234567.891")]
    [InlineData("0.00000001", "0.00000001")]
    [InlineData("100", "100")]
    public void FormatDecimal_is_invariant_and_never_uses_exponents(string value, string expected)
    {
        Assert.Equal(expected, BytexJson.FormatDecimal(D(value)));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    public void Invalid_identifiers_are_json_failures(string token)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Venue>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ClientOrderId>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<Venue, int>>("{\" \":0}", BytexJson.Options));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("{}")]
    [InlineData("\"not-a-value\"")]
    public void Invalid_model_value_tokens_throw_JsonException(string token)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Price>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Quantity>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Money>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UnixNanos>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CandleSeries>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SamplingRule>(token, BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MarketKey>(token, BytexJson.Options));
    }

    [Fact]
    public void Invalid_numeric_and_property_key_tokens_throw_JsonException()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Quantity>("-1", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UnixNanos>("1.5", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Money>("42", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Currency>("42", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Currency>("\"   \"", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<Currency, int>>("{\" \":0}", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<MarketKey, int>>("{\"bad\":0}", BytexJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<CandleSeries, int>>("{\"bad\":0}", BytexJson.Options));
    }
}
