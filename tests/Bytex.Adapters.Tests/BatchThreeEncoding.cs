using System.Buffers.Binary;
using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests;

public sealed class BatchThreeEncoding
{
    [Fact]
    public void Issue3562_BatchThree_KrakenKeepsSubTickPrecisionAcrossSecondsAndOffsets()
    {
        using var sample = JsonDocument.Parse("""
            {"a":"2023-11-14T22:13:20.123456789Z","b":"2023-11-14T22:13:20.123456790Z",
             "edge":"2023-11-15T00:13:20.999999999+02:00","next":"2023-11-14T22:13:21Z"}
            """);
        UnixNanos Parse(string field) => Bytex.Adapters.Kraken.Json.Iso(sample.RootElement, field);
        Assert.Equal(1700000000123456789L, Parse("a").Value);
        Assert.Equal(1, Parse("b").Value - Parse("a").Value);
        Assert.Equal(1, Parse("next").Value - Parse("edge").Value);
    }

    [Fact]
    public void Issue4979_BatchThree_VaultAddressHasAnExactWireLength()
    {
        Assert.Equal(32, HyperliquidSigner.ConnectionId([1], 12, []).Length);
        Assert.Equal(32, HyperliquidSigner.ConnectionId([1], 12, new byte[20]).Length);
        Assert.Throws<ArgumentException>(() => HyperliquidSigner.ConnectionId([1], 12, new byte[19]));
        Assert.Throws<ArgumentException>(() => HyperliquidSigner.ConnectionId([1], 12, new byte[21]));
    }

    [Fact]
    public async Task Issue5715_BatchThree_AssetWithExcessSizePrecisionCanStillRoundIntegerPrices()
    {
        using var http = new HyperliquidHttp(new HyperliquidDataClientConfig { BaseUrlHttp = OfflineVenue.Origin });
        OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Reply = _ =>
            """{"universe":[{"name":"FINE","szDecimals":7,"maxLeverage":8}]}""";
        var provider = new HyperliquidInstrumentProvider(http);
        await provider.LoadAllAsync(default);
        var instrument = provider.Find(HyperliquidVenue.ToMarketKey("FINE"));
        Assert.NotNull(instrument);
        var asset = HyperliquidAsset.Of(instrument);
        Assert.Equal(23m, asset.RoundPrice(22.8m));
        Assert.Equal(0, asset.PriceDecimals);
        Assert.Equal(0.0000001m, asset.SizeIncrement);
    }

    [Theory]
    [InlineData("Text", 65535, 0xda)]
    [InlineData("Text", 65536, 0xdb)]
    [InlineData("Array", 65535, 0xdc)]
    [InlineData("Array", 65536, 0xdd)]
    [InlineData("Map", 65535, 0xde)]
    [InlineData("Map", 65536, 0xdf)]
    public void Issue5716_BatchThree_MessagePackHeadersDescribeTheWholePayload(string shape, int size, int marker)
    {
        // Exercise the private encoder without making its intermediate representation public.
        Type Internal(string name) => typeof(HyperliquidSigner).Assembly.GetType("Bytex.Adapters.Hyperliquid." + name, true)!;
        Type value = Internal("PackValue");
        object payload;
        if (shape == "Text")
        {
            payload = new string('z', size);
        }
        else
        {
            bool map = shape == "Map";
            var element = map ? typeof(ValueTuple<,>).MakeGenericType(typeof(string), value) : value;
            var elements = Array.CreateInstance(element, size);
            var flag = Activator.CreateInstance(Internal("PackBool"), [true])!;
            var entry = map ? Activator.CreateInstance(element, "a", flag) : flag;
            for (int i = 0; i < size; i++) { elements.SetValue(entry, i); }
            payload = elements;
        }

        object node = Activator.CreateInstance(Internal("Pack" + shape), payload)!;
        var bytes = (byte[])Internal("ActionPack").GetMethod("Encode")!.Invoke(null, [node])!;
        int header = size > ushort.MaxValue ? 5 : 3;
        Assert.Equal(marker, bytes[0]);
        Assert.Equal(size, header == 5 ? BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(1)));
        Assert.Equal(header + size * (shape == "Map" ? 3 : 1), bytes.Length);
        Assert.Equal(shape == "Text" ? 0x7a : 0xc3, bytes[^1]);
    }
}
