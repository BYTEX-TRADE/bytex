using System.Net;
using Bytex.Persistence.S3;

namespace Bytex.Data.Tests;

public sealed class Batch1CopyReceiptTests
{
    private sealed class CopyReceipt(string etags) : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<CopyObjectResult>" + etags + "</CopyObjectResult>"),
            });
        }
    }

    [Theory]
    [InlineData("<ETag>&quot;&quot;</ETag>", false)]
    [InlineData("<ETag>first</ETag><ETag>second</ETag>", false)]
    [InlineData("<ETag><value>one</value></ETag>", false)]
    [InlineData("<ETag>&quot;version-1&quot;</ETag>", true)]
    public void Issue5109_Only_a_single_nonempty_scalar_copy_tag_allows_deletion(string tags, bool valid)
    {
        using var wire = new CopyReceipt(tags);
        using var client = new HttpClient(wire);
        using var store = new S3ObjectStore(new S3ObjectStoreConfig { Bucket = "review", Region = "eu-west-1" },
            new S3Credentials("fixture", "fixture"), client);

        if (valid)
        {
            store.Move("first", "second");
            Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Delete }, wire.Methods);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => store.Move("first", "second"));
            Assert.Equal(new[] { HttpMethod.Put }, wire.Methods);
        }
    }
}
