using Bytex.Persistence.S3;

namespace Bytex.Data.Tests;

public sealed class SigV4HostTests
{
    // HttpClient puts the punycode name in the Host header, so that is what the service verifies.
    [Fact]
    public void An_international_endpoint_is_signed_under_the_host_name_that_is_sent()
    {
        static string Signature(string url)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            SigV4.Sign(request, "/bucket/key", SigV4.EmptyPayloadHash, new S3Credentials("a", "b"), "us-east-1", DateTimeOffset.UnixEpoch);
            return request.Headers.Authorization!.Parameter!;
        }

        Assert.Equal(Signature("https://xn--bcher-kva.example/bucket/key"), Signature("https://b\u00fccher.example/bucket/key"));
    }
}
