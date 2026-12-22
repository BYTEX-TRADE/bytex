using System.Globalization;
using System.Net;
using Bytex.Persistence.S3;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed class S3BoundaryTests
{
    private static readonly S3Credentials Credentials = new("test", "example");
    private static readonly S3ObjectStoreConfig Config = new() { Bucket = "market", Region = "eu-west-1" };

    private sealed class Wire(Func<HttpRequestMessage, HttpContent> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = reply(request) });
        }
    }

    [Theory]
    [InlineData(true, "proxy.example:9443", "/v1/s3%20api/market")]
    [InlineData(false, "market.proxy.example:9443", "/v1/s3%20api")]
    public void The_proxy_path_and_bucket_address_are_signed_as_sent(bool pathStyle, string authority, string prefix)
    {
        using Wire wire = new(request =>
        {
            Uri uri = request.RequestUri!;
            Assert.Equal(authority, uri.Authority);
            Assert.Equal(prefix + (request.Method == HttpMethod.Head ? "/a%20b" : pathStyle ? "" : "/"), uri.AbsolutePath);
            DateTimeOffset when = DateTimeOffset.ParseExact(Assert.Single(request.Headers.GetValues("x-amz-date")),
                "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            using HttpRequestMessage expected = new(request.Method, uri);
            SigV4.Sign(expected, uri.AbsolutePath, SigV4.EmptyPayloadHash, Credentials, Config.Region, when);
            Assert.Equal(expected.Headers.Authorization, request.Headers.Authorization);
            return new StringContent("<ListBucketResult/>");
        });
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config with { Endpoint = "https://proxy.example:9443/v1/s3%20api/", UsePathStyle = pathStyle }, Credentials, client);
        Assert.True(store.Exists("a b"));
        Assert.Empty(store.List(""));
        Assert.Equal(2, wire.Calls);
    }

    [Theory]
    [InlineData("two.parts", null, "s3.eu-west-1.amazonaws.com/two.parts/test")]
    [InlineData("one", null, "one.s3.eu-west-1.amazonaws.com/test")]
    [InlineData("two.parts", false, "two.parts.s3.eu-west-1.amazonaws.com/test")]
    public void Regional_addressing_respects_dns_labels_and_explicit_style(string bucket, bool? style, string address)
    {
        using Wire wire = new(request =>
        {
            Assert.Equal("https://" + address, request.RequestUri!.AbsoluteUri);
            return new StringContent("");
        });
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config with { Bucket = bucket, UsePathStyle = style }, Credentials, client);
        Assert.True(store.Exists("test"));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a.b/c")]
    [InlineData("bucket/")]
    [InlineData("a\\b")]
    [InlineData("a b")]
    [InlineData("a\u0001b")]
    public void Bucket_names_reject_path_separators_whitespace_and_control_characters(string badBucket)
    {
        using Wire wire = new(_ => new StringContent(""));
        using HttpClient client = new(wire);
        Assert.Throws<ArgumentException>(() => new S3ObjectStore(
            Config with { Bucket = badBucket, Endpoint = "https://storage.example.com" }, Credentials, client));
        Assert.Throws<ArgumentException>(() => new S3ObjectStore(
            Config with { Bucket = badBucket, Endpoint = null }, Credentials, client));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("eu-west-1/evil")]
    [InlineData("eu-west-1<x>")]
    [InlineData("-us-east-1")]
    [InlineData("us-east-1-")]
    public void Region_names_reject_blank_or_non_ascii_token_characters(string badRegion)
    {
        using Wire wire = new(_ => new StringContent(""));
        using HttpClient client = new(wire);
        Assert.Throws<ArgumentException>(() => new S3ObjectStore(
            Config with { Region = badRegion, Endpoint = "https://storage.example.com" }, Credentials, client));
        Assert.Throws<ArgumentException>(() => new S3ObjectStore(
            Config with { Region = badRegion, Endpoint = null }, Credentials, client));
    }

    [Fact]
    public void Encoded_query_keys_and_values_determine_signature_order()
    {
        Uri uri = new("https://example.invalid/?x=a-b&a0=2&x=a%2Fb&a%3Ab=1");
        Assert.Equal("a%3Ab=1&a0=2&x=a%2Fb&x=a-b", SigV4.CanonicalQuery(uri));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("replacement")]
    public void Resigning_overwrites_old_credentials_and_normalizes_header_spacing(string? token)
    {
        using HttpRequestMessage retry = new(HttpMethod.Get, "https://example.invalid/test");
        using HttpRequestMessage fresh = new(HttpMethod.Get, retry.RequestUri);
        retry.Headers.Add("x-amz-meta-name", "one   two");
        fresh.Headers.Add("x-amz-meta-name", "one two");
        DateTimeOffset at = DateTimeOffset.UnixEpoch;
        SigV4.Sign(retry, "/test", SigV4.EmptyPayloadHash, Credentials with { SessionToken = "first" }, Config.Region, at);
        foreach (var request in new[] { fresh, retry })
        {
            SigV4.Sign(request, "/test", SigV4.HexHash([1]), Credentials with { SessionToken = token }, Config.Region, at.AddDays(1));
        }
        Assert.Equal(fresh.Headers.Authorization, retry.Headers.Authorization);
        Assert.Single(retry.Headers.GetValues("x-amz-date"));
        Assert.Single(retry.Headers.GetValues("x-amz-content-sha256"));
        Assert.Equal(token, retry.Headers.TryGetValues("x-amz-security-token", out var values) ? Assert.Single(values) : null);
    }

    [Fact]
    public async Task Text_upload_limits_count_utf8_bytes()
    {
        using Wire wire = new(_ => new StringContent(""));
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config with { MaxObjectBytes = 4 }, Credentials, client);
        await store.WriteTextAsync("small", "\"é\"");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteTextAsync("large", "\"€\""));
        Assert.Equal(1, wire.Calls);
    }

    [Fact]
    public void A_prefixed_single_page_preserves_the_original_s3_key()
    {
        using Wire wire = new(_ => new StringContent("""
            <s3:ListBucketResult xmlns:s3="http://s3.amazonaws.com/doc/2006-03-01/">
                <s3:IsTruncated>false</s3:IsTruncated>
                <s3:Contents><s3:Key>quotes/a</s3:Key><s3:Size>5</s3:Size></s3:Contents>
            </s3:ListBucketResult>
            """));
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config, Credentials, client);
        Assert.Equal("quotes/a", Assert.Single(store.List("")).Key);
        Assert.Equal(1, wire.Calls);
    }

    [Fact]
    public void Prefixed_xml_and_mixed_case_pagination_retain_all_keys()
    {
        using Wire wire = new(request =>
        {
            bool first = !request.RequestUri!.Query.Contains("continuation-token=", StringComparison.Ordinal);
            return new StringContent($"""
                <s:ListBucketResult xmlns:s="urn:test">
                    <s:IsTruncated>{(first ? "True" : "FALSE")}</s:IsTruncated>
                    <s:NextContinuationToken>next</s:NextContinuationToken>
                    <s:Contents><s:Key>{(first ? "a" : "b")}</s:Key><s:Size>5</s:Size></s:Contents>
                </s:ListBucketResult>
                """);
        });
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config, Credentials, client);
        Assert.Equal(new[] { "a", "b" }, store.List("").Select(o => o.Key));
        Assert.Equal(2, wire.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("cycle")]
    public void A_truncated_page_requires_a_new_token(string? scenario)
    {
        int calls = 0;
        using Wire wire = new(_ =>
        {
            calls++;
            Assert.InRange(calls, 1, 3);
            string? token = scenario == "cycle" ? calls == 2 ? "B" : "A" : scenario;
            string element = token is null ? "" : $"<NextContinuationToken>{token}</NextContinuationToken>";
            return new StringContent($"<ListBucketResult><IsTruncated>true</IsTruncated>{element}</ListBucketResult>");
        });
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config, Credentials, client);
        Assert.Throws<InvalidOperationException>(() => store.List(""));
        Assert.Equal(scenario == "cycle" ? 3 : 1, calls);
    }

    private sealed class Chunks(byte[] bytes, bool fail = false) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            fail && Position >= 24
                ? ValueTask.FromException<int>(new IOException("interrupted"))
                : base.ReadAsync(buffer[..Math.Min(8, buffer.Length)], cancellationToken);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(64)]
    public async Task Unknown_length_responses_spill_only_above_the_limit(int length)
    {
        byte[] bytes = [.. Enumerable.Range(0, length).Select(i => (byte)i)];
        using Wire wire = new(_ => new StreamContent(new Chunks(bytes)));
        using HttpClient client = new(wire);
        using S3ObjectStore store = new(Config with { SpoolThresholdBytes = 16 }, Credentials, client);
        await using Stream result = await store.OpenReadAsync("chunked");
        Assert.Equal(length > 16, result is FileStream);
        Assert.Equal(0, result.Position);
        byte[] copy = new byte[length];
        await result.ReadExactlyAsync(copy);
        Assert.Equal(bytes, copy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_download_closes_its_spool_immediately(bool declared)
    {
        using StreamContent content = new(new Chunks(new byte[64], fail: true));
        if (declared) { content.Headers.ContentLength = 64; }
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Root, "spool");
        await Assert.ThrowsAsync<IOException>(() => S3ObjectStore.BufferAsync(content, 16,
            () => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose),
            CancellationToken.None));
        Assert.False(File.Exists(path));
    }
}
