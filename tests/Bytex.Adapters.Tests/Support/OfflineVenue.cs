using System.Reflection;
using System.Text;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Support;

/// <summary>Feeds recorded messages to an unconnected client. No listener or transport is started.</summary>
internal sealed class OfflineVenue : HttpMessageHandler
{
    internal const string Origin = "https://offline.invalid";
    public Func<HttpRequestMessage, string> Reply { get; set; } =
        request => throw new InvalidOperationException($"Unexpected request to {request.RequestUri?.AbsolutePath}.");

    // Keep the normal limits, query serialization, status handling and headers in the adapter under test.
    // Replace only the wrapper's final transport, before the first request.
    public static OfflineVenue Attach(HttpClientWrapper wrapper)
    {
        FieldInfo field = Field(wrapper, "_http");
        using var original = (HttpClient)field.GetValue(wrapper)!;
        Assert.Equal(Origin, original.BaseAddress!.GetLeftPart(UriPartial.Authority));
        OfflineVenue venue = new();
        var client = new HttpClient(venue) { BaseAddress = original.BaseAddress, Timeout = original.Timeout };
        foreach (var header in original.DefaultRequestHeaders)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
        }

        field.SetValue(wrapper, client);
        return venue;
    }

    public Func<HttpRequestMessage, string, string>? Respond { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.Equal("offline.invalid", request.RequestUri!.Host);
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        return new HttpResponseMessage
        {
            Content = new StringContent(Respond?.Invoke(request, body) ?? Reply(request), Encoding.UTF8, "application/json"),
        };
    }

    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static FieldInfo Field(object owner, string name)
    {
        for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetField(name, Instance) is { } field) { return field; }
        }

        throw new MissingFieldException(owner.GetType().Name, name);
    }

    public static T Read<T>(object owner, string name) => (T)Field(owner, name).GetValue(owner)!;

    public static T Delegate<T>(object owner, string name) where T : Delegate
    {
        for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetMethod(name, Instance) is { } method) { return method.CreateDelegate<T>(owner); }
        }

        throw new MissingMethodException(owner.GetType().Name, name);
    }
}
