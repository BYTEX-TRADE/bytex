using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

// Instrument definitions are the only non-Parquet part of the catalog. A definition that loses a precision,
// an increment or an expiry on the way to disk silently changes how every order for it is rounded and margined.
public class InstrumentJsonTests
{
    public static TheoryData<string> MarketKeys() => new(TestInstruments.All().Select(i => i.Id.Value));

    [Theory]
    [MemberData(nameof(MarketKeys))]
    public void Every_instrument_class_survives_a_round_trip_with_all_properties(string id)
    {
        Instrument original = TestInstruments.All().Single(i => i.Id.Value == id);

        Instrument restored = InstrumentJson.Deserialize(InstrumentJson.Serialize(original));

        InstrumentAssert.Same(original, restored);
    }

    [Fact]
    public void Increments_keep_their_precision_including_trailing_zeros()
    {
        CurrencyPair restored = (CurrencyPair)InstrumentJson.Deserialize(InstrumentJson.Serialize(TestInstruments.BtcUsdt()));

        Assert.Equal((byte)2, restored.PriceIncrement.Precision);
        Assert.Equal((byte)5, restored.SizeIncrement.Precision);
        Assert.Equal((byte)5, restored.LotSize.Precision); // written as "0.00010"
        Assert.Equal("0.00010", restored.LotSize.ToString());
        Assert.Equal((byte)2, restored.MaxPrice!.Value.Precision);
    }

    [Fact]
    public void Type_specific_fields_are_restored()
    {
        OptionContract option = (OptionContract)InstrumentJson.Deserialize(InstrumentJson.Serialize(TestInstruments.ApplePut()));
        Assert.Equal(OptionKind.Put, option.Kind);
        Assert.Equal(new Price(150m, 3), option.StrikePrice);
        Assert.Equal("AAPL", option.Underlying);
        Assert.Equal("OPRA", option.Exchange);
        Assert.Equal(TestInstruments.Expiration, option.Expiration);

        CryptoFuture future = (CryptoFuture)InstrumentJson.Deserialize(InstrumentJson.Serialize(TestInstruments.DatedCryptoFuture()));
        Assert.Equal(Currencies.BTC, future.Underlying);
        Assert.Equal(TestInstruments.Activation, future.Activation);
        Assert.Equal(1_735_689_599_999_999_999L, future.Expiration.Value);

        Equity equity = (Equity)InstrumentJson.Deserialize(InstrumentJson.Serialize(TestInstruments.AppleEquity()));
        Assert.Equal("US0378331005", equity.Isin);
    }

    [Fact]
    public void Absent_limits_stay_absent()
    {
        Instrument restored = InstrumentJson.Deserialize(InstrumentJson.Serialize(TestInstruments.EurUsd()));

        Assert.Null(restored.MaxQuantity);
        Assert.Null(restored.MinQuantity);
        Assert.Null(restored.MaxNotional);
        Assert.Null(restored.MinNotional);
        Assert.Null(restored.MaxPrice);
        Assert.Null(restored.MinPrice);
        Assert.Empty(restored.Info);
    }

    [Fact]
    public void A_negative_fee_is_a_rebate_and_keeps_its_sign()
    {
        Instrument restored = InstrumentJson.Deserialize(InstrumentJson.Serialize(TestInstruments.InversePerpetual()));

        Assert.Equal(-0.00025m, restored.MakerFee);
        Assert.Equal(0.00075m, restored.TakerFee);
        Assert.True(restored.IsInverse);
        Assert.Equal(Currencies.BTC, restored.SettlementCurrency);
    }

    [Fact]
    public void The_text_does_not_depend_on_the_current_culture()
    {
        string invariant = InstrumentJson.Serialize(TestInstruments.BtcUsdt());

        using (new CommaDecimalCulture())
        {
            Assert.Equal("0,5", 0.5m.ToString()); // guard: the culture switch is really in effect

            string underComma = InstrumentJson.Serialize(TestInstruments.BtcUsdt());
            Assert.Equal(invariant, underComma);

            InstrumentAssert.Same(TestInstruments.BtcUsdt(), InstrumentJson.Deserialize(invariant));
        }
    }

    [Fact]
    public void An_unknown_kind_is_rejected_and_named()
    {
        string json = InstrumentJson.Serialize(TestInstruments.AppleEquity()).Replace("\"Equity\"", "\"Bond\"", StringComparison.Ordinal);
        Assert.Contains("\"Bond\"", json, StringComparison.Ordinal); // guard: the replacement hit the discriminator

        FormatException error = Assert.Throws<FormatException>(() => InstrumentJson.Deserialize(json));

        Assert.Contains("Bond", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_json_null_is_rejected()
    {
        Assert.Throws<FormatException>(() => InstrumentJson.Deserialize("null"));
    }

    [Fact]
    public void A_null_instrument_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => InstrumentJson.Serialize(null!));
    }

    [Fact]
    public void Custom_high_precision_currency_and_notional_limits_survive_round_trip()
    {
        Currency micro12 = new("ZMIC12", 12, 0, "Micro Twelve", CurrencyType.Crypto);
        CurrencyPair original = new(new InstrumentSpec
        {
            Id = Bytex.Core.Model.Identifiers.MarketKey.Parse("bx-market:v2/SIM/BTCZMIC12"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = micro12,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 12,
            SizePrecision = 8,
            PriceIncrement = Price.Parse("0.000000000001"),
            SizeIncrement = Quantity.Parse("0.00000001"),
            MinNotional = new Money(0.000000001234m, micro12),
            MaxNotional = new Money(1.000000000005m, micro12),
        });

        Instrument restored = InstrumentJson.Deserialize(InstrumentJson.Serialize(original));

        Assert.True(micro12.IsSameDefinition(restored.QuoteCurrency));
        Assert.True(micro12.IsSameDefinition(restored.SettlementCurrency));
        Assert.NotNull(restored.MinNotional);
        Assert.NotNull(restored.MaxNotional);
        Assert.True(micro12.IsSameDefinition(restored.MinNotional.Value.Currency));
        Assert.Equal(0.000000001234m, restored.MinNotional.Value.Amount);
        Assert.Equal("0.000000001234 ZMIC12", restored.MinNotional.Value.ToString());
        Assert.Equal(1.000000000005m, restored.MaxNotional.Value.Amount);
        Assert.Equal("1.000000000005 ZMIC12", restored.MaxNotional.Value.ToString());
        Assert.Equal(0.000000001234m, restored.NotionalValue(new Quantity(1m, 0), new Price(0.000000001234m, 12)).Amount);
    }

    [Fact]
    public void Custom_fiat_and_commodity_currencies_keep_precision_type_iso_and_name()
    {
        Currency pln = new("ZPLN985", 2, 985, "Polish zloty", CurrencyType.Fiat);
        Currency xpt = new("ZXPT962", 4, 962, "Platinum ounce", CurrencyType.CommodityBacked);
        CryptoFuture original = new(
            new InstrumentSpec
            {
                Id = Bytex.Core.Model.Identifiers.MarketKey.Parse("bx-market:v2/SIM/XPTZPLN_2506"),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Future,
                QuoteCurrency = pln,
                BaseCurrency = xpt,
                SettlementCurrency = xpt,
                PricePrecision = 2,
                SizePrecision = 4,
                PriceIncrement = Price.Parse("0.01"),
                SizeIncrement = Quantity.Parse("0.0001"),
                MinNotional = new Money(10.25m, pln),
            },
            xpt,
            TestInstruments.Activation,
            TestInstruments.Expiration);

        CryptoFuture restored = (CryptoFuture)InstrumentJson.Deserialize(InstrumentJson.Serialize(original));

        Assert.True(pln.IsSameDefinition(restored.QuoteCurrency));
        Assert.True(restored.QuoteCurrency.IsFiat);
        Assert.True(xpt.IsSameDefinition(restored.BaseCurrency));
        Assert.True(xpt.IsSameDefinition(restored.SettlementCurrency));
        Assert.True(xpt.IsSameDefinition(restored.Underlying));
        Assert.Equal("10.25 ZPLN985", restored.MinNotional!.Value.ToString());
    }

    [Fact]
    public void Builtin_currency_instruments_omit_extra_currency_definitions()
    {
        string json = InstrumentJson.Serialize(TestInstruments.BtcUsdt());

        Assert.DoesNotContain("Definition\"", json, StringComparison.Ordinal);
        InstrumentAssert.Same(TestInstruments.BtcUsdt(), InstrumentJson.Deserialize(json));
    }

    [Fact]
    public void Two_roles_can_use_the_same_code_with_different_precisions()
    {
        Currency fine = new("USDT", 12, 0, "Twelve decimals", CurrencyType.Crypto);
        CurrencyPair original = new(new InstrumentSpec
        {
            Id = TestInstruments.BtcUsdt().Id,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = Price.Parse("0.01"),
            SizeIncrement = Quantity.Parse("0.001"),
            MinNotional = new Money(0.000000000001m, fine),
        });

        Instrument restored = InstrumentJson.Deserialize(InstrumentJson.Serialize(original));

        Assert.True(Currencies.USDT.IsSameDefinition(restored.QuoteCurrency));
        Assert.True(fine.IsSameDefinition(restored.MinNotional!.Value.Currency));
        Assert.Equal(0.000000000001m, restored.MinNotional.Value.Amount);
    }
}
