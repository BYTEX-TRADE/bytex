using Bytex.Persistence.S3;

namespace Bytex.Data.Tests;

[Collection("environment")]
public sealed class S3LocationOptionTests
{
    [Theory]
    [InlineData("s3://mybucket?region=", " ", null, "us-east-1")]
    [InlineData("s3://mybucket?region=%20", " ", " eu-west-1 ", "eu-west-1")]
    [InlineData("s3://mybucket?region=%20us-west-2%20", "eu-west-1", null, "us-west-2")]
    public void Region_uses_the_first_nonblank_value(string location, string region, string? fallback, string expected)
    {
        string? previous = Environment.GetEnvironmentVariable(S3Location.EnvRegion);
        string? previousDefault = Environment.GetEnvironmentVariable(S3Location.EnvRegionDefault);
        try
        {
            Environment.SetEnvironmentVariable(S3Location.EnvRegion, region);
            Environment.SetEnvironmentVariable(S3Location.EnvRegionDefault, fallback);

            Assert.Equal(expected, S3Location.Parse(location).Region);
        }
        finally
        {
            Environment.SetEnvironmentVariable(S3Location.EnvRegion, previous);
            Environment.SetEnvironmentVariable(S3Location.EnvRegionDefault, previousDefault);
        }
    }

    [Fact]
    public void Blank_endpoints_fall_back_to_the_general_endpoint()
    {
        string? previous = Environment.GetEnvironmentVariable(S3Location.EnvEndpoint);
        string? previousAny = Environment.GetEnvironmentVariable(S3Location.EnvEndpointAny);
        try
        {
            Environment.SetEnvironmentVariable(S3Location.EnvEndpoint, " ");
            Environment.SetEnvironmentVariable(S3Location.EnvEndpointAny, " https://storage.example.com ");

            Assert.Equal("https://storage.example.com", S3Location.Parse("s3://mybucket?endpoint=").Endpoint);
        }
        finally
        {
            Environment.SetEnvironmentVariable(S3Location.EnvEndpoint, previous);
            Environment.SetEnvironmentVariable(S3Location.EnvEndpointAny, previousAny);
        }
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("0")]
    [InlineData("")]
    public void Path_style_requires_a_boolean(string style)
    {
        Assert.Throws<ArgumentException>(() => S3Location.Open($"s3://mybucket?path-style={style}"));
    }
}
