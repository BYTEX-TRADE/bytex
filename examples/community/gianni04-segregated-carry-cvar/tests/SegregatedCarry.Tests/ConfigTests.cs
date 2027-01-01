using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Serialization;

namespace SegregatedCarry.Tests;

public sealed class ConfigTests
{
    private static SegregatedCarryConfig Good() => new World().Config("cfg");

    private static SegregatedCarryConfig Change(string field, string value)
    {
        JsonObject json = JsonSerializer.SerializeToNode(Good(), BytexJson.Options)!.AsObject();
        string key = json.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, field, StringComparison.OrdinalIgnoreCase)) ?? field;
        json[key] = JsonNode.Parse(value);
        return json.Deserialize<SegregatedCarryConfig>(BytexJson.Strict)!;
    }

    [Fact]
    public void Defaults_and_the_strict_round_trip_are_valid()
    {
        SegregatedCarryConfig c = Good();
        c.Validate();
        string json = JsonSerializer.Serialize(c, BytexJson.Options);
        SegregatedCarryConfig back = JsonSerializer.Deserialize<SegregatedCarryConfig>(json, BytexJson.Strict)!;
        back.Validate();
        Assert.Equal(json, JsonSerializer.Serialize(back, BytexJson.Options));
        Assert.Equal((0.60m, 1.5m, 1m, 0.10m, "carryOverCvar", 0.01m, 0.05m, 20m),
            (back.Alpha, back.Kappa, back.EntryMultiple, back.Deadband, back.Weights, back.BasisLimit, back.DrawdownLimit, back.Leverage));
    }

    [Theory]
    [InlineData("alpha", "0")]
    [InlineData("alpha", "-0.1")]
    [InlineData("alpha", "1")]
    [InlineData("alpha", "1.5")]
    [InlineData("kappa", "0")]
    [InlineData("kappa", "-1")]
    [InlineData("lookbackDays", "0")]
    [InlineData("lookbackDays", "-7")]
    [InlineData("horizonDays", "0")]
    [InlineData("horizonDays", "-1")]
    [InlineData("entryMultiple", "-0.01")]
    [InlineData("deadband", "-0.01")]
    [InlineData("spotTakerFee", "-0.0001")]
    [InlineData("perpTakerFee", "-0.0001")]
    [InlineData("openBand", "0")]
    [InlineData("openBand", "-0.01")]
    [InlineData("reduceBand", "0")]
    [InlineData("reduceBand", "-0.1")]
    [InlineData("larRestore", "0.99")]
    [InlineData("excursionDays", "0")]
    [InlineData("riskWindowDays", "6")]
    [InlineData("minHistoryDays", "-1")]
    [InlineData("basisLimit", "0")]
    [InlineData("drawdownLimit", "0")]
    [InlineData("leverage", "0")]
    [InlineData("transferDelayHours", "0")]
    [InlineData("transferThreshold", "0")]
    [InlineData("weights", "\"Equal\"")]
    [InlineData("weights", "\"\"")]
    [InlineData("channel", "\"\"")]
    [InlineData("tradingStart", "\"2021-01-01\"")]
    [InlineData("tradingStart", "\"2021-01-01T00:00:00+00:00\"")]
    [InlineData("flattenAt", "\"01/02/2021 00:00\"")]
    [InlineData("bridgeVenue", "\"MY-BRIDGE\"")]
    [InlineData("assets", "[]")]
    public void Out_of_bounds_values_are_refused(string field, string value) =>
        Assert.ThrowsAny<Exception>(() => Change(field, value).Validate());

    [Theory]
    [InlineData("alpha", "0.999")]
    [InlineData("alpha", "0.0001")]
    [InlineData("larRestore", "1")]
    [InlineData("entryMultiple", "0")]
    [InlineData("deadband", "0")]
    [InlineData("spotTakerFee", "0")]
    [InlineData("minHistoryDays", "0")]
    [InlineData("riskWindowDays", "7")]
    [InlineData("weights", "\"equal\"")]
    [InlineData("tradingStart", "\"2024-01-01T00:00:00Z\"")]
    [InlineData("bridgeVenue", "\"\"")]
    public void Values_on_the_bound_are_accepted(string field, string value) => Change(field, value).Validate();

    [Theory]
    [InlineData("alhpa")]
    [InlineData("kapa")]
    [InlineData("testnet")]
    [InlineData("stopLoss")]
    public void Unknown_json_member_is_refused(string field) =>
        Assert.Contains(field, Assert.Throws<JsonException>(() => Change(field, "1")).Message);

    [Fact]
    public void Unknown_member_inside_an_asset_is_refused()
    {
        JsonObject json = JsonSerializer.SerializeToNode(Good(), BytexJson.Options)!.AsObject();
        json.First(p => p.Key.Equals("assets", StringComparison.OrdinalIgnoreCase)).Value![0]!["leverage"] = 3;
        Assert.Throws<JsonException>(() => json.Deserialize<SegregatedCarryConfig>(BytexJson.Strict));
    }

    private static MarketKey Key(string venue) => new(new Symbol("BTCUSDT"), new Venue(venue));

    private static SegregatedCarryConfig Venues(string spot, string perp, bool unified)
    {
        SegregatedCarryConfig c = Good();
        return c with { Unified = unified, Assets = [c.Assets[0] with { Spot = Key(spot), Perp = Key(perp) }] };
    }

    [Theory]
    [InlineData("BINANCE-SPOT", "BINANCEPERP", false)]
    [InlineData("BINANCESPOT", "BINANCE-PERP", false)]
    [InlineData("BINANCE-SPOT", "BINANCE-PERP", false)]
    [InlineData("UNI-1", "UNI-1", true)]
    [InlineData("A", "A", false)]   // segregated needs two venues
    [InlineData("A", "B", true)]    // unified needs one
    public void Bad_venue_layouts_are_refused(string spot, string perp, bool unified) =>
        Assert.Throws<ArgumentException>(Venues(spot, perp, unified).Validate);

    [Fact]
    public void Duplicate_names_and_mixed_venues_are_refused_and_the_constructor_validates()
    {
        SegregatedCarryConfig c = Good();
        AssetConfig a = c.Assets[0];
        Assert.Throws<ArgumentException>((c with { Assets = [a, a] }).Validate);
        Assert.Throws<ArgumentException>((c with { Assets = [a, a with { Name = "X", Spot = Key("OTHER") }] }).Validate);
        Assert.Throws<ArgumentException>((c with { Assets = [a, a with { Name = "X", Perp = Key("OTHER") }] }).Validate);
        Assert.ThrowsAny<ArgumentException>(() => new SegregatedCarryStrategy(c with { Alpha = 2m }));
    }

    [Theory]
    [InlineData("cooldownHours", "-1")]
    [InlineData("unifiedCap", "-1")]
    [InlineData("drawdownLimit", "2")]
    [InlineData("reduceBand", "1.5")]
    public void Out_of_range_bounds_are_refused(string field, string value) =>
        Assert.ThrowsAny<Exception>(() => Change(field, value).Validate());
}
