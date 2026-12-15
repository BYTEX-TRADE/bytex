using System.Net;
using Bytex.Persistence.S3;

namespace Bytex.Data.Tests;

// Why: a key with "." or ".." in it must not reach a different object from the one it names.
//
// The local store refuses such a key, because a catalog key comes from an instrument id and one holding "../" would
// read and write outside the catalog. The S3 store signs the path as written, but the URI it hands to HttpClient folds
// the dot segments away, so the request goes somewhere else: outside the prefix, or outside the bucket in path style,
// and to a path the signature does not cover.
public sealed class S3DotSegmentTests
{
    private sealed class Recorder : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static (S3ObjectStore Store, Recorder Wire) Store()
    {
        Recorder wire = new();
        S3ObjectStore store = new(
            new S3ObjectStoreConfig
            {
                Bucket = "bucket",
                Prefix = "catalog",
                Region = "eu-west-1",
                Endpoint = "https://storage.example.com",
            },
            new S3Credentials("key", "secret"),
            new HttpClient(wire));
        return (store, wire);
    }

    [Theory(Skip = "BUG: #777 - S3ObjectStore sends a key with dot segments to a different object")]
    [InlineData("../outside/x")]
    [InlineData("bars/../../../other-bucket/x")]
    [InlineData("bars/./A/1.parquet")]
    [InlineData("..")]
    public void A_key_with_dot_segments_is_refused_rather_than_sent_somewhere_else(string key)
    {
        (S3ObjectStore store, Recorder wire) = Store();

        using (store)
        {
            Assert.Throws<ArgumentException>(() => store.Delete(key));
        }

        Assert.Empty(wire.Requests);
    }

    [Fact]
    public void An_ordinary_key_still_goes_where_it_says()
    {
        (S3ObjectStore store, Recorder wire) = Store();

        using (store)
        {
            store.Delete("bars/A/1.parquet");
        }

        HttpRequestMessage request = Assert.Single(wire.Requests);
        Assert.Equal("/bucket/catalog/bars/A/1.parquet", request.RequestUri!.AbsolutePath);
    }
}
