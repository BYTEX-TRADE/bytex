using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenTests
{
    public sealed class BatchTwo
    {
        [Theory]
        [InlineData(1, 2)]
        [InlineData(4, 4)]
        public async Task Spot_price_precision_preserves_the_full_tick_increment(int places, int expected)
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(KrakenPayloads.AssetPairs)!;
            var pair = json["result"]!["XXBTZUSD"]!;
            pair["pair_decimals"] = places;
            pair["tick_size"] = "0.25000";
            await using LoopbackServer server = new(new Routes().On("GET", "/0/public/AssetPairs", json.ToJsonString()).Handle);

            var btc = (await LoadedAsync(server)).Find(_btc)!;

            Assert.Equal(0.25m, btc.PriceIncrement.Value);
            Assert.Equal((byte)expected, btc.PricePrecision);
            Assert.Equal(100.25m, btc.MakePrice(100.26m).Value);
        }

        [Fact]
        public async Task Issue4678_Negative_lot_places_preserve_the_integer_lot_increment()
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(KrakenPayloads.AssetPairs)!;
            foreach (var row in json["result"]!.AsObject()) { row.Value!["lot_decimals"] = -2; }
            await using LoopbackServer server = new(new Routes().On("GET", "/0/public/AssetPairs", json.ToJsonString()).Handle);
            var instrument = (await LoadedAsync(server)).Find(_btc)!;
            Assert.Equal((byte)0, instrument.SizePrecision);
            Assert.Equal(100m, instrument.SizeIncrement.Value);
        }
    }
}
